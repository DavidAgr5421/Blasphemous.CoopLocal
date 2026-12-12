using System;
using System.Collections;
using System.Collections.Generic;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.Framework.Damage;
using Gameplay.GameControllers.Entities;
using HarmonyLib;
using Steamworks;
using Tools.Level.Layout;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Client side of the enemy sync (step B): SceneReady sender and EnemyState / EnemyFullSync applier.
/// See Modding/ENEMY_SYNC_SPEC.md.
/// </summary>
internal static class EnemySyncClient
{
    private static int _sentCount = -1;
    private static ushort _sentHash;

    /// <summary>Called from CoopLocal.OnLevelLoaded (online client only).</summary>
    internal static void SendSceneReady()
    {
        if (!CoopNetworkManager.IsOnlineClient) return;
        EnemySyncRegistry.RebuildSpawnTable(); // net id -> spawn point map for host-only ids
        SendSceneReadyInternal();
        EnemySyncHost.TickUnregisteredDiag();
        var mgr = CoopNetworkManager.Instance;
        if (mgr != null) mgr.StartCoroutine(ResendIfChanged());
    }

    private static void SendSceneReadyInternal()
    {
        var ids = new List<uint>();
        foreach (var reg in EnemySyncRegistry.GetAll()) ids.Add(reg.NetId);
        ushort hash = EnemySyncRegistry.SceneHash16();
        _sentCount = ids.Count;
        _sentHash = hash;

        byte[] packet = CoopNetworkProtocol.SerializeSceneReady(new SceneReadyData { SceneHash = hash, NetIds = ids.ToArray() });
        CoopNetworkManager.SendPacket(CoopLobbyManager.HostSteamId, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] SceneReady enviado: scene='{EnemySyncRegistry.GetCurrentSceneName()}' hash={hash} count={ids.Count}", Main.CoopLocal);
    }

    private static IEnumerator ResendIfChanged()
    {
        ushort hashAtStart = EnemySyncRegistry.SceneHash16();
        yield return new WaitForSecondsRealtime(1.1f);
        if (!CoopNetworkManager.IsOnlineClient) yield break;
        EnemySyncHost.TickUnregisteredDiag();
        if (EnemySyncRegistry.SceneHash16() != hashAtStart) yield break; // another load took over
        if (EnemySyncRegistry.Count != _sentCount || EnemySyncRegistry.SceneHash16() != _sentHash)
            SendSceneReadyInternal();
    }

    private static readonly SequenceFilter StateSequence = new SequenceFilter();
    private static readonly AdaptiveInterpDelay EnemyInterpDelay = new AdaptiveInterpDelay(0.075f, 0.20f, 0.12f, 1f / 20f);
    internal static float CurrentEnemyInterpDelay => EnemyInterpDelay.CurrentDelay;
    private static ushort _stateSeqScene;

    // Host-only ids (spawned on the host, not here): rate-limited local creation attempts, reset per scene.
    private const float HostOnlyRetryInterval = 1f;
    private static readonly Dictionary<uint, float> HostOnlyAttempts = new Dictionary<uint, float>();
    // Clones whose original was not available yet: retried when their id shows up in the stream.
    private static readonly Dictionary<uint, EnemySpawnCloneEntry> PendingClones = new Dictionary<uint, EnemySpawnCloneEntry>();
    private static ushort _hostOnlyScene;

    private static void ResetPerSceneIfNeeded(ushort sceneHash)
    {
        if (sceneHash == _hostOnlyScene) return;
        _hostOnlyScene = sceneHash;
        HostOnlyAttempts.Clear();
        PendingClones.Clear();
        EnemyInterpDelay.Reset();
    }

