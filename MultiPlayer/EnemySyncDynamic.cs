using System;
using System.Collections.Generic;
using Framework.FrameworkCore;
using Gameplay.GameControllers.Entities;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Runtime enemies (boss minions / summons / scripted spawns) that are neither spawn-point nor scene-placed.
/// Host: 0.5 s scan for unregistered live enemies -> dynamic id + reliable EnemySpawnDynamic.
/// Client: mirrors each one (adopting a matching local instance or instantiating a source with the same prefab key),
/// and hides local-only runtime enemies the host never announced so they cannot diverge.
/// </summary>
internal static class EnemySyncDynamic
{
    private const float ScanInterval = 0.5f;
    /// <summary>Client: a local runtime enemy unknown to the host is hidden after this long.</summary>
    private const float OrphanGrace = 1.5f;
    private const float AdoptRadiusSqr = 8f * 8f;

    private static float _nextHostScan;
    private static float _nextClientScan;
    private static string _scene = "";

    // host
    private static readonly HashSet<uint> DeadDynamic = new HashSet<uint>();
    private static int _sent;
    // client
    private static readonly Dictionary<Enemy, float> FirstSeen = new Dictionary<Enemy, float>();
    private static readonly List<Enemy> Orphans = new List<Enemy>();
    private static int _received, _created, _adopted, _failed, _orphansHidden;

    internal static string StatsText =>
        $"dynamic sent={_sent} received={_received} created={_created} adopted={_adopted} failed={_failed} orphans-hidden={_orphansHidden}";

    private static void ResetIfSceneChanged()
    {
        string scene = EnemySyncRegistry.GetCurrentSceneName();
        if (scene == _scene) return;
        _scene = scene;
        DeadDynamic.Clear();
        FirstSeen.Clear();
        Orphans.Clear();
        _sent = _received = _created = _adopted = _failed = _orphansHidden = 0;
    }

    private static bool SafeDead(Enemy en)
    {
        try { return en.Status.Dead; }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncDynamic.cs:SafeDead"); return false; }
    }

    private static HashSet<Enemy> RegisteredSet()
    {
        var set = new HashSet<Enemy>();
        foreach (var reg in EnemySyncRegistry.GetAll()) if (reg.Enemy != null) set.Add(reg.Enemy);
        return set;
    }

    // ------------------------------------------------------------------ host

    /// <summary>Nearest registered ancestor enemy, else the boss of the active fight, else 0.</summary>
    private static uint FindOwner(Enemy en)
    {
        for (Transform t = en.transform.parent; t != null; t = t.parent)
        {
            Enemy parent = t.GetComponent<Enemy>();
            if (parent != null && EnemySyncRegistry.TryGetNetId(parent, out uint id)) return id;
        }
        return EnemySyncWorld.HostBossNetId;
    }

