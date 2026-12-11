using System;
using System.Collections.Generic;
using System.Reflection;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.Projectiles;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Entities.Weapon;
using Gameplay.GameControllers.Penitent;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>Marker on client-side visual-only attack mirrors (never a gameplay object).</summary>
internal sealed class CoopAttackMirror : MonoBehaviour
{
}

/// <summary>
/// Enemy / boss projectiles and attack objects (thrown projectiles, area strikes, lightning, waves, falling objects).
/// Host: every PoolManager.ReuseObject call whose call stack is enemy/boss code (no player or mod code) is an
/// activation edge -> transient id + reliable AttackSpawn; moving / animating ones stream AttackUpdate at 20 Hz;
/// deactivation / destruction -> reliable AttackDespawn. Non-pooled enemy-owned Projectiles are found by a scan.
/// Client: visual-only copies (game scripts destroyed, colliders / physics / animation events off) from a per-key
/// cache, interpolated; local enemy-originated pooled spawns and enemy-owned Projectiles are hidden so only the
/// host's attacks are shown. Damage stays host-authoritative (the client never applies damage to players locally).
/// </summary>
internal static class EnemySyncAttacks
{
    private const float UpdateInterval = 0.05f;
    private const float FullInterval = 1f;
    private const float ScanInterval = 0.25f;
    private const float RangeSqr = 40f * 40f;
    private const int MaxTracked = 128;
    private const int MaxPending = 256;
    private const int MaxSpawnsPerTick = 24;
    private const int MaxUpdatesPerTick = AttackMirrorCodec.MaxUpdatesPerPacket * 2;
    private const float PosEpsilon = 0.01f;
    private const float MirrorTimeout = 8f;
    private const float MissingSourceRetry = 20f;
    private const int MaxStackFrames = 48;

    // ------------------------------------------------------------------ shared

    private struct Pending
    {
        public GameObject Go;
        public string Key;
        public int Frame;
    }

    private static readonly List<string> FrameScratch = new List<string>(MaxStackFrames);

    private static int ClassifyCaller()
    {
        FrameScratch.Clear();
        var st = new System.Diagnostics.StackTrace(1, false);
        int n = Math.Min(st.FrameCount, MaxStackFrames);
        for (int i = 0; i < n; i++)
        {
            MethodBase m = st.GetFrame(i)?.GetMethod();
            if (m == null) continue;
            Type t = m.DeclaringType;
            FrameScratch.Add((t != null ? t.FullName : "") + "::" + m.Name);
        }
        return AttackSpawnOrigin.Classify(FrameScratch);
    }

    /// <summary>Called from the PoolManager.ReuseObject postfix (host and client).</summary>
    internal static void OnPoolReuse(GameObject prefab, GameObject instance)
    {
        if (instance == null) return;
        bool host = CoopNetworkManager.IsOnlineHost;
        bool client = !host && CoopNetworkManager.IsOnlineClient;
        if (!host && !client) return;
        if (ClassifyCaller() != AttackSpawnOrigin.Enemy) return;
        string key = EnemyNetIds.PrefabKey(prefab != null ? prefab.name : instance.name);
        if (key.Length > AttackMirrorCodec.MaxKeyLength) key = key.Substring(0, AttackMirrorCodec.MaxKeyLength);
        var p = new Pending { Go = instance, Key = key, Frame = Time.frameCount };
        if (host)
        {
            // Pooled reuse of an object still tracked: its previous life ends here, a new id follows.
            if (TrackedByGo.TryGetValue(instance, out Tracked old)) EndTracked(old);
            if (HostPending.Count >= MaxPending) HostPending.RemoveAt(0);
            HostPending.Add(p);
        }
        else
        {
            if (ClientSuppress.Count >= MaxPending) ClientSuppress.RemoveAt(0);
            ClientSuppress.Add(p);
        }
    }