    internal static void ApplyState(EnemyStateData d)
    {
        if (d.SceneHash != EnemySyncRegistry.SceneHash16()) return;
        if (d.SceneHash != _stateSeqScene) { _stateSeqScene = d.SceneHash; StateSequence.Reset(); }
        if (!StateSequence.Accept(d.Sequence)) return; // out-of-order / duplicate unreliable packet
        ResetPerSceneIfNeeded(d.SceneHash);
        EnemyInterpDelay.Observe(Time.unscaledTime);
        DashParryDebugLog.LogOnce("EnemySync.state." + d.SceneHash,
            $"[EnemySync] primer EnemyState en escena '{EnemySyncRegistry.GetCurrentSceneName()}' ({d.Enemies.Length} entradas, seq {d.Sequence})");

        for (int i = 0; i < d.Enemies.Length; i++)
        {
            EnemyStateEntry e = d.Enemies[i];
            CoopEnemyPuppet puppet = FindPuppet(e.NetId);
            if (puppet == null)
            {
                DashParryDebugLog.LogOnce("EnemySync.unknownState." + d.SceneHash + "." + e.NetId,
                    $"[EnemySync] EnemyState para id desconocido {e.NetId} (alive={(e.Flags & EnemyStateFlags.Alive) != 0}) pos=({e.X:F1},{e.Y:F1})");
                if ((e.Flags & EnemyStateFlags.Alive) == 0) continue;
                puppet = TryCreateMissing(e.NetId, "state");
                if (puppet == null) continue;
            }
            if (puppet.Alive && (e.Flags & EnemyStateFlags.Alive) != 0 && !puppet.gameObject.activeInHierarchy)
            {
                // Arena-spawned / hidden enemies: the host reports them alive, so show them here.
                DashParryDebugLog.LogOnce("EnemySync.activated." + e.NetId,
                    $"[EnemySync] puppet {e.NetId} '{puppet.name}' activado (host lo reporta vivo)");
            }
            puppet.ApplyState(e);
        }
        EnemySyncWorld.TryBindPendingBossBar();
    }