    private static EnemySpawnDynamicEntry BuildEntry(EnemySyncRegistry.Entry reg)
    {
        Enemy en = reg.Enemy;
        Vector3 p = en.transform.position;
        bool left = false;
        try { left = en.Status.Orientation == EntityOrientation.Left; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncDynamic.cs:facing"); }
        return new EnemySpawnDynamicEntry
        {
            NetId = reg.NetId,
            PrefabKey = reg.PrefabKey,
            X = p.x,
            Y = p.y,
            FacingLeft = left,
            IsBoss = reg.IsBoss,
            OwnerNetId = reg.OwnerNetId
        };
    }

    private static void SendToAll(List<EnemySpawnDynamicEntry> list)
    {
        if (list.Count == 0) return;
        ushort hash = EnemySyncRegistry.SceneHash16();
        for (int start = 0; start < list.Count; start += EnemyDynamicCodec.MaxSpawnsPerPacket)
        {
            int n = Math.Min(EnemyDynamicCodec.MaxSpawnsPerPacket, list.Count - start);
            byte[] packet = EnemyDynamicCodec.Serialize(new EnemySpawnDynamicData { SceneHash = hash, Spawns = list.GetRange(start, n).ToArray() });
            foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
    }

    private static bool TryRegisterHost(Enemy en, out EnemySpawnDynamicEntry entry)
    {
        entry = default(EnemySpawnDynamicEntry);
        uint id = EnemySyncRegistry.NextDynamicId();
        string key = EnemyNetIds.PrefabKey(en.name);
        uint owner = FindOwner(en);
        if (id == 0 || !EnemySyncRegistry.RegisterDynamic(en, id, key, owner)) return false;
        EnemySyncRegistry.TryGet(id, out EnemySyncRegistry.Entry reg);
        entry = BuildEntry(reg);
        _sent++;
        DashParryDebugLog.LogOnce("EnemySync.dynSent." + _scene + "." + id,
            $"[EnemySync][Dynamic] host registra runtime '{en.name}' key='{key}' id={id} owner={owner} boss={reg.IsBoss} pos=({entry.X:F1},{entry.Y:F1})", true);
        return true;
    }

    /// <summary>Host: register + announce one runtime enemy now (e.g. the boss of a fight that just started). 0 on failure.</summary>
    internal static uint HostRegisterAndAnnounce(Enemy en)
    {
        try
        {
            if (!CoopNetworkManager.IsOnlineHost || !EnemySyncRegistry.IsSyncCandidate(en)) return 0;
            ResetIfSceneChanged();
            if (EnemySyncRegistry.TryGetNetId(en, out uint existing)) return existing;
            if (!TryRegisterHost(en, out EnemySpawnDynamicEntry entry)) return 0;
            SendToAll(new List<EnemySpawnDynamicEntry> { entry });
            return entry.NetId;
        }
        catch (Exception ex)
        {
            Blasphemous.ModdingAPI.ModLog.Error($"[EnemySync][Dynamic] HostRegisterAndAnnounce failed: {ex.Message}", Main.CoopLocal);
            return 0;
        }
    }

    internal static void HostTick()
    {
        if (!CoopNetworkManager.IsOnlineHost || Time.unscaledTime < _nextHostScan) return;
        _nextHostScan = Time.unscaledTime + ScanInterval;
        if (!EnemySyncRegistry.ScenePlacedReady) return;
        ResetIfSceneChanged();
        try
        {
            HashSet<Enemy> registered = RegisteredSet();
            var announce = new List<EnemySpawnDynamicEntry>();

            foreach (Enemy en in UnityEngine.Object.FindObjectsOfType<Enemy>())
            {
                if (en == null || registered.Contains(en) || !EnemySyncRegistry.IsSyncCandidate(en)) continue;
                if (SafeDead(en)) continue;
                if (TryRegisterHost(en, out EnemySpawnDynamicEntry entry)) announce.Add(entry);
            }

            // Pooled reuse (dead -> alive again) is re-announced; destroyed ones are reported dead and dropped.
            var removed = new List<uint>();
            foreach (var reg in EnemySyncRegistry.GetAll())
            {
                if (!reg.IsDynamic) continue;
                if (reg.Enemy == null) { removed.Add(reg.NetId); continue; }
                if (SafeDead(reg.Enemy)) { DeadDynamic.Add(reg.NetId); continue; }
                if (!reg.Enemy.gameObject.activeInHierarchy) continue;
                if (DeadDynamic.Remove(reg.NetId)) announce.Add(BuildEntry(reg));
            }
            foreach (uint id in removed)
            {
                EnemySyncRegistry.Remove(id);
                DeadDynamic.Remove(id);
                byte[] packet = CoopNetworkProtocol.SerializeEnemyEvent(new EnemyEventData
                {
                    Kind = EnemyEventData.KIND_DEATH,
                    NetId = id,
                    SceneHash = EnemySyncRegistry.SceneHash16(),
                    KillerSlot = -1
                });
                foreach (CSteamID cid in CoopNetworkManager.ConnectedClientIds())
                    CoopNetworkManager.SendPacket(cid, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            }

            SendToAll(announce);
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("EnemySync.dynHostTickFail." + _scene, $"[EnemySync][Dynamic] host scan failed: {ex}", true);
        }
    }

    /// <summary>Late joiner / SceneReady: every live dynamic enemy, sent before the FullSync on the same reliable channel.</summary>
    internal static int SendLiveTo(CSteamID target, ushort sceneHash)
    {
        var list = new List<EnemySpawnDynamicEntry>();
        foreach (var reg in EnemySyncRegistry.GetAll())
        {
            if (!reg.IsDynamic || reg.Enemy == null || SafeDead(reg.Enemy) || !reg.Enemy.gameObject.activeInHierarchy) continue;
            list.Add(BuildEntry(reg));
        }
        for (int start = 0; start < list.Count; start += EnemyDynamicCodec.MaxSpawnsPerPacket)
        {
            int n = Math.Min(EnemyDynamicCodec.MaxSpawnsPerPacket, list.Count - start);
            byte[] packet = EnemyDynamicCodec.Serialize(new EnemySpawnDynamicData { SceneHash = sceneHash, Spawns = list.GetRange(start, n).ToArray() });
            CoopNetworkManager.SendPacket(target, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
        return list.Count;
    }

    // ------------------------------------------------------------------ client

    internal static void ClientTick()
    {
        if (!CoopNetworkManager.IsOnlineClient || Time.unscaledTime < _nextClientScan) return;
        _nextClientScan = Time.unscaledTime + ScanInterval;
        if (!EnemySyncRegistry.ScenePlacedReady) return;
        ResetIfSceneChanged();
        try
        {
            HashSet<Enemy> registered = RegisteredSet();
            float now = Time.unscaledTime;
            var seen = new HashSet<Enemy>();
            foreach (Enemy en in UnityEngine.Object.FindObjectsOfType<Enemy>())
            {
                if (en == null || registered.Contains(en) || !EnemySyncRegistry.IsSyncCandidate(en)) continue;
                if (en.GetComponent<CoopEnemyPuppet>() != null) continue;
                seen.Add(en);
                if (!FirstSeen.TryGetValue(en, out float t)) { FirstSeen[en] = now; continue; }
                if (now - t < OrphanGrace) continue;

                // Local-only runtime enemy (its AI / scripting would diverge from the host): neutralize and hide.
                EnemySyncRegistry.NeutralizeAsPuppet(en, null, 0);
                CoopEnemyPuppet p = en.GetComponent<CoopEnemyPuppet>();
                if (p != null) p.Alive = false;
                try { en.gameObject.SetActive(false); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncDynamic.cs:hideOrphan"); }
                Orphans.Add(en);
                _orphansHidden++;
                DashParryDebugLog.LogOnce("EnemySync.dynOrphan." + _scene + "." + en.GetInstanceID(),
                    $"[EnemySync][Dynamic] cliente oculta enemigo runtime local no anunciado por el host: '{en.name}' key='{EnemyNetIds.PrefabKey(en.name)}'", true);
            }
            // Forget destroyed / adopted / no longer active entries.
            var stale = new List<Enemy>();
            foreach (var kv in FirstSeen) if (kv.Key == null || !seen.Contains(kv.Key)) stale.Add(kv.Key);
            foreach (Enemy e in stale) FirstSeen.Remove(e);
            Orphans.RemoveAll(o => o == null);
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("EnemySync.dynClientTickFail." + _scene, $"[EnemySync][Dynamic] client scan failed: {ex}", true);
        }
    }

    internal static void ApplySpawn(EnemySpawnDynamicData d)
    {
        if (d.SceneHash != EnemySyncRegistry.SceneHash16())
        {
            DashParryDebugLog.LogOnce("EnemySync.dynSceneMismatch." + d.SceneHash,
                $"[EnemySync][Dynamic] EnemySpawnDynamic descartado (hash {d.SceneHash} != {EnemySyncRegistry.SceneHash16()})");
            return;
        }
        ResetIfSceneChanged();
        for (int i = 0; i < d.Spawns.Length; i++)
        {
            try { ApplyOne(d.Spawns[i]); }
            catch (Exception ex)
            {
                _failed++;
                DashParryDebugLog.LogOnce("EnemySync.dynFail." + _scene + "." + d.Spawns[i].NetId,
                    $"[EnemySync][Dynamic] spawn {d.Spawns[i].NetId} key='{d.Spawns[i].PrefabKey}' fallo: {ex.Message}", true);
            }
        }
        EnemySyncWorld.TryBindPendingBossBar();
    }

    private static void ApplyOne(EnemySpawnDynamicEntry e)
    {
        _received++;
        var pos = new Vector2(e.X, e.Y);

        if (EnemySyncRegistry.TryGet(e.NetId, out EnemySyncRegistry.Entry existing) && existing.Enemy != null)
        {
            // Re-announce (pooled reuse on the host / late-join resend): revive the mirror.
            CoopEnemyPuppet p = existing.Enemy.GetComponent<CoopEnemyPuppet>();
            if (p != null && (!p.Alive || !p.gameObject.activeInHierarchy))
            {
                p.Alive = true;
                p.Show(pos);
                SetFacing(p.Enemy, e.FacingLeft);
            }
            return;
        }

        Enemy local = FindAdoptable(e);
        if (local != null)
        {
            if (Puppetize(local, e, pos))
            {
                _adopted++;
                DashParryDebugLog.LogOnce("EnemySync.dynAdopted." + _scene + "." + e.NetId,
                    $"[EnemySync][Dynamic] spawn {e.NetId} key='{e.PrefabKey}' adoptado de instancia local '{local.name}'", true);
                return;
            }
        }

        Enemy src = FindSource(e.PrefabKey, out bool isAsset);
        if (src == null)
        {
            _failed++;
            DashParryDebugLog.LogOnce("EnemySync.dynNoSource." + e.PrefabKey,
                $"[EnemySync][Dynamic] spawn {e.NetId}: sin fuente para key='{e.PrefabKey}' (ni prefab cargado ni instancia en escena)", true);
            return;
        }

        GameObject holder = null;
        GameObject obj = null;
        try
        {
            // Instantiate under an inactive holder so nothing runs before the copy is neutralized.
            holder = new GameObject("CoopDynamicSpawnHolder");
            holder.SetActive(false);
            obj = UnityEngine.Object.Instantiate(src.gameObject, holder.transform);
            obj.name = e.PrefabKey + "(Clone)";
            Combat.CoopEnemyScaling.StripPersistence(obj);
            obj.transform.position = new Vector3(e.X, e.Y, src.transform.position.z);
            Enemy en = obj.GetComponent<Enemy>();
            if (en == null) throw new InvalidOperationException("instance has no Enemy component");
            try { en.Status.Dead = false; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncDynamic.cs:dead"); }
            if (!Puppetize(en, e, pos, beforeActivate: () => obj.transform.SetParent(null, true)))
                throw new InvalidOperationException("id registration failed");
            _created++;
            DashParryDebugLog.LogOnce("EnemySync.dynCreated." + _scene + "." + e.NetId,
                $"[EnemySync][Dynamic] spawn {e.NetId} key='{e.PrefabKey}' creado desde {(isAsset ? "prefab" : "instancia de escena")} '{src.name}' owner={e.OwnerNetId} boss={e.IsBoss}", true);
        }
        catch (Exception ex)
        {
            if (obj != null) UnityEngine.Object.Destroy(obj);
            EnemySyncRegistry.Remove(e.NetId);
            _failed++;
            DashParryDebugLog.LogOnce("EnemySync.dynFail." + _scene + "." + e.NetId,
                $"[EnemySync][Dynamic] spawn {e.NetId} key='{e.PrefabKey}' fallo al instanciar: {ex.Message}", true);
        }
        finally
        {
            if (holder != null) UnityEngine.Object.Destroy(holder);
        }
    }

    private static bool Puppetize(Enemy en, EnemySpawnDynamicEntry e, Vector2 pos, Action beforeActivate = null)
    {
        if (!EnemySyncRegistry.RegisterDynamic(en, e.NetId, e.PrefabKey, e.OwnerNetId)) return false;
        Orphans.Remove(en);
        FirstSeen.Remove(en);
        EnemySyncRegistry.NeutralizeAsPuppet(en, null, e.NetId);
        CoopEnemyPuppet puppet = en.GetComponent<CoopEnemyPuppet>();
        if (puppet == null) { EnemySyncRegistry.Remove(e.NetId); return false; }
        puppet.IsDynamic = true;
        puppet.IsClone = false;
        if (e.IsBoss) puppet.IsBoss = true;
        puppet.Alive = true;
        beforeActivate?.Invoke();
        puppet.Show(pos);
        SetFacing(en, e.FacingLeft);
        return true;
    }

    private static void SetFacing(Enemy en, bool left)
    {
        try { if (en != null) en.SetOrientation(left ? EntityOrientation.Left : EntityOrientation.Right); }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncDynamic.cs:SetFacing"); }
    }

    /// <summary>Unregistered local instance with the same prefab key near the spawn (live or hidden orphan).</summary>
    private static Enemy FindAdoptable(EnemySpawnDynamicEntry e)
    {
        Enemy best = null;
        float bestSqr = AdoptRadiusSqr;
        var candidates = new List<Enemy>(Orphans);
        candidates.AddRange(UnityEngine.Object.FindObjectsOfType<Enemy>());
        HashSet<Enemy> registered = RegisteredSet();
        foreach (Enemy c in candidates)
        {
            if (c == null || registered.Contains(c) || !EnemySyncRegistry.IsSyncCandidate(c)) continue;
            CoopEnemyPuppet p = c.GetComponent<CoopEnemyPuppet>();
            if (p != null && !Orphans.Contains(c)) continue; // a puppet of something else
            if (EnemyNetIds.PrefabKey(c.name) != e.PrefabKey) continue;
            Vector3 cp = c.transform.position;
            float dx = cp.x - e.X, dy = cp.y - e.Y;
            float sqr = dx * dx + dy * dy;
            if (sqr <= bestSqr) { bestSqr = sqr; best = c; }
        }
        return best;
    }

    /// <summary>Loaded prefab asset with that name (preferred), else any scene instance with the same prefab key.</summary>
    private static Enemy FindSource(string key, out bool isAsset)
    {
        isAsset = false;
        if (string.IsNullOrEmpty(key)) return null;
        Enemy asset = null, assetChild = null, sceneInst = null;
        foreach (Enemy c in Resources.FindObjectsOfTypeAll<Enemy>())
        {
            if (c == null) continue;
            if (EnemyNetIds.PrefabKey(c.name) != key) continue;
            if (!c.gameObject.scene.IsValid())
            {
                if (c.transform.parent == null) { if (asset == null) asset = c; }
                else if (assetChild == null) assetChild = c;
            }
            else if (sceneInst == null && c.hideFlags == HideFlags.None)
            {
                sceneInst = c;
            }
        }
        if (asset != null || assetChild != null) { isAsset = true; return asset ?? assetChild; }
        return sceneInst;
    }
}
