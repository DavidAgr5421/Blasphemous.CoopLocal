using System;
using Framework.FrameworkCore;
using Gameplay.GameControllers.Entities;
using Tools.Level.Layout;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Attached on the online client to every locally spawned (and neutralized) enemy.
/// Driven by host snapshots through EnemySyncClient (step B).
/// </summary>
public class CoopEnemyPuppet : MonoBehaviour
{
    /// <summary>Puppets are drawn this far behind the receive clock (host streams enemies at 20 Hz).</summary>
    private const float InterpDelay = 0.12f;
    /// <summary>Local animator must disagree with the host state this long before it is forced back.</summary>
    private const float AnimDriftTolerance = 0.3f;
    /// <summary>A dead boss stays visible this long (death animation streamed by the host) before it is hidden.</summary>
    private const float BossDeathHideDelay = 4f;

    public uint NetId;
    public Vector2 TargetPos;
    public Enemy Enemy;
    public EnemySpawnPoint SpawnPoint;
    public bool IsBoss;
    /// <summary>False only after a host death event (or a FullSync saying dead). Hidden puppets stay Alive.</summary>
    public bool Alive = true;
    /// <summary>Scaling clone mirrored from the host (no spawn point of its own).</summary>
    public bool IsClone;
    /// <summary>Mirror of a host runtime spawn (EnemySpawnDynamic).</summary>
    public bool IsDynamic;
    public int TargetAnimHash;
    public float TargetAnimNormTime;
    public bool TargetFacingLeft;
    public ushort Hp;

    private readonly SnapshotInterpolator _interp = new SnapshotInterpolator();
    private bool _hasTarget;
    private bool _hasOrientation;
    private bool _hasVisible;
    private bool _lastVisible;
    private float _driftSince = -1f;
    private float _deathHideAt = -1f;
    private bool _animForce; // set by a host hit: the next snapshot anim state is replayed even when its hash is unchanged
    // Animation hashes the host sent while the enemy was reported not alive (its death states), learned at runtime.
    private readonly int[] _deathHashes = new int[4];
    private int _deathHashNext;

    private bool BossDying => !Alive && IsBoss && _deathHideAt > 0f;