    private static Entity OwnerOf(GameObject go)
    {
        try
        {
            Projectile proj = go.GetComponent<Projectile>();
            if (proj != null && proj.owner != null) return proj.owner;
            Weapon w = go.GetComponent<Weapon>();
            if (w != null && w.WeaponOwner != null) return w.WeaponOwner;
            AttackArea area = go.GetComponentInChildren<AttackArea>(true);
            if (area != null && area.Entity != null) return area.Entity;
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacks.cs:OwnerOf"); }
        return null;
    }

    /// <summary>True if the object is a part of an enemy hierarchy (synced by the enemy / boss-part streams instead).</summary>
    private static bool IsEnemyPart(GameObject go)
    {
        Transform parent = go.transform.parent;
        return parent != null && parent.GetComponentInParent<Enemy>() != null;
    }

    private static Animator RootAnimator(GameObject go) => go.GetComponentInChildren<Animator>(true);
    private static SpriteRenderer RootRenderer(GameObject go) => go.GetComponentInChildren<SpriteRenderer>(true);

    // ------------------------------------------------------------------ host

    private sealed class Tracked
    {
        public GameObject Go;
        public ushort Id;
        public string Key;
        public uint Owner;
        public Animator Anim;
        public SpriteRenderer Sr;
        public AttackUpdateEntry Last;
    }

    private static readonly List<Pending> HostPending = new List<Pending>();
    private static readonly Dictionary<GameObject, Tracked> TrackedByGo = new Dictionary<GameObject, Tracked>();
    private static readonly List<Tracked> TrackedList = new List<Tracked>();
    private static readonly List<ushort> HostDespawns = new List<ushort>();
    private static readonly List<Vector2> PlayerPositions = new List<Vector2>();
    private static readonly Dictionary<string, int> SentPerKey = new Dictionary<string, int>();
    private static string _hostScene = "";
    private static ushort _lastId;
    private static ushort _sequence;
    private static float _nextUpdate;
    private static float _nextFull;
    private static float _nextHostScan;
    private static int _updateCursor;

    internal static string HostStatsText
    {
        get
        {
            var parts = new List<string>();
            foreach (var kv in SentPerKey) parts.Add(kv.Key + "=" + kv.Value);
            return $"attacks tracked={TrackedList.Count} pending={HostPending.Count} sent[{string.Join(", ", parts.ToArray())}]";
        }
    }

    private static void HostResetIfSceneChanged()
    {
        string scene = EnemySyncRegistry.GetCurrentSceneName();
        if (scene == _hostScene) return;
        if (SentPerKey.Count > 0)
            DashParryDebugLog.LogOnce("EnemySync.attackStats." + _hostScene, "[EnemySync][Attacks] " + HostStatsText);
        _hostScene = scene;
        HostPending.Clear();
        TrackedByGo.Clear();
        TrackedList.Clear();
        HostDespawns.Clear();
        SentPerKey.Clear();
        _updateCursor = 0;
    }

    private static void EndTracked(Tracked t)
    {
        TrackedByGo.Remove(t.Go);
        TrackedList.Remove(t);
        HostDespawns.Add(t.Id);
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

    private static AttackUpdateEntry Snapshot(Tracked t)
    {
        Transform tr = t.Go.transform;
        Vector3 p = tr.position;
        var e = new AttackUpdateEntry
        {
            Id = t.Id,
            X = p.x,
            Y = p.y,
            RotCenti = AttackMirrorCodec.RotToCenti(tr.eulerAngles.z)
        };
        if (tr.localScale.x < 0f) e.Flags |= AttackMirrorFlags.ScaleXNegative;
        if (t.Sr != null && t.Sr.flipX) e.Flags |= AttackMirrorFlags.FlipX;
        try
        {
            if (t.Anim != null && t.Anim.isActiveAndEnabled && t.Anim.runtimeAnimatorController != null)
            {
                AnimatorStateInfo info = t.Anim.GetCurrentAnimatorStateInfo(0);
                e.StateHash = info.shortNameHash;
                float nt = info.normalizedTime;
                nt -= Mathf.Floor(nt);
                e.NormTime = (byte)Mathf.Clamp(Mathf.RoundToInt(nt * 255f), 0, 255);
            }
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacks.cs:animState"); }
        return e;
    }

    private static bool Changed(AttackUpdateEntry a, AttackUpdateEntry b)
    {
        return Mathf.Abs(a.X - b.X) > PosEpsilon || Mathf.Abs(a.Y - b.Y) > PosEpsilon || a.RotCenti != b.RotCenti
            || a.Flags != b.Flags || a.StateHash != b.StateHash;
    }

    /// <summary>Evaluate one candidate (owner fields are assigned by now) and start tracking it. False to skip.</summary>
    private static bool TryTrack(GameObject go, string key, string source, List<AttackSpawnEntry> spawns)
    {
        if (go == null || !go.activeInHierarchy || TrackedByGo.ContainsKey(go)) return false;
        if (go.GetComponent<CoopAttackMirror>() != null) return false;
        Entity owner = OwnerOf(go);
        if (owner is Penitent)
        {
            DashParryDebugLog.LogOnce("EnemySync.attackSkipPlayer." + _hostScene + "." + key, $"[EnemySync][Attacks] host ignora '{key}': dueño es un jugador");
            return false;
        }
        bool boss = EnemySyncWorld.BossActive;
        if (!boss && !InRange(go.transform.position))
        {
            DashParryDebugLog.LogOnce("EnemySync.attackSkipRange." + _hostScene + "." + key, $"[EnemySync][Attacks] host ignora '{key}': fuera de rango de los jugadores");
            return false;
        }
        if (TrackedList.Count >= MaxTracked)
        {
            DashParryDebugLog.LogOnce("EnemySync.attackCap." + _hostScene, $"[EnemySync][Attacks] host: limite de {MaxTracked} ataques activos, '{key}' no se replica", true);
            return false;
        }

        uint ownerId = 0;
        if (owner is Enemy en) EnemySyncRegistry.TryGetNetId(en, out ownerId);
        if (ownerId == 0) ownerId = EnemySyncWorld.HostBossNetId;

        _lastId = AttackMirrorCodec.NextId(_lastId);
        var t = new Tracked { Go = go, Id = _lastId, Key = key, Owner = ownerId, Anim = RootAnimator(go), Sr = RootRenderer(go) };
        t.Last = Snapshot(t);
        TrackedByGo[go] = t;
        TrackedList.Add(t);
        spawns.Add(new AttackSpawnEntry
        {
            Id = t.Id,
            PrefabKey = key,
            X = t.Last.X,
            Y = t.Last.Y,
            RotCenti = t.Last.RotCenti,
            Flags = t.Last.Flags,
            StateHash = t.Last.StateHash,
            NormTime = t.Last.NormTime,
            OwnerNetId = ownerId
        });
        SentPerKey.TryGetValue(key, out int c);
        SentPerKey[key] = c + 1;
        DashParryDebugLog.LogOnce("EnemySync.attackSent." + _hostScene + "." + key,
            $"[EnemySync][Attacks] host replica '{key}' ({source}) id={t.Id} owner={ownerId} pos=({t.Last.X:F1},{t.Last.Y:F1}) boss={boss}");
        return true;
    }

    private static void Broadcast(byte[] packet, bool reliable)
    {
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
        {
            if (reliable) CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
            else CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_STATE, EP2PSend.k_EP2PSendUnreliableNoDelay);
        }
    }

    /// <summary>Host, every frame while clients are connected.</summary>
    internal static void HostTick()
    {
        if (!CoopNetworkManager.IsOnlineHost) return;
        try
        {
            HostResetIfSceneChanged();
            ushort sceneHash = EnemySyncRegistry.SceneHash16();
            CollectPlayerPositions();
            var spawns = new List<AttackSpawnEntry>();

            // 1) ended lives (deactivated / destroyed)
            for (int i = TrackedList.Count - 1; i >= 0; i--)
            {
                Tracked t = TrackedList[i];
                if (t.Go == null || !t.Go.activeInHierarchy) EndTracked(t);
            }

            // 2) new pooled activations from previous frames (bounded per tick)
            int frame = Time.frameCount;
            int taken = 0;
            for (int i = 0; i < HostPending.Count && spawns.Count < MaxSpawnsPerTick; i++)
            {
                if (HostPending[i].Frame >= frame) break;
                TryTrack(HostPending[i].Go, HostPending[i].Key, "pool", spawns);
                taken = i + 1;
            }
            if (taken > 0) HostPending.RemoveRange(0, taken);

            // 3) non-pooled enemy-owned projectiles
            if (Time.unscaledTime >= _nextHostScan)
            {
                _nextHostScan = Time.unscaledTime + ScanInterval;
                foreach (Projectile p in UnityEngine.Object.FindObjectsOfType<Projectile>())
                {
                    if (spawns.Count >= MaxSpawnsPerTick) break;
                    if (p == null || TrackedByGo.ContainsKey(p.gameObject) || !(p.owner is Enemy) || IsEnemyPart(p.gameObject)) continue;
                    TryTrack(p.gameObject, EnemyNetIds.PrefabKey(p.gameObject.name), "scan", spawns);
                }
            }

            // Despawns first: a pooled object reused this frame ends its old id before the new spawn.
            for (int start = 0; start < HostDespawns.Count; start += AttackMirrorCodec.MaxDespawnsPerPacket)
            {
                int n = Math.Min(AttackMirrorCodec.MaxDespawnsPerPacket, HostDespawns.Count - start);
                Broadcast(AttackMirrorCodec.SerializeDespawn(new AttackDespawnData { SceneHash = sceneHash, Ids = HostDespawns.GetRange(start, n).ToArray() }), true);
            }
            HostDespawns.Clear();
            for (int start = 0; start < spawns.Count; start += AttackMirrorCodec.MaxSpawnsPerPacket)
            {
                int n = Math.Min(AttackMirrorCodec.MaxSpawnsPerPacket, spawns.Count - start);
                Broadcast(AttackMirrorCodec.SerializeSpawn(new AttackSpawnData { SceneHash = sceneHash, Spawns = spawns.GetRange(start, n).ToArray() }), true);
            }

            // 4) 20 Hz transform / animator-state stream (changed only; everything once per second as keep-alive)
            if (Time.unscaledTime < _nextUpdate || TrackedList.Count == 0) return;
            _nextUpdate = Time.unscaledTime + UpdateInterval;
            bool full = Time.unscaledTime >= _nextFull;
            if (full) _nextFull = Time.unscaledTime + FullInterval;
            var updates = new List<AttackUpdateEntry>();
            int count = TrackedList.Count;
            if (_updateCursor >= count) _updateCursor = 0;
            for (int k = 0; k < count && updates.Count < MaxUpdatesPerTick; k++)
            {
                Tracked t = TrackedList[(_updateCursor + k) % count];
                AttackUpdateEntry e = Snapshot(t);
                if (!full && !Changed(e, t.Last)) continue;
                t.Last = e;
                updates.Add(e);
            }
            _updateCursor = (_updateCursor + updates.Count) % Math.Max(1, count);
            for (int start = 0; start < updates.Count; start += AttackMirrorCodec.MaxUpdatesPerPacket)
            {
                int n = Math.Min(AttackMirrorCodec.MaxUpdatesPerPacket, updates.Count - start);
                Broadcast(AttackMirrorCodec.SerializeUpdate(new AttackUpdateData { SceneHash = sceneHash, Sequence = ++_sequence, Updates = updates.GetRange(start, n).ToArray() }), false);
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("EnemySync.attackHostFail." + _hostScene, $"[EnemySync][Attacks] host tick failed: {ex}", true);
        }
    }

    // ------------------------------------------------------------------ client

    private sealed class Mirror
    {
        public ushort Id;
        public string Key;
        public GameObject Go;
        public Animator Anim;
        public SpriteRenderer Sr;
        public Vector3 BaseScale;
        public Vector2 Target;
        public Vector2 Velocity;
        public float TargetRot;
        public float LastRecv;
        public int StateHash;
    }

    private sealed class CachedInstance
    {
        public GameObject Go;
        public Vector3 BaseScale;
    }

    private static readonly Dictionary<ushort, Mirror> Active = new Dictionary<ushort, Mirror>();
    private static readonly Dictionary<string, Stack<CachedInstance>> Cache = new Dictionary<string, Stack<CachedInstance>>();
    private static readonly Dictionary<string, GameObject> Sources = new Dictionary<string, GameObject>();
    private static readonly Dictionary<string, float> MissingUntil = new Dictionary<string, float>();
    private static readonly Dictionary<string, int> CreatedPerKey = new Dictionary<string, int>();
    private static readonly List<Pending> ClientSuppress = new List<Pending>();
    private static readonly SequenceFilter UpdateSequence = new SequenceFilter();
    private static GameObject _root;
    private static GameObject _holder;
    private static string _clientScene = "";
    private static float _nextClientScan;
    private static int _received, _created, _reused, _failed, _timedOut, _suppressed;

    internal static string ClientStatsText =>
        $"attacks active={Active.Count} received={_received} created={_created} reused={_reused} failed={_failed} timeouts={_timedOut} suppressed={_suppressed} cachedKeys={Cache.Count}";

    private static void ClientResetIfSceneChanged()
    {
        string scene = EnemySyncRegistry.GetCurrentSceneName();
        if (scene == _clientScene && _root != null) return;
        if (_received > 0)
            DashParryDebugLog.LogOnce("EnemySync.attackClientStats." + _clientScene, "[EnemySync][Attacks] " + ClientStatsText);
        _clientScene = scene;
        foreach (Mirror m in Active.Values) if (m.Go != null) UnityEngine.Object.Destroy(m.Go);
        Active.Clear();
        if (_root != null) UnityEngine.Object.Destroy(_root);
        if (_holder != null) UnityEngine.Object.Destroy(_holder);
        Cache.Clear();
        Sources.Clear();
        MissingUntil.Clear();
        CreatedPerKey.Clear();
        ClientSuppress.Clear();
        UpdateSequence.Reset();
        _received = _created = _reused = _failed = _timedOut = _suppressed = 0;
        // Scene objects (not DontDestroyOnLoad): destroyed with the scene together with every cached mirror.
        _root = new GameObject("CoopAttackMirrors");
        _holder = new GameObject("CoopAttackMirrorCache");
        _holder.SetActive(false);
    }

    private static bool SceneMatches(ushort sceneHash)
    {
        if (sceneHash != EnemySyncRegistry.SceneHash16()) return false;
        ClientResetIfSceneChanged();
        return true;
    }

    /// <summary>Loaded prefab asset with that name (preferred), else a scene instance (e.g. a local pool copy).</summary>
    private static GameObject FindSource(string key)
    {
        if (Sources.TryGetValue(key, out GameObject cached) && cached != null) return cached;
        if (MissingUntil.TryGetValue(key, out float until) && Time.unscaledTime < until) return null;
        GameObject asset = null, sceneInst = null;
        foreach (GameObject g in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (g == null || g.hideFlags != HideFlags.None && g.scene.IsValid()) continue;
            if (EnemyNetIds.PrefabKey(g.name) != key) continue;
            if (!g.scene.IsValid())
            {
                if (g.transform.parent == null) { asset = g; break; }
            }
            else if (sceneInst == null && g.GetComponentInParent<CoopAttackMirror>() == null && g.transform.root != _holder?.transform)
            {
                sceneInst = g;
            }
        }
        GameObject src = asset ?? sceneInst;
        if (src == null)
        {
            MissingUntil[key] = Time.unscaledTime + MissingSourceRetry;
            return null;
        }
        Sources[key] = src;
        DashParryDebugLog.LogOnce("EnemySync.attackSource." + _clientScene + "." + key,
            $"[EnemySync][Attacks] cliente fuente para '{key}': {(asset != null ? "prefab" : "instancia de escena")} '{src.name}'");
        return src;
    }

    /// <summary>Visual-only: game scripts destroyed (never Awake: the copy is created under an inactive holder),
    /// colliders and physics off, animation events off.</summary>
    private static void MakeVisualOnly(GameObject go)
    {
        var scripts = new List<MonoBehaviour>(go.GetComponentsInChildren<MonoBehaviour>(true));
        for (int pass = 0; pass < 4 && scripts.Count > 0; pass++)
        {
            for (int i = scripts.Count - 1; i >= 0; i--)
            {
                MonoBehaviour mb = scripts[i];
                if (mb == null) { scripts.RemoveAt(i); continue; }
                string ns = mb.GetType().Namespace ?? "";
                if (ns.StartsWith("UnityEngine", StringComparison.Ordinal)) { scripts.RemoveAt(i); continue; }
                try { UnityEngine.Object.DestroyImmediate(mb); }
                catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacks.cs:destroyScript"); }
                if (mb == null) scripts.RemoveAt(i);
            }
        }
        foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            if (mb != null) mb.enabled = false; // dependency-pinned leftovers: at least never updated
        foreach (Collider2D c in go.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
        foreach (Collider c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false;
        foreach (Rigidbody2D rb in go.GetComponentsInChildren<Rigidbody2D>(true)) rb.simulated = false;
        foreach (Animator a in go.GetComponentsInChildren<Animator>(true)) a.fireEvents = false;
        foreach (AudioSource s in go.GetComponentsInChildren<AudioSource>(true)) s.enabled = false;
        go.AddComponent<CoopAttackMirror>();
    }

    private static CachedInstance Acquire(string key, out bool reused)
    {
        reused = false;
        if (Cache.TryGetValue(key, out Stack<CachedInstance> stack))
        {
            while (stack.Count > 0)
            {
                CachedInstance c = stack.Pop();
                if (c.Go != null) { reused = true; return c; }
            }
        }
        GameObject src = FindSource(key);
        if (src == null) return null;
        GameObject go = UnityEngine.Object.Instantiate(src, _holder.transform);
        go.name = key + "(CoopMirror)";
        go.SetActive(true); // still inactive in hierarchy under the holder
        MakeVisualOnly(go);
        CreatedPerKey.TryGetValue(key, out int n);
        CreatedPerKey[key] = n + 1;
        return new CachedInstance { Go = go, BaseScale = src.transform.localScale };
    }

    private static void Release(Mirror m)
    {
        if (m.Go == null) return;
        if (_holder == null) { UnityEngine.Object.Destroy(m.Go); return; }
        m.Go.transform.SetParent(_holder.transform, false);
        if (!Cache.TryGetValue(m.Key, out Stack<CachedInstance> stack)) Cache[m.Key] = stack = new Stack<CachedInstance>();
        stack.Push(new CachedInstance { Go = m.Go, BaseScale = m.BaseScale });
    }

    private static void ApplyLook(Mirror m, byte flags, short rotCenti)
    {
        Transform tr = m.Go.transform;
        Vector3 s = m.BaseScale;
        float sx = Mathf.Abs(s.x) * ((flags & AttackMirrorFlags.ScaleXNegative) != 0 ? -1f : 1f);
        if (tr.localScale.x != sx) tr.localScale = new Vector3(sx, s.y, s.z);
        if (m.Sr != null) m.Sr.flipX = (flags & AttackMirrorFlags.FlipX) != 0;
        m.TargetRot = AttackMirrorCodec.CentiToRot(rotCenti);
    }

    private static void ApplyState(Mirror m, int stateHash, byte normTime)
    {
        if (stateHash == 0 || stateHash == m.StateHash || m.Anim == null) return;
        try
        {
            if (!m.Anim.isActiveAndEnabled || m.Anim.runtimeAnimatorController == null || !m.Anim.HasState(0, stateHash)) return;
            m.Anim.Play(stateHash, 0, normTime / 255f);
            m.StateHash = stateHash;
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacks.cs:ApplyState"); }
    }

    private static void Despawn(ushort id)
    {
        if (!Active.TryGetValue(id, out Mirror m)) return;
        Active.Remove(id);
        Release(m);
    }

    internal static void ApplySpawn(AttackSpawnData d)
    {
        if (!CoopNetworkManager.IsOnlineClient || !SceneMatches(d.SceneHash)) return;
        for (int i = 0; i < d.Spawns.Length; i++)
        {
            AttackSpawnEntry e = d.Spawns[i];
            _received++;
            try
            {
                Despawn(e.Id); // id wrap-around / duplicate
                CachedInstance inst = Acquire(e.PrefabKey, out bool reused);
                if (inst == null)
                {
                    _failed++;
                    DashParryDebugLog.LogOnce("EnemySync.attackNoSource." + _clientScene + "." + e.PrefabKey,
                        $"[EnemySync][Attacks] cliente sin fuente para '{e.PrefabKey}' (ni prefab cargado ni instancia en escena)", true);
                    continue;
                }
                if (reused) _reused++; else _created++;
                GameObject go = inst.Go;
                var m = new Mirror
                {
                    Id = e.Id,
                    Key = e.PrefabKey,
                    Go = go,
                    Anim = RootAnimator(go),
                    Sr = RootRenderer(go),
                    BaseScale = inst.BaseScale,
                    Target = new Vector2(e.X, e.Y),
                    LastRecv = Time.unscaledTime
                };
                Transform tr = go.transform;
                tr.position = new Vector3(e.X, e.Y, tr.position.z);
                ApplyLook(m, e.Flags, e.RotCenti);
                tr.rotation = Quaternion.Euler(0f, 0f, m.TargetRot);
                // Becoming active in the hierarchy resets the animators and plays-on-awake particle systems.
                tr.SetParent(_root.transform, true);
                foreach (ParticleSystem ps in go.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (!ps.main.playOnAwake) continue;
                    ps.Clear(false);
                    ps.Play(false);
                }
                foreach (TrailRenderer trail in go.GetComponentsInChildren<TrailRenderer>(true)) trail.Clear();
                ApplyState(m, e.StateHash, e.NormTime);
                Active[e.Id] = m;
                Cache.TryGetValue(e.PrefabKey, out Stack<CachedInstance> stack);
                CreatedPerKey.TryGetValue(e.PrefabKey, out int created);
                DashParryDebugLog.LogOnce("EnemySync.attackMirror." + _clientScene + "." + e.PrefabKey,
                    $"[EnemySync][Attacks] cliente replica '{e.PrefabKey}' id={e.Id} owner={e.OwnerNetId} pos=({e.X:F1},{e.Y:F1}) instancias={created} en cache={(stack != null ? stack.Count : 0)} activos={Active.Count}");
            }
            catch (Exception ex)
            {
                _failed++;
                DashParryDebugLog.LogOnce("EnemySync.attackSpawnFail." + _clientScene + "." + e.PrefabKey,
                    $"[EnemySync][Attacks] cliente fallo al replicar '{e.PrefabKey}': {ex.Message}", true);
            }
        }
    }

    internal static void ApplyUpdate(AttackUpdateData d)
    {
        if (!CoopNetworkManager.IsOnlineClient || !SceneMatches(d.SceneHash)) return;
        if (!UpdateSequence.Accept(d.Sequence)) return;
        float now = Time.unscaledTime;
        for (int i = 0; i < d.Updates.Length; i++)
        {
            AttackUpdateEntry e = d.Updates[i];
            if (!Active.TryGetValue(e.Id, out Mirror m) || m.Go == null) continue;
            var pos = new Vector2(e.X, e.Y);
            float dt = now - m.LastRecv;
            m.Velocity = dt > 0.01f && dt < 0.5f ? (pos - m.Target) / dt : Vector2.zero;
            m.Target = pos;
            m.LastRecv = now;
            ApplyLook(m, e.Flags, e.RotCenti);
            ApplyState(m, e.StateHash, e.NormTime);
        }
    }

    internal static void ApplyDespawn(AttackDespawnData d)
    {
        if (!CoopNetworkManager.IsOnlineClient || !SceneMatches(d.SceneHash)) return;
        for (int i = 0; i < d.Ids.Length; i++) Despawn(d.Ids[i]);
    }

    private static void Suppress(GameObject go, string key, string source)
    {
        if (go == null || !go.activeSelf || go.GetComponent<CoopAttackMirror>() != null) return;
        // Only attacks of host-driven puppets (or ownerless enemy-code spawns) are duplicates of host mirrors.
        if (OwnerOf(go) is Enemy owner && owner.GetComponent<CoopEnemyPuppet>() == null) return;
        try { go.SetActive(false); }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacks.cs:suppress"); return; }
        _suppressed++;
        DashParryDebugLog.LogOnce("EnemySync.attackSuppress." + _clientScene + "." + key,
            $"[EnemySync][Attacks] cliente oculta ataque local '{key}' ({source}); solo se muestran los del anfitrion");
    }

    /// <summary>Client, every frame.</summary>
    internal static void ClientTick()
    {
        if (!CoopNetworkManager.IsOnlineClient) return;
        try
        {
            ClientResetIfSceneChanged();

            // Local enemy-originated spawns (e.g. animation events on puppets) would duplicate the host mirrors.
            int frame = Time.frameCount;
            int taken = 0;
            for (int i = 0; i < ClientSuppress.Count; i++)
            {
                if (ClientSuppress[i].Frame >= frame) break;
                Suppress(ClientSuppress[i].Go, ClientSuppress[i].Key, "pool");
                taken = i + 1;
            }
            if (taken > 0) ClientSuppress.RemoveRange(0, taken);

            float now = Time.unscaledTime;
            if (now >= _nextClientScan)
            {
                _nextClientScan = now + ScanInterval;
                foreach (Projectile p in UnityEngine.Object.FindObjectsOfType<Projectile>())
                {
                    if (p == null || !(p.owner is Enemy) || IsEnemyPart(p.gameObject)) continue;
                    Suppress(p.gameObject, EnemyNetIds.PrefabKey(p.gameObject.name), "scan");
                }
            }

            if (Active.Count == 0) return;
            float dt = Time.unscaledDeltaTime;
            float k = 1f - Mathf.Exp(-25f * dt);
            List<ushort> dead = null;
            foreach (Mirror m in Active.Values)
            {
                if (m.Go == null || now - m.LastRecv > MirrorTimeout)
                {
                    (dead ?? (dead = new List<ushort>())).Add(m.Id);
                    continue;
                }
                Transform tr = m.Go.transform;
                Vector3 cur = tr.position;
                Vector2 predicted = m.Target + m.Velocity * Mathf.Min(now - m.LastRecv, 0.15f);
                Vector2 next = (predicted - (Vector2)cur).sqrMagnitude > 16f ? predicted : Vector2.Lerp(cur, predicted, k);
                tr.position = new Vector3(next.x, next.y, cur.z);
                float rot = Mathf.LerpAngle(tr.eulerAngles.z, m.TargetRot, k);
                tr.rotation = Quaternion.Euler(0f, 0f, rot);
            }
            if (dead != null)
            {
                foreach (ushort id in dead)
                {
                    if (Active.TryGetValue(id, out Mirror m) && m.Go != null)
                    {
                        _timedOut++;
                        DashParryDebugLog.LogOnce("EnemySync.attackTimeout." + _clientScene + "." + m.Key,
                            $"[EnemySync][Attacks] cliente: '{m.Key}' id={id} sin actualizaciones {MirrorTimeout}s, se retira");
                    }
                    Despawn(id);
                }
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("EnemySync.attackClientFail." + _clientScene, $"[EnemySync][Attacks] client tick failed: {ex}", true);
        }
    }
}

/// <summary>Every pooled spawn of the game goes through PoolManager.ReuseObject (public): the activation edge.</summary>
[HarmonyPatch(typeof(PoolManager), nameof(PoolManager.ReuseObject))]
internal static class PoolManager_ReuseObject_AttackMirror_Patch
{
    private static void Postfix(GameObject __0, PoolManager.ObjectInstance __result)
    {
        try
        {
            if (__result == null) return;
            EnemySyncAttacks.OnPoolReuse(__0, __result.GameObject);
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncAttacks.cs:ReuseObject"); }
    }
}
