using System;
using Framework.FrameworkCore;
using System.Collections.Generic;
using Framework.Managers;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Host side of the enemy sync (step B): 20 Hz EnemyState broadcaster + SceneReady handler / EnemyFullSync reply.
/// See Modding/ENEMY_SYNC_SPEC.md.
/// </summary>
internal static class EnemySyncHost
{
    private const float BroadcastInterval = 1f / 20f;
    private const float FullRefreshInterval = 1f;
    private const float RangeSqr = 40f * 40f;
    private const float PosDelta = 0.02f;

    private static readonly Dictionary<uint, EnemyStateEntry> LastSent = new Dictionary<uint, EnemyStateEntry>();
    private static readonly List<Vector2> PlayerPositions = new List<Vector2>();
    private static float _nextBroadcast;
    private static float _nextFullRefresh;
    private static ushort _sequence;
    private static ushort _lastSceneHash;

    private static bool _deathSubscribed;

    private static readonly Dictionary<CSteamID, float> _lastSceneResend = new Dictionary<CSteamID, float>();
    private const float SceneResendMinInterval = 2f;

    private static string _diagScene = "";
    private static float _diagDueTime = -1f;
    private static string _diagLoggedScene = "";

    /// <summary>Diagnostic (host + client): ~1s after a scene is first seen, log enemies present in the scene but not in the registry.</summary>
    internal static void TickUnregisteredDiag()
    {
        string scene = EnemySyncRegistry.GetCurrentSceneName();
        if (string.IsNullOrEmpty(scene)) return;
        if (scene != _diagScene)
        {
            _diagScene = scene;
            _diagDueTime = Time.unscaledTime + 1f;
            return;
        }
        if (_diagDueTime < 0f || Time.unscaledTime < _diagDueTime) return;
        _diagDueTime = -1f;
        if (_diagLoggedScene == scene) return;
        _diagLoggedScene = scene;
        try
        {
            var registered = new HashSet<Enemy>();
            foreach (var reg in EnemySyncRegistry.GetAll()) if (reg.Enemy != null) registered.Add(reg.Enemy);
            int count = 0;
            foreach (Enemy en in UnityEngine.Object.FindObjectsOfType<Enemy>())
            {
                if (en == null || registered.Contains(en)) continue;
                count++;
                Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync][Unregistered] scene='{scene}' '{en.name}' type={en.GetType().Name} active={en.gameObject.activeInHierarchy} pos={en.transform.position}", Main.CoopLocal);
            }
            Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync][Unregistered] scene='{scene}' total sin registrar={count} (registrados={EnemySyncRegistry.Count})", Main.CoopLocal);
        }
        catch (Exception ex)
        {
            Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync][Unregistered] diag failed: {ex.Message}", Main.CoopLocal);
        }
    }

    private static string _cloneDiagScene = "";
    private static int _unregisteredClones;

    /// <summary>
    /// Host (and offline): CoopEnemyScaling created scaling clone #cloneIndex of original. Registers it under a
    /// deterministic id derived from the original's net id so it is streamed like any other enemy, and (online host)
    /// tells clients to mirror it.
    /// </summary>
    internal static void OnScalingCloneCreated(Enemy original, Enemy clone, int cloneIndex)
    {
        try
        {
            string scene = EnemySyncRegistry.GetCurrentSceneName();
            if (scene != _cloneDiagScene) { _cloneDiagScene = scene; _unregisteredClones = 0; }

            if (!EnemySyncRegistry.TryGetNetId(original, out uint origId))
            {
                _unregisteredClones++;
                if (CoopNetworkManager.IsOnlineHost)
                    DashParryDebugLog.LogOnce("EnemySync.cloneNoOrig." + scene + "." + original.name + "." + cloneIndex,
                        $"[EnemySync] clone #{cloneIndex} of '{original.name}' not synced: original has no net id (scene-placed enemy)");
                return;
            }

            uint cloneId = EnemySyncRegistry.RegisterClone(clone, origId, cloneIndex);
            if (cloneId == 0)
            {
                _unregisteredClones++;
                Blasphemous.ModdingAPI.ModLog.Warn($"[EnemySync] clone #{cloneIndex} of {origId} '{original.name}': id collision, not synced", Main.CoopLocal);
                return;
            }

            if (!CoopNetworkManager.IsOnlineHost) return;
            Vector3 p = clone.transform.position;
            byte[] packet = EnemyCloneCodec.Serialize(new EnemySpawnCloneData
            {
                SceneHash = EnemySyncRegistry.SceneHash16(),
                Clones = new[] { new EnemySpawnCloneEntry { OrigNetId = origId, CloneIndex = (byte)cloneIndex, CloneNetId = cloneId, X = p.x, Y = p.y } }
            });
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
        catch (Exception ex)
        {
            Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] OnScalingCloneCreated failed: {ex.Message}", Main.CoopLocal);
        }
    }

    /// <summary>Late joiner / SceneReady: send every live clone so the client can mirror it before the FullSync.</summary>
    private static int SendClonesTo(CSteamID target, ushort sceneHash)
    {
        var list = new List<EnemySpawnCloneEntry>();
        foreach (var reg in EnemySyncRegistry.GetAll())
        {
            if (!reg.IsClone || reg.Enemy == null) continue;
            bool dead = false;
            try { dead = reg.Enemy.Status.Dead; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:SendClonesTo"); }
            if (dead) continue;
            Vector3 p = reg.Enemy.transform.position;
            list.Add(new EnemySpawnCloneEntry { OrigNetId = reg.OrigNetId, CloneIndex = (byte)reg.CloneIndex, CloneNetId = reg.NetId, X = p.x, Y = p.y });
        }
        if (list.Count == 0) return 0;
        byte[] packet = EnemyCloneCodec.Serialize(new EnemySpawnCloneData { SceneHash = sceneHash, Clones = list.ToArray() });
        CoopNetworkManager.SendPacket(target, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        return list.Count;
    }

    private static int CountUnregisteredInScene()
    {
        try
        {
            var registered = new HashSet<Enemy>();
            foreach (var reg in EnemySyncRegistry.GetAll()) if (reg.Enemy != null) registered.Add(reg.Enemy);
            int count = 0;
            foreach (Enemy en in UnityEngine.Object.FindObjectsOfType<Enemy>())
                if (en != null && !registered.Contains(en)) count++;
            return count;
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:CountUnregistered"); return -1; }
    }

    private static void EnsureDeathSubscribed()
    {
        if (_deathSubscribed) return;
        _deathSubscribed = true;
        Entity.Death += OnEntityDeath;
    }

    private static void OnEntityDeath(Entity entity)
    {
        try
        {
            if (!CoopNetworkManager.IsOnlineHost) return;
            Enemy enemy = entity as Enemy;
            if (enemy == null) return;
            if (!EnemySyncRegistry.TryGetNetId(enemy, out uint netId)) return;

            byte[] packet = CoopNetworkProtocol.SerializeEnemyEvent(new EnemyEventData
            {
                Kind = EnemyEventData.KIND_DEATH,
                NetId = netId,
                SceneHash = EnemySyncRegistry.SceneHash16(),
                KillerSlot = -1
            });
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] OnEntityDeath failed: {ex}", Main.CoopLocal);
        }
    }

    /// <summary>Host: EnemySpawner.RespawnDeadEnemies (respawn = true) or Reset (false) happened.</summary>
    internal static void BroadcastRespawn(bool respawn)
    {
        try
        {
            if (!CoopNetworkManager.IsOnlineHost) return;
            LastSent.Clear();
            byte[] packet = CoopNetworkProtocol.SerializeEnemyEvent(new EnemyEventData
            {
                Kind = EnemyEventData.KIND_RESPAWN_ALL,
                NetId = 0,
                SceneHash = EnemySyncRegistry.SceneHash16(),
                KillerSlot = (sbyte)(respawn ? 1 : 0)
            });
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] RespawnAll enviado (respawn={respawn})", Main.CoopLocal);
        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] BroadcastRespawn failed: {ex}", Main.CoopLocal);
        }
    }

    internal static void Tick()
    {
        EnsureDeathSubscribed();
        TickUnregisteredDiag();
        EnemySyncDynamic.HostTick();
        EnemySyncBossParts.HostTick();
        EnemySyncAttacks.HostTick();
        EnemySyncAttacksAudio.HostTick();
        if (Time.time < _nextBroadcast) return;
        // Accumulator: keeps the broadcast cadence at BroadcastInterval instead of quantizing to the frame rate.
        _nextBroadcast += BroadcastInterval;
        if (Time.time - _nextBroadcast > BroadcastInterval) _nextBroadcast = Time.time;

        if (EnemySyncRegistry.Count == 0) return;

        ushort sceneHash = EnemySyncRegistry.SceneHash16();
        if (sceneHash != _lastSceneHash)
        {
            _lastSceneHash = sceneHash;
            LastSent.Clear();
        }

        CollectPlayerPositions();
        if (PlayerPositions.Count == 0) return;

        bool full = Time.time >= _nextFullRefresh;
        if (full) _nextFullRefresh = Time.time + FullRefreshInterval;

        var entries = new List<EnemyStateEntry>();
        foreach (var reg in EnemySyncRegistry.GetAll())
        {
            Enemy enemy = reg.Enemy;
            if (enemy == null || !enemy.gameObject.activeInHierarchy) continue;

            Vector3 p = enemy.transform.position;
            if (!reg.IsBoss && !InRange(p)) continue; // bosses are always streamed (big arenas, boss bar)

            EnemyStateEntry e = BuildEntry(reg.NetId, enemy, p);

            if (!full && LastSent.TryGetValue(reg.NetId, out EnemyStateEntry prev))
            {
                float dx = e.X - prev.X, dy = e.Y - prev.Y;
                bool changed = (dx * dx + dy * dy) > PosDelta * PosDelta
                    || e.AnimShortHash != prev.AnimShortHash
                    || e.Hp != prev.Hp
                    || e.Flags != prev.Flags;
                if (!changed) continue;
            }

            LastSent[reg.NetId] = e;
            entries.Add(e);
        }

        if (entries.Count == 0) return;

        foreach (EnemyStateEntry[] chunk in CoopNetworkProtocol.ChunkEnemyStates(entries))
        {
            byte[] packet = CoopNetworkProtocol.SerializeEnemyState(new EnemyStateData
            {
                Sequence = ++_sequence,
                SceneHash = sceneHash,
                Enemies = chunk
            });
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_STATE, EP2PSend.k_EP2PSendUnreliableNoDelay);
        }
    }

    private static void CollectPlayerPositions()
    {
        PlayerPositions.Clear();
        for (int i = 0; i < CoopPlayerRegistry.MaxPlayers; i++)
        {
            Penitent pen = CoopPlayerRegistry.GetSlot(i)?.Instance;
            if (pen == null && i == 0) pen = Core.Logic?.Penitent;
            if (pen == null || !pen.gameObject.activeInHierarchy) continue;
            Vector3 pp = pen.transform.position;
            PlayerPositions.Add(new Vector2(pp.x, pp.y));
        }
    }

    private static bool InRange(Vector3 p)
    {
        for (int i = 0; i < PlayerPositions.Count; i++)
        {
            float dx = PlayerPositions[i].x - p.x, dy = PlayerPositions[i].y - p.y;
            if (dx * dx + dy * dy <= RangeSqr) return true;
        }
        return false;
    }

    private static ushort ClampHp(float v)
    {
        if (v <= 0f) return 0;
        if (v >= ushort.MaxValue) return ushort.MaxValue;
        return (ushort)v;
    }

    private static EnemyStateEntry BuildEntry(uint netId, Enemy enemy, Vector3 p)
    {
        float life = 1f; // if Stats.Life can't be read, treat as alive (do not mark dead)
        try { life = enemy.Stats.Life.Current; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:182"); }

        bool dead = false;
        try { dead = enemy.Status.Dead; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:185"); }

        EnemyStateFlags flags = EnemyStateFlags.None;
        if (!dead && life > 0f) flags |= EnemyStateFlags.Alive;
        if (enemy.Status.Orientation == EntityOrientation.Left) flags |= EnemyStateFlags.FacingLeft;
        SpriteRenderer sr = enemy.SpriteRenderer;
        if (sr == null || sr.enabled) flags |= EnemyStateFlags.Visible;

        int hash = 0;
        byte norm = 0;
        Animator anim = enemy.Animator;
        if (anim != null)
        {
            try
            {
                AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                hash = info.shortNameHash;
                float t = info.normalizedTime;
                t = t - Mathf.Floor(t);
                norm = (byte)Mathf.Clamp(Mathf.RoundToInt(t * 255f), 0, 255);
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:206"); }
        }

        return new EnemyStateEntry
        {
            NetId = netId,
            X = p.x,
            Y = p.y,
            Flags = flags,
            AnimShortHash = hash,
            AnimNormTime = norm,
            Hp = ClampHp(life)
        };
    }

    internal static void HandleSceneReady(CSteamID sender, byte[] data)
    {
        SceneReadyData d = CoopNetworkProtocol.DeserializeSceneReady(data);
        ushort hostHash = EnemySyncRegistry.SceneHash16();
        int slot = CoopNetworkManager.TryGetClientSlot(sender, out int s) ? s : -1;

        if (d.SceneHash != hostHash)
        {
            Blasphemous.ModdingAPI.ModLog.Warn($"[EnemySync] SceneReady slot {slot}: scene hash mismatch host={hostHash} client={d.SceneHash} (host scene '{EnemySyncRegistry.GetCurrentSceneName()}'), ignorado", Main.CoopLocal);

            bool changing = Core.LevelManager != null && Core.LevelManager.InsideChangeLevel;
            if (!changing && CoopNetworkManager.Instance != null)
            {
                float now = Time.unscaledTime;
                if (!_lastSceneResend.TryGetValue(sender, out float last) || now - last >= SceneResendMinInterval)
                {
                    _lastSceneResend[sender] = now;
                    string hostScene = EnemySyncRegistry.GetCurrentSceneName();
                    if (!string.IsNullOrEmpty(hostScene))
                    {
                        Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] reenviando escena '{hostScene}' a slot {slot} tras mismatch", Main.CoopLocal);
                        CoopNetworkManager.Instance.SendSceneChangeTo(sender, hostScene);
                    }
                }
            }
            return;
        }

        var clientIds = new HashSet<uint>(d.NetIds);
        var hostIds = new HashSet<uint>();
        var full = new List<EnemyFullSyncEntry>();
        foreach (var reg in EnemySyncRegistry.GetAll())
        {
            hostIds.Add(reg.NetId);
            Enemy enemy = reg.Enemy;
            bool alive = false;
            ushort hp = 0;
            float x, y;
            if (enemy != null)
            {
                Vector3 p = enemy.transform.position;
                x = p.x; y = p.y;
                // Unreadable stats must not report a living enemy as dead (the client would hide it for good).
                float life = 1f;
                bool dead = false;
                try { life = enemy.Stats.Life.Current; hp = ClampHp(life); }
                catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:FullSyncLife"); }
                try { dead = enemy.Status.Dead; }
                catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncHost.cs:FullSyncDead"); }
                alive = !dead && life > 0f;
                // Inactive scene-placed / runtime enemy (e.g. a boss waiting for its fight): leave it out so the
                // client keeps it hidden but alive; the state stream shows it once the host activates it.
                if (alive && (reg.IsScenePlaced || reg.IsDynamic) && !enemy.gameObject.activeInHierarchy) continue;
            }
            else
            {
                Vector3 p = reg.SpawnPoint != null ? reg.SpawnPoint.transform.position : Vector3.zero;
                x = p.x; y = p.y;
            }
            full.Add(new EnemyFullSyncEntry { NetId = reg.NetId, Alive = alive, Hp = hp, X = x, Y = y });
        }

        var missing = new List<uint>();
        foreach (uint id in hostIds) if (!clientIds.Contains(id)) missing.Add(id);
        var extra = new List<uint>();
        foreach (uint id in clientIds) if (!hostIds.Contains(id)) extra.Add(id);

        Blasphemous.ModdingAPI.ModLog.Info(
            $"[EnemySync] SceneReady slot {slot}: host={hostIds.Count} client={clientIds.Count} missing-on-client={missing.Count} extra-on-client={extra.Count}"
            + (missing.Count > 0 ? " missingIds=[" + JoinIds(missing) + "]" : "")
            + (extra.Count > 0 ? " extraIds=[" + JoinIds(extra) + "]" : ""), Main.CoopLocal);

        int clonesSent = SendClonesTo(sender, hostHash); // same reliable channel: clones exist before the FullSync lands
        int dynamicSent = EnemySyncDynamic.SendLiveTo(sender, hostHash); // runtime enemies too
        Blasphemous.ModdingAPI.ModLog.Info(
            $"[EnemySync] FullSync summary scene='{EnemySyncRegistry.GetCurrentSceneName()}' registered={EnemySyncRegistry.Count - EnemySyncRegistry.CloneCount} scene-placed={EnemySyncRegistry.ScenePlacedCount} clones={EnemySyncRegistry.CloneCount} (sent {clonesSent}) dynamic-live-sent={dynamicSent} {EnemySyncDynamic.StatsText} unregistered-in-scene={CountUnregisteredInScene()} unregistered-clones={(_cloneDiagScene == EnemySyncRegistry.GetCurrentSceneName() ? _unregisteredClones : 0)}",
            Main.CoopLocal);

        // Single reliable packet (Steam allows up to 1 MB); not chunked so the client can treat absence as "hide".
        byte[] packet = CoopNetworkProtocol.SerializeEnemyFullSync(new EnemyFullSyncData
        {
            SceneHash = hostHash,
            Enemies = full.ToArray()
        });
        CoopNetworkManager.SendPacket(sender, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);

        EnemySyncWorld.SendSceneStateTo(sender);
    }

    private static string JoinIds(List<uint> ids)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < ids.Count && i < 10; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(ids[i]);
        }
        if (ids.Count > 10) sb.Append(",...");
        return sb.ToString();
    }
}

/// <summary>Host: broadcast respawn / reset of the enemy spawner so clients mirror consumedSpawns.</summary>
[HarmonyLib.HarmonyPatch(typeof(Gameplay.GameControllers.Enemies.Framework.IA.EnemySpawner), nameof(Gameplay.GameControllers.Enemies.Framework.IA.EnemySpawner.RespawnDeadEnemies))]
internal static class EnemySpawner_RespawnDeadEnemies_EnemySync_Patch
{
    private static void Postfix() { EnemySyncHost.BroadcastRespawn(true); }
}

[HarmonyLib.HarmonyPatch(typeof(Gameplay.GameControllers.Enemies.Framework.IA.EnemySpawner), nameof(Gameplay.GameControllers.Enemies.Framework.IA.EnemySpawner.Reset))]
internal static class EnemySpawner_Reset_EnemySync_Patch
{
    private static void Postfix() { EnemySyncHost.BroadcastRespawn(false); }
}
