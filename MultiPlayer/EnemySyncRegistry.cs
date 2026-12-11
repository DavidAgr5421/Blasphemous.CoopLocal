using System;
using System.Collections.Generic;
using Blasphemous.CoopLocal.Combat;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.Framework.Attack;
using Gameplay.GameControllers.Enemies.Framework.IA;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Gameplay.GameControllers.Penitent.Damage;
using HarmonyLib;
using Tools.Level.Layout;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Per-scene registry netId -> (Enemy, EnemySpawnPoint). Filled by a Postfix on EnemySpawnPoint.CreateEnemy
/// (both host and client), cleared on LevelManager.OnBeforeLevelLoad. See Modding/ENEMY_SYNC_SPEC.md.
/// </summary>
internal static class EnemySyncRegistry
{
    internal struct Entry
    {
        public uint NetId;
        public Enemy Enemy;
        public EnemySpawnPoint SpawnPoint;
        /// <summary>Enemy-scaling clone (CoopEnemyScaling): no spawn point, id derived from (OrigNetId, CloneIndex).</summary>
        public bool IsClone;
        public uint OrigNetId;
        public int CloneIndex;
        /// <summary>Placed directly in the scene (no spawn point): id from EnemyNetIds.AssignScenePlacedNetIds.</summary>
        public bool IsScenePlaced;
        /// <summary>Created at runtime on the host (minion / summon): host-assigned id in the dynamic range.</summary>
        public bool IsDynamic;
        public string PrefabKey;
        public uint OwnerNetId;
        public bool IsBoss;
    }

    private static readonly Dictionary<uint, Entry> ById = new Dictionary<uint, Entry>();
    private static readonly Dictionary<EnemySpawnPoint, uint> BySpawn = new Dictionary<EnemySpawnPoint, uint>();
    private static readonly Dictionary<uint, int> OrdinalCounters = new Dictionary<uint, int>();
    private static string _sceneName = "";
    private static bool _loggedThisScene;

    // Deterministic spawn point -> net id table for the current scene (host and client compute the same ids).
    private static readonly Dictionary<EnemySpawnPoint, uint> SpawnTable = new Dictionary<EnemySpawnPoint, uint>();
    private static readonly Dictionary<uint, EnemySpawnPoint> SpawnById = new Dictionary<uint, EnemySpawnPoint>();
    private static string _spawnTableScene;

    public static string SceneName => _sceneName;

    public static IEnumerable<Entry> GetAll() => ById.Values;

    public static int Count => ById.Count;

    public static bool TryGet(uint netId, out Entry entry) => ById.TryGetValue(netId, out entry);

    public static bool TryGetNetId(EnemySpawnPoint spawn, out uint netId) => BySpawn.TryGetValue(spawn, out netId);

    public static ushort SceneHash16() => SceneHash16(GetCurrentSceneName());

    public static ushort SceneHash16(string sceneName)
    {
        uint h = EnemyNetIds.Fnv1a(EnemyNetIds.FnvOffset, sceneName ?? "");
        return (ushort)((h >> 16) ^ (h & 0xFFFF));
    }

    internal static string GetCurrentSceneName()
    {
        try
        {
            var lvl = Core.LevelManager != null ? Core.LevelManager.currentLevel : null;
            return lvl != null && lvl.LevelName != null ? lvl.LevelName : "";
        }
        catch { return ""; }
    }

    internal static bool TryGetNetId(Enemy enemy, out uint netId)
    {
        netId = 0;
        if (enemy == null) return false;
        foreach (var kv in ById)
        {
            if (kv.Value.Enemy == enemy) { netId = kv.Key; return true; }
        }
        return false;
    }

    /// <summary>A spawn point re-created its enemy (respawn): keep the same netId, point it at the new instance.</summary>
    internal static void ReplaceEnemy(uint netId, Enemy enemy)
    {
        if (ById.TryGetValue(netId, out Entry e))
        {
            e.Enemy = enemy;
            ById[netId] = e;
        }
    }

    internal static void Clear()
    {
        _scenePlacedScene = null;
        _scenePlacedCount = 0;
        ById.Clear();
        BySpawn.Clear();
        OrdinalCounters.Clear();
        SpawnTable.Clear();
        SpawnById.Clear();
        _spawnTableScene = null;
        _loggedThisScene = false;
        _sceneName = "";
    }