    private void Update()
    {
        if (_deathHideAt > 0f && Time.time >= _deathHideAt)
        {
            _deathHideAt = -1f;
            try { gameObject.SetActive(false); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:bossHide"); }
            EnemySyncWorld.OnClientBossHidden(NetId);
            return;
        }
        if (!_hasTarget || !MultiPlayer.CoopNetworkManager.IsOnlineClient) return;
        if (!_interp.Sample(Time.unscaledTime - InterpDelay, out float x, out float y)) return;
        Vector3 cur = transform.position;
        transform.position = new Vector3(x, y, cur.z);
    }

    /// <summary>Host hit landed on this enemy: the next snapshot animation state is replayed from its normTime, so repeated hurts replay.</summary>
    internal void NotifyHit()
    {
        _animForce = true;
    }

    private bool IsKnownDeathHash(int hash)
    {
        if (hash == 0) return false;
        for (int i = 0; i < _deathHashes.Length; i++)
        {
            if (_deathHashes[i] == hash) return true;
        }
        return false;
    }

    private void RememberDeathHash(int hash)
    {
        if (hash == 0 || IsKnownDeathHash(hash)) return;
        _deathHashes[_deathHashNext] = hash;
        _deathHashNext = (_deathHashNext + 1) % _deathHashes.Length;
    }

    internal void ApplyState(EnemyStateEntry e)
    {
        if (BossDying)
        {
            // Dead boss: keep mirroring position / animation (death sequence) until the delayed hide.
            if (!gameObject.activeInHierarchy) return;
            TargetPos = new Vector2(e.X, e.Y);
            _interp.Add(Time.unscaledTime, e.X, e.Y);
            _hasTarget = true;
            if (Enemy == null || e.AnimShortHash == 0 || e.AnimShortHash == TargetAnimHash) return;
            try
            {
                Animator a = Enemy.Animator;
                if (a != null && a.isActiveAndEnabled && a.HasState(0, e.AnimShortHash))
                {
                    TargetAnimHash = e.AnimShortHash;
                    a.Play(e.AnimShortHash, 0, e.AnimNormTime / 255f);
                }
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:bossDyingAnim"); }
            return;
        }
        if (!Alive) return;
        if ((e.Flags & EnemyStateFlags.Alive) == 0 && IsBoss)
        {
            // Boss at hp 0 / dying: keep it visible; the reliable death event starts the death sequence.
            RememberDeathHash(e.AnimShortHash);
            return;
        }
        if ((e.Flags & EnemyStateFlags.Alive) == 0)
        {
            // Transient non-alive tick (dying / hp<=0): hide only. Death itself comes from the reliable death event.
            RememberDeathHash(e.AnimShortHash);
            Hide();
            return;
        }

        if (!gameObject.activeInHierarchy) Show(new Vector2(e.X, e.Y));

        TargetPos = new Vector2(e.X, e.Y);
        _interp.Add(Time.unscaledTime, e.X, e.Y);
        _hasTarget = true;
        Hp = e.Hp;
        TargetFacingLeft = (e.Flags & EnemyStateFlags.FacingLeft) != 0;
        TargetAnimNormTime = e.AnimNormTime / 255f;

        if (Enemy == null) return;

        // HP: only the stat (health bars); never Damage/Kill.
        try { if (e.Hp > 0) Enemy.Stats.Life.Current = e.Hp; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:69"); }

        // Orientation
        if (!_hasOrientation || TargetFacingLeft != ((Enemy.Status.Orientation) == EntityOrientation.Left))
        {
            _hasOrientation = true;
            try
            {
                Enemy.SetOrientation(TargetFacingLeft ? EntityOrientation.Left : EntityOrientation.Right);
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:79"); }
        }

        // Animation
        if (e.AnimShortHash != 0)
        {
            try
            {
                Animator anim = Enemy.Animator;
                if (anim != null && anim.isActiveAndEnabled && anim.HasState(0, e.AnimShortHash))
                {
                    bool hostChanged = e.AnimShortHash != TargetAnimHash;
                    // Local animator drifted (its own transitions) while the host stayed in the same state:
                    // only correct it once the drift persists, so short local transitions do not stutter.
                    bool drifted = anim.GetCurrentAnimatorStateInfo(0).shortNameHash != e.AnimShortHash && !anim.IsInTransition(0);
                    bool replay = hostChanged;
                    if (drifted)
                    {
                        if (_driftSince < 0f) _driftSince = Time.time;
                        else if (Time.time - _driftSince >= AnimDriftTolerance) replay = true;
                    }
                    else
                    {
                        _driftSince = -1f;
                    }
                    // Host hit: replay this state now even when the hash is unchanged (restarts it from its normTime).
                    if (_animForce)
                    {
                        replay = true;
                        _animForce = false;
                        CoopNetDiag.OnAnimForced();
                    }
                    if (replay)
                    {
                        TargetAnimHash = e.AnimShortHash;
                        _driftSince = -1f;
                        anim.Play(e.AnimShortHash, 0, TargetAnimNormTime);
                    }
                }
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:92"); }
        }

        // Visibility
        bool visible = (e.Flags & EnemyStateFlags.Visible) != 0;
        if (!_hasVisible || visible != _lastVisible)
        {
            _hasVisible = true;
            _lastVisible = visible;
            try { if (Enemy.SpriteRenderer != null) Enemy.SpriteRenderer.enabled = visible; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:101"); }
        }
    }

    internal void ApplyFull(EnemyFullSyncEntry f)
    {
        // FullSync is authoritative: an enemy the host reports alive is revived/shown here.
        Alive = true;
        _deathHideAt = -1f;
        // A hidden puppet is re-shown (Show resets the interpolator); a visible one only gets the authoritative
        // snapshot, so a periodic full refresh does not stall the interpolated motion.
        if (!gameObject.activeInHierarchy) Show(new Vector2(f.X, f.Y));
        TargetPos = new Vector2(f.X, f.Y);
        _interp.Add(Time.unscaledTime, f.X, f.Y);
        _hasTarget = true;
        Hp = f.Hp;
        try { if (Enemy != null && f.Hp > 0) Enemy.Stats.Life.Current = f.Hp; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:111"); }
    }

    /// <summary>Host death event / FullSync dead: the puppet stays hidden until a respawn or an authoritative FullSync.</summary>
    internal void MarkDead()
    {
        if (BossDying) return;
        bool wasAlive = Alive;
        Alive = false;
        if (IsBoss && wasAlive && gameObject.activeInHierarchy)
        {
            // Boss: drain the bar and keep the body for the streamed death sequence, then hide (Update).
            try { if (Enemy != null) Enemy.Stats.Life.Current = 0.01f; } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:bossLife"); }
            _deathHideAt = Time.time + BossDeathHideDelay;
            return;
        }
        _deathHideAt = -1f;
        try { gameObject.SetActive(false); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:MarkDead"); }
    }

    /// <summary>Absent from the host stream / culled: hide but keep Alive so a later alive entry re-shows it.</summary>
    internal void Hide()
    {
        try { if (gameObject.activeSelf) gameObject.SetActive(false); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:Hide"); }
    }

    /// <summary>Boss bar maximum: mirrors the host Life.Final (the host scales boss HP, the client does not).</summary>
    internal void ApplyLifeMax(float max)
    {
        if (Enemy == null || max <= 0f) return;
        try
        {
            if (Mathf.Abs(Enemy.Stats.Life.Final - max) <= 0.5f) return;
            Enemy.Stats.Life.MaxValue = max;
            Enemy.Stats.Life.SetPermanentBonus(0f);
            if (Hp > 0) Enemy.Stats.Life.Current = Hp;
            DashParryDebugLog.LogOnce("EnemySync.lifeMax." + NetId + "." + (int)max,
                $"[EnemySync][Boss] puppet {NetId} '{name}': vida maxima ajustada a la del host ({max:F0})");
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:ApplyLifeMax"); }
    }

    /// <summary>
    /// Re-activates a hidden puppet at pos and resets the mirrored state so the next entry re-applies everything.
    /// Inactive ancestors (e.g. arena containers whose client-side trigger never fired) are activated as well.
    /// </summary>
    internal void Show(Vector2 pos)
    {
        try
        {
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            if (!gameObject.activeInHierarchy)
            {
                var activated = new System.Text.StringBuilder();
                for (Transform t = transform.parent; t != null; t = t.parent)
                {
                    if (t.gameObject.activeSelf) continue;
                    t.gameObject.SetActive(true);
                    if (activated.Length > 0) activated.Append(',');
                    activated.Append(t.name);
                }
                DashParryDebugLog.LogOnce("EnemySync.activatedParents." + NetId,
                    $"[EnemySync] puppet {NetId} '{name}': activated inactive parents [{activated}]");
            }
        }
        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopEnemyPuppet.cs:Show"); }

        Vector3 cur = transform.position;
        transform.position = new Vector3(pos.x, pos.y, cur.z);
        TargetPos = pos;
        _interp.Reset();
        _interp.Add(Time.unscaledTime, pos.x, pos.y);
        _hasTarget = true;
        _hasOrientation = false;
        _hasVisible = false;
        _driftSince = -1f;
        _deathHideAt = -1f;
        TargetAnimHash = 0; // animator restarts on activation: replay the host state
    }
}
