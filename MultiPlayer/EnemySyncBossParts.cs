using System;
using System.Collections.Generic;
using Gameplay.GameControllers.Entities;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Multi-part / phased bosses: the host streams, per registered boss, every non-root Animator (state + time), the
/// active state of the boss root's direct children and child SpriteRenderer enabled/flipX, plus Life.Final for the
/// boss bar. 10 Hz on change, full refresh every second, one unreliable packet per boss (bounded by BossPartsCodec).
/// The root animator / renderer stay with the regular EnemyState stream (CoopEnemyPuppet).
/// </summary>
internal static class EnemySyncBossParts
{
    private const float Interval = 0.1f;
    private const float FullInterval = 1f;
    private const float AnimDriftTolerance = 0.3f;

    // ------------------------------------------------------------------ shared layout

    /// <summary>Deterministic part lists of a boss root (same order on host and client for the same hierarchy).</summary>
    private sealed class Layout
    {
        public Animator[] Animators;
        public ushort[] AnimHashes;
        public Transform[] Children;
        public ushort[] ChildHashes;
        public SpriteRenderer[] Renderers;
        public ushort[] RendererHashes;
        // client only
        public int[] LastPlayed;
        public float[] DriftSince;
        public float BuiltAt;
    }

    private static Layout BuildLayout(Enemy en)
    {
        var l = new Layout();
        Animator rootAnim = null;
        SpriteRenderer rootSr = null;
        try { rootAnim = en.Animator; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncBossParts.cs:rootAnim"); }
        try { rootSr = en.SpriteRenderer; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncBossParts.cs:rootSr"); }

        var anims = new List<Animator>();
        foreach (Animator a in en.GetComponentsInChildren<Animator>(true))
        {
            if (a == null || a == rootAnim) continue;
            anims.Add(a);
            if (anims.Count >= BossPartsCodec.MaxAnimators) break;
        }
        l.Animators = anims.ToArray();
        l.AnimHashes = new ushort[l.Animators.Length];
        for (int i = 0; i < l.Animators.Length; i++) l.AnimHashes[i] = EnemyNetIds.NameHash16(l.Animators[i].gameObject.name);

        Transform root = en.transform;
        int nc = Math.Min(root.childCount, BossPartsCodec.MaxChildren);
        l.Children = new Transform[nc];
        l.ChildHashes = new ushort[nc];
        for (int i = 0; i < nc; i++)
        {
            l.Children[i] = root.GetChild(i);
            l.ChildHashes[i] = EnemyNetIds.NameHash16(l.Children[i].name);
        }

        var rends = new List<SpriteRenderer>();
        foreach (SpriteRenderer r in en.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (r == null || r == rootSr) continue;
            rends.Add(r);
            if (rends.Count >= BossPartsCodec.MaxRenderers) break;
        }
        l.Renderers = rends.ToArray();
        l.RendererHashes = new ushort[l.Renderers.Length];
        for (int i = 0; i < l.Renderers.Length; i++) l.RendererHashes[i] = EnemyNetIds.NameHash16(l.Renderers[i].gameObject.name);

        l.LastPlayed = new int[l.Animators.Length];
        l.DriftSince = new float[l.Animators.Length];
        for (int i = 0; i < l.DriftSince.Length; i++) l.DriftSince[i] = -1f;
        l.BuiltAt = Time.time;
        return l;
    }

    private static ushort ClampLife(float v)
    {
        if (v <= 0f) return 0;
        if (v >= ushort.MaxValue) return ushort.MaxValue;
        return (ushort)Mathf.RoundToInt(v);
    }

    // ------------------------------------------------------------------ host

    private static float _next;
    private static float _nextFull;
    private static ushort _sequence;
    private static ushort _hostScene;
    private static readonly Dictionary<uint, BossPartsData> LastSent = new Dictionary<uint, BossPartsData>();

    private static BossPartsData Build(uint netId, Enemy en, ushort sceneHash)
    {
        Layout l = BuildLayout(en);
        var d = new BossPartsData { SceneHash = sceneHash, NetId = netId };
        try { d.LifeMax = ClampLife(en.Stats.Life.Final); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncBossParts.cs:lifeMax"); }

        d.Animators = new BossAnimatorPart[l.Animators.Length];
        for (int i = 0; i < l.Animators.Length; i++)
        {
            Animator a = l.Animators[i];
            var part = new BossAnimatorPart { NameHash = l.AnimHashes[i], Enabled = a.enabled };
            try
            {
                if (a.isActiveAndEnabled && a.runtimeAnimatorController != null)
                {
                    AnimatorStateInfo info = a.GetCurrentAnimatorStateInfo(0);
                    part.StateHash = info.shortNameHash;
                    float t = info.normalizedTime;
                    t -= Mathf.Floor(t);
                    part.NormTime = (byte)Mathf.Clamp(Mathf.RoundToInt(t * 255f), 0, 255);
                }
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "EnemySyncBossParts.cs:animState"); }
            d.Animators[i] = part;
        }

        d.Children = new BossChildPart[l.Children.Length];
        for (int i = 0; i < l.Children.Length; i++)
            d.Children[i] = new BossChildPart { NameHash = l.ChildHashes[i], Active = l.Children[i].gameObject.activeSelf };

        d.Renderers = new BossRendererPart[l.Renderers.Length];
        for (int i = 0; i < l.Renderers.Length; i++)
            d.Renderers[i] = new BossRendererPart { NameHash = l.RendererHashes[i], Enabled = l.Renderers[i].enabled, FlipX = l.Renderers[i].flipX };
        return d;
    }

    internal static void HostTick()
    {
        if (!CoopNetworkManager.IsOnlineHost || Time.time < _next) return;
        _next = Time.time + Interval;
        ushort sceneHash = EnemySyncRegistry.SceneHash16();
        if (sceneHash != _hostScene) { _hostScene = sceneHash; LastSent.Clear(); }
        bool full = Time.time >= _nextFull;
        if (full) _nextFull = Time.time + FullInterval;

        foreach (var reg in EnemySyncRegistry.GetAll())
        {
            if (!reg.IsBoss || reg.Enemy == null || !reg.Enemy.gameObject.activeInHierarchy) continue;
            try
            {
                BossPartsData d = Build(reg.NetId, reg.Enemy, sceneHash);
                if (!full && LastSent.TryGetValue(reg.NetId, out BossPartsData prev) && BossPartsCodec.ContentEquals(prev, d)) continue;
                LastSent[reg.NetId] = d;
                d.Sequence = ++_sequence;
                byte[] packet = BossPartsCodec.Serialize(d);
                foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
                    CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_STATE, EP2PSend.k_EP2PSendUnreliableNoDelay);
                DashParryDebugLog.LogOnce("EnemySync.bossPartsSent." + sceneHash + "." + reg.NetId,
                    $"[EnemySync][BossParts] host envia boss {reg.NetId} '{reg.Enemy.name}': animators={d.Animators.Length} children={d.Children.Length} renderers={d.Renderers.Length} lifeMax={d.LifeMax} bytes={packet.Length}", true);
            }
            catch (Exception ex)
            {
                DashParryDebugLog.LogOnce("EnemySync.bossPartsHostFail." + reg.NetId, $"[EnemySync][BossParts] host build failed for {reg.NetId}: {ex.Message}", true);
            }
        }
    }

    // ------------------------------------------------------------------ client

    private static readonly Dictionary<uint, Layout> ClientLayouts = new Dictionary<uint, Layout>();
    private static readonly Dictionary<uint, SequenceFilter> Sequences = new Dictionary<uint, SequenceFilter>();
    private static ushort _clientScene;

    private static int Match(ushort[] hashes, int index, ushort hash)
    {
        if (index < hashes.Length && hashes[index] == hash) return index;
        for (int i = 0; i < hashes.Length; i++) if (hashes[i] == hash) return i;
        return -1;
    }

    private static bool LayoutValid(Layout l, BossPartsData d)
    {
        if (l == null) return false;
        bool countsDiffer = l.Animators.Length != d.Animators.Length || l.Children.Length != d.Children.Length || l.Renderers.Length != d.Renderers.Length;
        // Different structure (runtime children on one side): rebuild at most every 2 s, matching by name hash meanwhile.
        if (countsDiffer && Time.time - l.BuiltAt >= 2f) return false;
        for (int i = 0; i < l.Animators.Length; i++) if (l.Animators[i] == null) return false;
        for (int i = 0; i < l.Children.Length; i++) if (l.Children[i] == null) return false;
        for (int i = 0; i < l.Renderers.Length; i++) if (l.Renderers[i] == null) return false;
        return true;
    }

    internal static void Apply(BossPartsData d)
    {
        try
        {
            if (d.SceneHash != EnemySyncRegistry.SceneHash16()) return;
            if (d.SceneHash != _clientScene) { _clientScene = d.SceneHash; ClientLayouts.Clear(); Sequences.Clear(); }
            if (!Sequences.TryGetValue(d.NetId, out SequenceFilter seq)) Sequences[d.NetId] = seq = new SequenceFilter();
            if (!seq.Accept(d.Sequence)) return;

            if (!EnemySyncRegistry.TryGet(d.NetId, out EnemySyncRegistry.Entry reg) || reg.Enemy == null) return;
            CoopEnemyPuppet puppet = reg.Enemy.GetComponent<CoopEnemyPuppet>();
            if (puppet == null || !puppet.gameObject.activeInHierarchy) return;
            puppet.ApplyLifeMax(d.LifeMax);

            ClientLayouts.TryGetValue(d.NetId, out Layout l);
            if (!LayoutValid(l, d))
            {
                // Children toggled since the last build can change GetComponentsInChildren results only by
                // destruction / addition; rebuild once per mismatch and match by name hash.
                l = BuildLayout(reg.Enemy);
                ClientLayouts[d.NetId] = l;
                if (l.Animators.Length != d.Animators.Length || l.Children.Length != d.Children.Length || l.Renderers.Length != d.Renderers.Length)
                {
                    DashParryDebugLog.LogOnce("EnemySync.bossPartsLayout." + d.SceneHash + "." + d.NetId,
                        $"[EnemySync][BossParts] boss {d.NetId} '{puppet.name}': estructura distinta host/cliente anims {d.Animators.Length}/{l.Animators.Length} children {d.Children.Length}/{l.Children.Length} renderers {d.Renderers.Length}/{l.Renderers.Length} (se empareja por nombre)", true);
                }
            }
            DashParryDebugLog.LogOnce("EnemySync.bossPartsRecv." + d.SceneHash + "." + d.NetId,
                $"[EnemySync][BossParts] cliente recibe boss {d.NetId} '{puppet.name}': animators={d.Animators.Length} children={d.Children.Length} renderers={d.Renderers.Length} lifeMax={d.LifeMax}");

            // 1) phase parts (direct children) first so animators that just became active can be driven.
            for (int i = 0; i < d.Children.Length; i++)
            {
                int k = Match(l.ChildHashes, i, d.Children[i].NameHash);
                if (k < 0 || l.Children[k] == null) continue;
                GameObject go = l.Children[k].gameObject;
                if (go.GetComponent<CoopEnemyPuppet>() != null) continue; // a registered part drives itself
                if (go.activeSelf != d.Children[i].Active) go.SetActive(d.Children[i].Active);
            }

            // 2) renderers
            for (int i = 0; i < d.Renderers.Length; i++)
            {
                int k = Match(l.RendererHashes, i, d.Renderers[i].NameHash);
                if (k < 0 || l.Renderers[k] == null) continue;
                SpriteRenderer r = l.Renderers[k];
                if (r.enabled != d.Renderers[i].Enabled) r.enabled = d.Renderers[i].Enabled;
                if (r.flipX != d.Renderers[i].FlipX) r.flipX = d.Renderers[i].FlipX;
            }

            // 3) animators
            float now = Time.time;
            for (int i = 0; i < d.Animators.Length; i++)
            {
                BossAnimatorPart part = d.Animators[i];
                int k = Match(l.AnimHashes, i, part.NameHash);
                if (k < 0 || l.Animators[k] == null) continue;
                Animator a = l.Animators[k];
                if (a.enabled != part.Enabled) a.enabled = part.Enabled;
                if (part.StateHash == 0 || !a.isActiveAndEnabled || a.runtimeAnimatorController == null) continue;
                if (!a.HasState(0, part.StateHash)) continue;

                bool replay = part.StateHash != l.LastPlayed[k];
                bool drifted = a.GetCurrentAnimatorStateInfo(0).shortNameHash != part.StateHash && !a.IsInTransition(0);
                if (!replay && drifted)
                {
                    if (l.DriftSince[k] < 0f) l.DriftSince[k] = now;
                    else if (now - l.DriftSince[k] >= AnimDriftTolerance) replay = true;
                }
                else if (!drifted)
                {
                    l.DriftSince[k] = -1f;
                }
                if (replay)
                {
                    l.LastPlayed[k] = part.StateHash;
                    l.DriftSince[k] = -1f;
                    a.Play(part.StateHash, 0, part.NormTime / 255f);
                }
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("EnemySync.bossPartsApplyFail." + d.NetId, $"[EnemySync][BossParts] apply failed for {d.NetId}: {ex.Message}", true);
        }
    }
}