    private static string NamePath(Transform t)
    {
        var parts = new List<string>();
        for (; t != null; t = t.parent) parts.Add(t.name ?? "");
        parts.Reverse();
        return string.Join("/", parts.ToArray());
    }

    private static string SiblingPath(Transform t)
    {
        var parts = new List<string>();
        for (; t != null; t = t.parent) parts.Add(t.GetSiblingIndex().ToString());
        parts.Reverse();
        return string.Join("/", parts.ToArray());
    }

    /// <summary>
    /// (Re)builds the deterministic spawn point -> net id table for the scene from every EnemySpawnPoint present in
    /// loaded scenes (active or not). Ties at the same rounded position are ordered by hierarchy path, not by
    /// registration order, so host and client agree (see EnemyNetIds.AssignSpawnNetIds).
    /// </summary>
    private static void BuildSpawnTable(string scene)
    {
        SpawnTable.Clear();
        SpawnById.Clear();
        _spawnTableScene = scene;
        try
        {
            var points = new List<EnemySpawnPoint>();
            var keys = new List<EnemySpawnKey>();
            foreach (EnemySpawnPoint sp in Resources.FindObjectsOfTypeAll<EnemySpawnPoint>())
            {
                if (sp == null || sp.hideFlags != HideFlags.None) continue;
                if (!sp.gameObject.scene.IsValid()) continue; // prefab / asset
                Vector3 p = sp.transform.position;
                points.Add(sp);
                keys.Add(new EnemySpawnKey
                {
                    Scene = scene,
                    XCenti = Mathf.RoundToInt(p.x * 100f),
                    YCenti = Mathf.RoundToInt(p.y * 100f),
                    NamePath = NamePath(sp.transform),
                    SiblingPath = SiblingPath(sp.transform)
                });
            }
            uint[] ids = EnemyNetIds.AssignSpawnNetIds(keys);
            for (int i = 0; i < points.Count; i++)
            {
                SpawnTable[points[i]] = ids[i];
                SpawnById[ids[i]] = points[i];
            }
        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null)
                Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] spawn table build failed: {ex.Message}", Main.CoopLocal);
        }
    }

    private static void EnsureSpawnTable(string scene)
    {
        if (_spawnTableScene != scene) BuildSpawnTable(scene);
    }

    /// <summary>Client: spawn point that owns netId in the current scene (for host-only ids), if any.</summary>
    internal static bool TryGetSpawnPointForId(uint netId, out EnemySpawnPoint spawn)
    {
        string scene = GetCurrentSceneName();
        EnsureSpawnTable(scene);
        if (SpawnById.TryGetValue(netId, out spawn) && spawn != null) return true;
        // Spawn points may have been loaded after the table was built: rebuild once and retry.
        BuildSpawnTable(scene);
        return SpawnById.TryGetValue(netId, out spawn) && spawn != null;
    }

    /// <summary>Called on level load (host and client) so the table reflects the fully loaded scene.</summary>
    internal static void RebuildSpawnTable() => BuildSpawnTable(GetCurrentSceneName());

    private static void ResetForScene(string scene)
    {
        if (ById.Count > 0 && Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Warn(
                $"[EnemySync] level name changed '{_sceneName}' -> '{scene}' without OnBeforeLevelLoad: dropping {ById.Count} registered enemies",
                Main.CoopLocal);
        }
        ById.Clear();
        BySpawn.Clear();
        OrdinalCounters.Clear();
        _loggedThisScene = false;
        _sceneName = scene;
    }

    internal static uint Register(EnemySpawnPoint spawn, Enemy enemy)
    {
        if (BySpawn.TryGetValue(spawn, out uint existing)) return existing;

        string scene = GetCurrentSceneName();
        if (_sceneName != scene) ResetForScene(scene); // first registration of this scene

        EnsureSpawnTable(scene);
        if (!SpawnTable.TryGetValue(spawn, out uint netId))
        {
            BuildSpawnTable(scene); // spawn point appeared after the table was built
            SpawnTable.TryGetValue(spawn, out netId);
        }

        if (netId == 0 || (ById.TryGetValue(netId, out Entry clash) && clash.SpawnPoint != spawn))
        {
            // Not in the table (or a rebuild shifted ordinals): legacy ordinal path, skipping ids already taken.
            Vector3 p = spawn.transform.position;
            uint h = EnemyNetIds.PositionHash(scene, Mathf.RoundToInt(p.x * 100f), Mathf.RoundToInt(p.y * 100f));
            OrdinalCounters.TryGetValue(h, out int ordinal);
            do { netId = EnemyNetIds.SpawnNetId(h, ordinal++); } while (ById.ContainsKey(netId));
            OrdinalCounters[h] = ordinal;
            DashParryDebugLog.LogOnce("EnemySync.fallbackId." + scene + "." + netId,
                $"[EnemySync] spawn '{spawn.name}' not in the deterministic table, fallback id {netId} (may differ between host and client)");
        }

        ById[netId] = new Entry { NetId = netId, Enemy = enemy, SpawnPoint = spawn, IsBoss = SafeIsBoss(enemy) };
        BySpawn[spawn] = netId;
        return netId;
    }

    internal static bool SafeIsBoss(Enemy enemy)
    {
        try { return enemy != null && BossTargetController.IsBoss(enemy); }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:SafeIsBoss"); return false; }
    }

    // ---- scene-placed enemies ----

    private static string _scenePlacedScene;
    private static int _scenePlacedCount;

    /// <summary>True once RegisterScenePlaced ran for the current level (dynamic detection starts after it).</summary>
    internal static bool ScenePlacedReady
    {
        get { string s = GetCurrentSceneName(); return !string.IsNullOrEmpty(s) && _scenePlacedScene == s; }
    }

    internal static int ScenePlacedCount => _scenePlacedCount;

    /// <summary>Scaling clones, test dummies and our own mirrors never take part in scene / dynamic detection.</summary>
    internal static bool IsSyncCandidate(Enemy en)
    {
        if (en == null) return false;
        try
        {
            if (en.hideFlags != HideFlags.None) return false;
            if (!en.gameObject.scene.IsValid()) return false; // prefab / asset
            if (en.GetComponent<CoopClonedEnemyTag>() != null) return false;
            if (TypeNameInChain(en.GetType(), "TestDummyEnemy")) return false;
            if (!string.IsNullOrEmpty(en.Id) && en.Id.StartsWith("DUMMY", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:IsSyncCandidate"); return false; }
    }

    /// <summary>
    /// Level load (host and client, online only): registers every Enemy present in the loaded scenes (active or not)
    /// that has no id yet (not spawn-point created, not a scaling clone) under a deterministic id. On the online
    /// client each one is neutralized and puppetized like spawn-point enemies.
    /// </summary>
    internal static void RegisterScenePlaced()
    {
        string scene = GetCurrentSceneName();
        if (string.IsNullOrEmpty(scene) || _scenePlacedScene == scene) return;
        if (_sceneName != scene) ResetForScene(scene);
        _scenePlacedScene = scene;
        _scenePlacedCount = 0;
        int bosses = 0;
        try
        {
            var registered = new HashSet<Enemy>();
            foreach (var e in ById.Values) if (e.Enemy != null) registered.Add(e.Enemy);

            var enemies = new List<Enemy>();
            var keys = new List<EnemySpawnKey>();
            foreach (Enemy en in Resources.FindObjectsOfTypeAll<Enemy>())
            {
                if (!IsSyncCandidate(en) || registered.Contains(en)) continue;
                Vector3 p = en.transform.position;
                enemies.Add(en);
                keys.Add(new EnemySpawnKey
                {
                    Scene = scene,
                    XCenti = Mathf.RoundToInt(p.x * 100f),
                    YCenti = Mathf.RoundToInt(p.y * 100f),
                    NamePath = NamePath(en.transform),
                    SiblingPath = SiblingPath(en.transform)
                });
            }

            uint[] ids = EnemyNetIds.AssignScenePlacedNetIds(keys);
            bool client = CoopNetworkManager.IsOnlineClient;
            for (int i = 0; i < enemies.Count; i++)
            {
                uint id = ids[i];
                if (ById.ContainsKey(id))
                {
                    DashParryDebugLog.LogOnce("EnemySync.scenePlacedClash." + scene + "." + id,
                        $"[EnemySync] scene-placed '{keys[i].NamePath}' id {id} already taken, not synced", isWarning: true);
                    continue;
                }
                bool isBoss = SafeIsBoss(enemies[i]);
                if (isBoss) bosses++;
                ById[id] = new Entry { NetId = id, Enemy = enemies[i], IsScenePlaced = true, IsBoss = isBoss };
                _scenePlacedCount++;
                if (client) NeutralizeAsPuppet(enemies[i], null, id);
            }
        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null)
                Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] scene-placed registration failed: {ex}", Main.CoopLocal);
        }
        if (Main.CoopLocal != null)
            Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] scene-placed registrados={_scenePlacedCount} (bosses={bosses}) en '{scene}' (total={ById.Count})", Main.CoopLocal);
    }

    // ---- runtime (dynamic) enemies ----

    private static uint _dynamicCounter;

    /// <summary>Host: next free dynamic id (the counter is never reset, ids stay unique across scenes).</summary>
    internal static uint NextDynamicId()
    {
        for (int guard = 0; guard < 1024; guard++)
        {
            uint id = EnemyNetIds.DynamicNetId(++_dynamicCounter);
            if (!ById.ContainsKey(id)) return id;
        }
        return 0;
    }

    /// <summary>Registers a runtime enemy under netId (host-assigned). Returns false if netId is held by another enemy.</summary>
    internal static bool RegisterDynamic(Enemy enemy, uint netId, string prefabKey, uint ownerNetId)
    {
        if (enemy == null || netId == 0) return false;
        string scene = GetCurrentSceneName();
        if (_sceneName != scene) ResetForScene(scene);
        if (ById.TryGetValue(netId, out Entry existing) && existing.Enemy != null && existing.Enemy != enemy) return false;
        ById[netId] = new Entry
        {
            NetId = netId, Enemy = enemy, IsDynamic = true, PrefabKey = prefabKey, OwnerNetId = ownerNetId, IsBoss = SafeIsBoss(enemy)
        };
        return true;
    }

    internal static void Remove(uint netId) { ById.Remove(netId); }

    /// <summary>
    /// Registers an enemy-scaling clone of the registered enemy origNetId under a deterministic id.
    /// Returns 0 if the original is not registered or the id is held by another live enemy.
    /// </summary>
    internal static uint RegisterClone(Enemy clone, uint origNetId, int cloneIndex)
    {
        if (clone == null || !ById.ContainsKey(origNetId)) return 0;
        uint netId = EnemyNetIds.CloneNetId(origNetId, cloneIndex);
        if (ById.TryGetValue(netId, out Entry existing) && existing.Enemy != null && existing.Enemy != clone) return 0;
        ById[netId] = new Entry { NetId = netId, Enemy = clone, SpawnPoint = null, IsClone = true, OrigNetId = origNetId, CloneIndex = cloneIndex, IsBoss = SafeIsBoss(clone) };
        return netId;
    }

    internal static int CloneCount
    {
        get
        {
            int n = 0;
            foreach (var e in ById.Values) if (e.IsClone) n++;
            return n;
        }
    }

    internal static void OnLevelLoadedLog()
    {
        if (_loggedThisScene || !CoopNetworkManager.IsOnlineHost) return;
        _loggedThisScene = true;
        if (Main.CoopLocal != null)
            Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] registered {ById.Count} enemies in {_sceneName}", Main.CoopLocal);
    }

    // ---- client neutralization ----

    private static void TryDisable(Behaviour b)
    {
        try { if (b != null) b.enabled = false; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:154"); }
    }

    private static bool TypeNameInChain(Type t, string name)
    {
        for (; t != null; t = t.BaseType)
            if (t.Name == name) return true;
        return false;
    }

    internal static void NeutralizeAsPuppet(Enemy enemy, EnemySpawnPoint spawn, uint netId)
    {
        GameObject root = enemy.gameObject;

        try
        {
            Behaviour[] behaviours = root.GetComponentsInChildren<Behaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                Behaviour b = behaviours[i];
                if (b == null) continue;
                try
                {
                    if (b is Enemy || b is EnemyBehaviour || b is NPCInputs || b is EnemyAttack
                        || b is ContactDamage || b is VisionCone
                        || TypeNameInChain(b.GetType(), "BehaviourTreeOwner")
                        || TypeNameInChain(b.GetType(), "PlatformCharacterController"))
                    {
                        b.enabled = false;
                    }
                }
                catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:185"); }
            }
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:188"); }

        try
        {
            foreach (var aa in root.GetComponentsInChildren<AttackArea>(true))
            {
                try { var c = aa.GetComponent<Collider2D>(); if (c != null) c.enabled = false; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:194"); }
            }
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:197"); }

        try
        {
            foreach (var cd in root.GetComponentsInChildren<ContactDamage>(true))
            {
                try { var c = cd.GetComponent<Collider2D>(); if (c != null) c.enabled = false; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:203"); }
            }
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:206"); }

        try
        {
            foreach (var rb in root.GetComponentsInChildren<Rigidbody2D>(true))
            {
                // Stay simulated: a non-simulated body drops its colliders from the physics world, so the local
                // sword's AttackArea (Collider2D.OverlapCollider) never sees the puppet. Kinematic + zero velocity /
                // gravity means nothing pushes it: CoopEnemyPuppet sets the transform every frame.
                try
                {
                    if (rb == null) continue;
                    rb.isKinematic = true;
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    rb.gravityScale = 0f;
                }
                catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:212"); }
            }
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:215"); }

        bool isBoss = false;
        try { isBoss = BossTargetController.IsBoss(enemy); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:218"); }

        if (isBoss)
        {
            // Boss scripting (PlayMaker FSMs under the boss root) would drive phases / attacks locally and diverge.
            try
            {
                foreach (PlayMakerFSM fsm in root.GetComponentsInChildren<PlayMakerFSM>(true))
                    TryDisable(fsm);
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncRegistry.cs:bossFsm"); }
        }

        try
        {
            var puppet = root.GetComponent<CoopEnemyPuppet>();
            if (puppet == null) puppet = root.AddComponent<CoopEnemyPuppet>();
            puppet.NetId = netId;
            puppet.Enemy = enemy;
            puppet.SpawnPoint = spawn;
            puppet.IsBoss = isBoss;
            puppet.TargetPos = root.transform.position;
        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null)
                Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] puppet attach failed for {root.name}: {ex.Message}", Main.CoopLocal);
        }

        if (isBoss && Main.CoopLocal != null)
            Blasphemous.ModdingAPI.ModLog.Info($"[EnemySync] neutralized boss {root.name}", Main.CoopLocal);
    }
}

/// <summary>
/// Registers every enemy created by EnemySpawnPoint.CreateEnemy (host and client) and, on the online client,
/// neutralizes it and attaches CoopEnemyPuppet.
/// </summary>
[HarmonyPatch(typeof(EnemySpawnPoint), nameof(EnemySpawnPoint.CreateEnemy))]
internal static class EnemySpawnPoint_CreateEnemy_EnemySync_Patch
{
    private static void Postfix(EnemySpawnPoint __instance)
    {
        try
        {
            Enemy enemy = __instance.SpawnedEnemy;
            if (enemy == null) return;

            bool already = EnemySyncRegistry.TryGetNetId(__instance, out uint prevId);
            bool replaced = false;
            if (already && EnemySyncRegistry.TryGet(prevId, out EnemySyncRegistry.Entry old) && old.Enemy != enemy)
            {
                // Respawn: same spawn point, new Enemy instance.
                EnemySyncRegistry.ReplaceEnemy(prevId, enemy);
                replaced = true;
            }
            uint netId = EnemySyncRegistry.Register(__instance, enemy);
            if (already && !replaced) return;

            if (CoopNetworkManager.IsOnlineClient)
                EnemySyncRegistry.NeutralizeAsPuppet(enemy, __instance, netId);

        }
        catch (Exception ex)
        {
            if (Main.CoopLocal != null)
                Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync] CreateEnemy postfix failed: {ex}", Main.CoopLocal);
        }
    }
}

/// <summary>Online client never takes damage locally; its HP is mirrored from the host.</summary>
[HarmonyPatch(typeof(PenitentDamageArea), nameof(PenitentDamageArea.TakeDamage))]
internal static class PenitentDamageArea_TakeDamage_OnlineClientGuard_Patch
{
    private static bool Prefix(Hit hit, bool force)
    {
        return !CoopNetworkManager.IsOnlineClient;
    }
}

[HarmonyPatch(typeof(Penitent), nameof(Penitent.Damage), new[] { typeof(Hit) })]
internal static class Penitent_Damage_OnlineClientGuard_Patch
{
    private static bool Prefix(Hit hit)
    {
        return !CoopNetworkManager.IsOnlineClient;
    }
}