    internal static void ApplyFullSync(EnemyFullSyncData d)
    {
        if (d.SceneHash != EnemySyncRegistry.SceneHash16())
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] EnemyFullSync descartado (hash {d.SceneHash} != {EnemySyncRegistry.SceneHash16()})", Main.CoopLocal);
            return;
        }
        ResetPerSceneIfNeeded(d.SceneHash);
        StateSequence.Reset();

        var listed = new Dictionary<uint, EnemyFullSyncEntry>();
        for (int i = 0; i < d.Enemies.Length; i++) listed[d.Enemies[i].NetId] = d.Enemies[i];

        int applied = 0, hiddenAbsent = 0, deactivatedDead = 0, notFoundLocally = 0, created = 0;

        // Host-only ids: try to create them locally from their spawn point (or a pending clone).
        foreach (var kv in listed)
        {
            if (EnemySyncRegistry.TryGet(kv.Key, out _)) continue;
            notFoundLocally++;
            if (!kv.Value.Alive) continue;
            HostOnlyAttempts.Remove(kv.Key); // FullSync always gets a fresh attempt
            if (TryCreateMissing(kv.Key, "fullsync") != null) created++;
        }

        string scene = EnemySyncRegistry.GetCurrentSceneName();
        var toProcess = new List<EnemySyncRegistry.Entry>(EnemySyncRegistry.GetAll());
        foreach (var reg in toProcess)
        {
            Enemy enemy = reg.Enemy;
            if (enemy == null) continue;
            CoopEnemyPuppet puppet = enemy.GetComponent<CoopEnemyPuppet>();
            if (puppet == null) continue;

            if (!listed.TryGetValue(reg.NetId, out EnemyFullSyncEntry f))
            {
                // Not on the host (yet): hide, keep alive, so a later alive entry shows it again.
                puppet.Hide();
                hiddenAbsent++;
                DashParryDebugLog.LogOnce("EnemySync.absent." + d.SceneHash + "." + reg.NetId,
                    $"[EnemySync] FullSync: id {reg.NetId} '{puppet.name}' ausente en el host (scene '{scene}'), oculto");
            }
            else if (!f.Alive)
            {
                puppet.MarkDead();
                if (puppet.SpawnPoint != null)
                {
                    try { Core.Logic.EnemySpawner.AddConsumedSpawner(puppet.SpawnPoint); }
                    catch (Exception ex) { Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] AddConsumedSpawner (fullsync) failed: {ex.Message}", Main.CoopLocal); }
                }
                deactivatedDead++;
            }
            else
            {
                puppet.ApplyFull(f);
                applied++;
            }
        }

        Blasphemous.ModdingAPI.ModLog.Info(
            $"[EnemySync] EnemyFullSync aplicado: listed={listed.Count} applied={applied} hidden-absent={hiddenAbsent} deactivated-dead={deactivatedDead} host-only(not-found-locally)={notFoundLocally} host-only-created={created} scene-placed-local={EnemySyncRegistry.ScenePlacedCount} {EnemySyncDynamic.StatsText}",
            Main.CoopLocal);
    }

    /// <summary>Host -> client: scaling clones. Idempotent; clones whose original is missing stay pending.</summary>
    internal static void ApplySpawnClones(EnemySpawnCloneData d)
    {
        if (d.SceneHash != EnemySyncRegistry.SceneHash16())
        {
            DashParryDebugLog.LogOnce("EnemySync.cloneSceneMismatch." + d.SceneHash,
                $"[EnemySync] EnemySpawnClone descartado (hash {d.SceneHash} != {EnemySyncRegistry.SceneHash16()})");
            return;
        }
        ResetPerSceneIfNeeded(d.SceneHash);
        for (int i = 0; i < d.Clones.Length; i++) TryCreateClone(d.Clones[i], d.SceneHash);
    }

    private static CoopEnemyPuppet TryCreateClone(EnemySpawnCloneEntry c, ushort sceneHash)
    {
        CoopEnemyPuppet existing = FindPuppet(c.CloneNetId);
        if (existing != null) { PendingClones.Remove(c.CloneNetId); return existing; }

        if (!EnemySyncRegistry.TryGet(c.OrigNetId, out EnemySyncRegistry.Entry orig) || orig.Enemy == null)
        {
            // The original may itself be host-only here.
            TryCreateMissing(c.OrigNetId, "clone-original");
        }
        if (!EnemySyncRegistry.TryGet(c.OrigNetId, out orig) || orig.Enemy == null)
        {
            PendingClones[c.CloneNetId] = c;
            DashParryDebugLog.LogOnce("EnemySync.cloneNoOrig." + sceneHash + "." + c.CloneNetId,
                $"[EnemySync] clon {c.CloneNetId} (#{c.CloneIndex} de {c.OrigNetId}): original no encontrado localmente, pendiente");
            return null;
        }

        GameObject obj = null;
        try
        {
            GameObject src = orig.Enemy.gameObject;
            obj = UnityEngine.Object.Instantiate(src, src.transform.parent);
            obj.name = src.name + "_CoopClone_" + c.CloneIndex;
            Combat.CoopEnemyScaling.StripPersistence(obj);
            if (obj.GetComponent<Combat.CoopClonedEnemyTag>() == null) obj.AddComponent<Combat.CoopClonedEnemyTag>();
            obj.transform.position = new Vector3(c.X, c.Y, src.transform.position.z);

            Enemy clone = obj.GetComponent<Enemy>();
            if (clone == null) throw new InvalidOperationException("clone has no Enemy component");
            try { clone.Status.Dead = false; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncClient.cs:cloneDead"); }

            uint id = EnemySyncRegistry.RegisterClone(clone, c.OrigNetId, c.CloneIndex);
            if (id != c.CloneNetId) throw new InvalidOperationException($"clone id mismatch local={id} host={c.CloneNetId}");

            EnemySyncRegistry.NeutralizeAsPuppet(clone, null, id);
            CoopEnemyPuppet puppet = obj.GetComponent<CoopEnemyPuppet>();
            if (puppet == null) throw new InvalidOperationException("puppet attach failed");
            puppet.IsClone = true;
            puppet.Alive = true;
            puppet.Show(new Vector2(c.X, c.Y));
            PendingClones.Remove(c.CloneNetId);
            DashParryDebugLog.LogOnce("EnemySync.cloneCreated." + sceneHash + "." + c.CloneNetId,
                $"[EnemySync] clon {c.CloneNetId} '{obj.name}' creado (#{c.CloneIndex} de {c.OrigNetId})");
            return puppet;
        }
        catch (Exception ex)
        {
            if (obj != null) UnityEngine.Object.Destroy(obj);
            PendingClones.Remove(c.CloneNetId);
            DashParryDebugLog.LogOnce("EnemySync.cloneFailed." + sceneHash + "." + c.CloneNetId,
                $"[EnemySync] clon {c.CloneNetId} (#{c.CloneIndex} de {c.OrigNetId}) fallo: {ex.Message}", isWarning: true);
            return null;
        }
    }

    /// <summary>
    /// Client: an id the host has but this client does not. Pending clone -> create it; otherwise find its spawn
    /// point, clear the "already spawned / consumed" marks and call CreateEnemy (the postfix puppetizes it).
    /// Rate-limited per id.
    /// </summary>
    private static CoopEnemyPuppet TryCreateMissing(uint netId, string source)
    {
        ushort sceneHash = EnemySyncRegistry.SceneHash16();
        ResetPerSceneIfNeeded(sceneHash);

        float now = Time.unscaledTime;
        if (HostOnlyAttempts.TryGetValue(netId, out float last) && now - last < HostOnlyRetryInterval) return null;
        HostOnlyAttempts[netId] = now;

        if (PendingClones.TryGetValue(netId, out EnemySpawnCloneEntry pending))
            return TryCreateClone(pending, sceneHash);

        string key = "EnemySync.hostOnly." + sceneHash + "." + netId;
        if (EnemyNetIds.IsDynamicId(netId))
        {
            DashParryDebugLog.LogOnce(key,
                $"[EnemySync] host-only id {netId} ({source}): id runtime sin EnemySpawnDynamic aplicado (ver [EnemySync][Dynamic])");
            return null;
        }
        if (!EnemySyncRegistry.TryGetSpawnPointForId(netId, out EnemySpawnPoint spawn))
        {
            DashParryDebugLog.LogOnce(key,
                $"[EnemySync] host-only id {netId} ({source}): fallo, no hay EnemySpawnPoint con ese id (enemigo de escena, clon o boss)");
            return null;
        }

        if (EnemySyncRegistry.TryGetNetId(spawn, out uint localId) && localId != netId)
        {
            DashParryDebugLog.LogOnce(key,
                $"[EnemySync] host-only id {netId} ({source}): fallo, spawn '{spawn.name}' ya registrado localmente como {localId}");
            return null;
        }

        try
        {
            Traverse.Create(spawn).Property("HasEnemySpawned").SetValue(false);
            spawn.Consumed = false;
            RemoveConsumedSpawn(spawn);
            bool disabled = spawn.EnemySpawnDisabled;
            if (disabled) spawn.EnemySpawnDisabled = false;
            try { spawn.CreateEnemy(); }
            finally { if (disabled) spawn.EnemySpawnDisabled = true; }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce(key,
                $"[EnemySync] host-only id {netId} ({source}): fallo en CreateEnemy de '{spawn.name}': {ex.Message}", isWarning: true);
            return null;
        }

        CoopEnemyPuppet puppet = FindPuppet(netId);
        DashParryDebugLog.LogOnce(key, puppet != null
            ? $"[EnemySync] host-only id {netId} ({source}): creado desde spawn '{spawn.name}'"
            : $"[EnemySync] host-only id {netId} ({source}): fallo, CreateEnemy de '{spawn.name}' no produjo un puppet registrado");
        return puppet;
    }

    /// <summary>EnemySpawner keeps consumed spawn positions in a private list; remove this spawn's position from it.</summary>
    private static void RemoveConsumedSpawn(EnemySpawnPoint spawn)
    {
        try
        {
            var spawner = Core.Logic != null ? Core.Logic.EnemySpawner : null;
            if (spawner == null) return;
            var list = Traverse.Create(spawner).Field("consumedSpawns").GetValue() as IList;
            if (list == null) return;
            object pos = spawn.transform.position;
            int guard = 0;
            while (list.Contains(pos) && guard++ < 16) list.Remove(pos);
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncClient.cs:RemoveConsumedSpawn"); }
    }

    internal static void ApplyEvent(EnemyEventData d)
    {
        try
        {
            if (d.Kind == EnemyEventData.KIND_DEATH)
            {
                if (d.SceneHash != EnemySyncRegistry.SceneHash16()) return;
                PendingClones.Remove(d.NetId);
                CoopEnemyPuppet puppet = FindPuppet(d.NetId);
                if (puppet == null) return;
                puppet.MarkDead();
                if (puppet.IsBoss) EnemySyncWorld.OnClientBossDied(d.NetId);
                if (puppet.SpawnPoint != null) Core.Logic.EnemySpawner.AddConsumedSpawner(puppet.SpawnPoint);
            }
            else if (d.Kind == EnemyEventData.KIND_RESPAWN_ALL)
            {
                ApplyRespawn(d);
            }
        }
        catch (Exception ex)
        {
            Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] ApplyEvent kind={d.Kind} failed: {ex}", Main.CoopLocal);
        }
    }

    private static void ApplyRespawn(EnemyEventData d)
    {
        var spawner = Core.Logic.EnemySpawner;
        bool respawn = d.KillerSlot == 1;
        if (!respawn || d.SceneHash != EnemySyncRegistry.SceneHash16())
        {
            spawner.Reset();
            return;
        }

        // Dead puppets keep SpawnPoint.HasEnemySpawned = true (OnDeath never fired locally): clear it so
        // RespawnDeadEnemies re-creates them; the CreateEnemy postfix re-registers and neutralizes the new instance.
        var toProcess = new List<EnemySyncRegistry.Entry>(EnemySyncRegistry.GetAll());
        int reset = 0;
        foreach (var reg in toProcess)
        {
            try
            {
                CoopEnemyPuppet puppet = reg.Enemy != null ? reg.Enemy.GetComponent<CoopEnemyPuppet>() : null;
                bool dead = reg.Enemy == null || (puppet != null && !puppet.Alive);
                if (!dead || reg.SpawnPoint == null) continue;
                Traverse.Create(reg.SpawnPoint).Property("HasEnemySpawned").SetValue(false);
                if (reg.Enemy != null) UnityEngine.Object.Destroy(reg.Enemy.gameObject);
                reset++;
            }
            catch (Exception ex)
            {
                Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] respawn prep failed: {ex.Message}", Main.CoopLocal);
            }
        }
        spawner.RespawnDeadEnemies();
        Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] RespawnAll aplicado: puppets muertos reiniciados={reset}", Main.CoopLocal);
    }

    private static CoopEnemyPuppet FindPuppet(uint netId)
    {
        if (!EnemySyncRegistry.TryGet(netId, out EnemySyncRegistry.Entry reg)) return null;
        if (reg.Enemy == null) return null;
        return reg.Enemy.GetComponent<CoopEnemyPuppet>();
    }
}

/// <summary>Online client: the local (mirror) penitent can never damage/kill puppets.</summary>
[HarmonyPatch(typeof(EnemyDamageArea), nameof(EnemyDamageArea.TakeDamage))]
internal static class EnemyDamageArea_TakeDamage_OnlineClientGuard_Patch
{
    private static bool Prefix(Hit hit, bool force)
    {
        return !CoopNetworkManager.IsOnlineClient;
    }
}

[HarmonyPatch(typeof(Entity), nameof(Entity.Damage), new[] { typeof(float), typeof(string) })]
internal static class Entity_Damage_PuppetGuard_Patch
{
    private static bool Prefix(Entity __instance, float amount, string impactAudioId)
    {
        if (!CoopNetworkManager.IsOnlineClient) return true;
        return __instance.GetComponent<CoopEnemyPuppet>() == null;
    }
}
