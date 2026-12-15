﻿using System;
using System.Collections.Generic;
using Framework.FrameworkCore;
using Framework.Managers;
using Gameplay.GameControllers.Effects.Player.Recolor;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Steamworks;
using UnityEngine;
using CreativeSpore.SmartColliders;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Client-side movement (ClientSideMovement setting, negotiated in the handshake). The online client's MAIN player is its
/// real local Penitent: displayed and moved by local physics, so it answers input instantly. Everything else is unchanged:
/// the client still streams input (the host keeps simulating attacks / parry / dash / prayer / heal / interact so damage
/// works) and additionally streams ClientOwnState at 30 Hz. The host follows that position (SnapshotInterpolator, small
/// delay) instead of the position its own simulation of the guest would give, except while the host owns the state of the
/// guest (dead, hurt, cutscene, level change, prie-dieu...): then it ignores the reports and sends ClientCorrection.
/// Client part: Update/LateUpdate when <see cref="ClientActive"/>. Host part: LateUpdate for each slot of a client that
/// requested the feature (<see cref="CoopNetworkManager.IsClientMoveSlot"/>).
/// </summary>
internal class CoopClientMovement : MonoBehaviour
{
    // ------------------------------------------------------------------ shared state

    /// <summary>Client: the host accepted this PC's handshake AND honours client-side movement for the main player.</summary>
    internal static bool ClientHonoured { get; private set; }

    /// <summary>Client: the local Penitent of the main player owns its position (flag on at both ends).</summary>
    internal static bool ClientActive
    {
        get
        {
            return ClientHonoured && CoopSettings.ClientSideMovement && CoopNetworkManager.IsOnlineClient && CoopNetworkManager.HandshakeAccepted;
        }
    }

    /// <summary>Client: <paramref name="slot"/> is this PC's main player and its local Penitent owns the position.</summary>
    internal static bool IsClientOwned(int slot)
    {
        return ClientActive && slot == CoopNetworkManager.LocalAssignedSlot;
    }

    /// <summary>
    /// Host: true when the guest Penitent <paramref name="p"/> moves by its client's report (client-side movement negotiated
    /// for its slot). Host-side movement fixups (wall stick, ladder, crouch/jump suppression, dash lock...) must not touch
    /// such a guest: they would fight the client's own simulation. Every call that returns true is counted in the 10 s window.
    /// </summary>
    internal static bool HostSkipsMovementFixup(Penitent p)
    {
        if (p == null || !CoopNetworkManager.IsOnlineHost) return false;
        if (!CoopLocal.IsGuestPlayer(p, out int slot)) return false;
        if (!CoopNetworkManager.IsClientMoveSlot(slot)) return false;
        windowFixupsSkipped++;
        if (!fixupLogged[slot])
        {
            fixupLogged[slot] = true;
            LogInfo($"[ClientMove] host: arreglos de movimiento P{slot + 1} desactivados (cliente manda)");
        }
        return true;
    }

    internal static void OnClientHandshakeAccepted(bool honoured)
    {
        ClientHonoured = honoured;
        ResetClientState();
    }

    internal static void ResetClientState()
    {
        pendingCorrection = false;
        hostSaysDead = false;
        SetKneelHold(false);
        if (_instance != null) _instance.ResetClientInstance();
    }

    internal static void ResetAll()
    {
        ClientHonoured = false;
        pendingCorrection = false;
        hostSaysDead = false;
        SetKneelHold(false);
        for (int i = 0; i < hostStates.Length; i++)
        {
            if (hostStates[i] != null && hostStates[i].GravityZeroed)
                SetHostGravitySuppressed(hostStates[i], CoopPlayerRegistry.GetPenitent(i), false);
            hostStates[i] = null;
            CoopNetworkManager.SetGuestMovementSuppressed(i, false);
        }
        if (_instance != null) _instance.ResetClientInstance();
    }

    private static CoopClientMovement _instance;

    private static string CurrentScene()
    {
        try { return Core.LevelManager != null && Core.LevelManager.currentLevel != null ? Core.LevelManager.currentLevel.LevelName : ""; }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopClientMovement.CurrentScene"); return ""; }
    }

    private static bool InsideLevelChange()
    {
        return Core.LevelManager == null || Core.LevelManager.InsideChangeLevel;
    }

    private static void LogInfo(string msg)
    {
        if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Info(msg, Main.CoopLocal);
    }

    /// <summary>Logs each correction reason once per scene (one set per side).</summary>
    private sealed class OncePerScene
    {
        private string scene = "";
        private readonly HashSet<byte> seen = new HashSet<byte>();

        internal bool First(byte reason)
        {
            string now = CurrentScene();
            if (now != scene) { scene = now; seen.Clear(); }
            return seen.Add(reason);
        }
    }

    private void Awake()
    {
        _instance = this;
    }

    private void LateUpdate()
    {
        try
        {
            if (CoopNetworkManager.IsOnlineClient) ClientTick();
            else if (CoopNetworkManager.IsOnlineHost) HostTick();
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "CoopClientMovement.LateUpdate");
        }
    }

    // =================================================================== CLIENT

    private const float EntrySettleSeconds = 0.2f;  // host states received sooner after a level load still belong to the previous scene
    private const float EntryTimeoutSeconds = 3f;   // without fresh host state the Penitent is placed at its last known puppet position
    private const float AlignMaxStateAge = 0.5f;
    private const float SendInterval = 1f / 30f;
    private const float CorrectionSnapDistance = 2f;
    private const float CorrectionBlendSeconds = 0.15f;
    private const float HurtCooldown = 0.3f;
    private const float ThrowClearDelay = 0.4f;

    private int penitentId;
    private float spawnTime;
    private bool aligned;
    private float nextSend;
    private ushort sequence;
    private float nextCosmetics;
    private string appliedSkin = "";
    private bool activeLogged;
    private float blendUntil;
    private Vector3 blendTarget;
    private bool blending;
    private float throwClearAt = -1f;
    private float lastHurt = -10f;
    private readonly OncePerScene clientCorrectionLog = new OncePerScene();

    private static bool pendingCorrection;
    private static ClientCorrectionData pending;

    private const string EntryBlockerName = "COOP_ENTRY";
    private const string KneelBlockerName = "COOP_KNEEL";
    private static bool entryHeld;
    private static bool kneelHeld;

    /// <summary>Client: the local Penitent is held hidden after a level load; the camera follows its puppet meanwhile.</summary>
    internal static bool EntryPending => entryHeld;

    /// <summary>Client: the local Penitent is hidden and input-locked while a PrieDieu kneel clone replaces it.</summary>
    internal static bool KneelPending => kneelHeld;

    /// <summary>
    /// Holds (hidden + input blocked) or releases the local Penitent for a level entry. Vanilla re-enables its
    /// SpriteRenderer, so the hold re-hides it every frame it is called.
    /// </summary>
    private static void SetEntryHold(Penitent local, bool hold)
    {
        try
        {
            if (hold && !entryHeld) Core.Input.SetBlocker(EntryBlockerName, blocking: true);
            else if (!hold && entryHeld) Core.Input.SetBlocker(EntryBlockerName, blocking: false);
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopClientMovement.EntryInput"); }
        entryHeld = hold;

        Penitent target = local != null ? local : (Core.Logic != null ? Core.Logic.Penitent : null);
        if (target != null && target.SpriteRenderer != null)
        {
            if (hold) target.SpriteRenderer.enabled = false;
            else if (!kneelHeld) target.SpriteRenderer.enabled = true;
        }
    }

    /// <summary>Holds (hidden + input blocked) or releases the local Penitent during a PrieDieu kneel routine.</summary>
    internal static void SetKneelHold(bool hold)
    {
        try
        {
            if (hold && !kneelHeld) Core.Input.SetBlocker(KneelBlockerName, blocking: true);
            else if (!hold && kneelHeld) Core.Input.SetBlocker(KneelBlockerName, blocking: false);
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopClientMovement.KneelInput"); }
        kneelHeld = hold;

        Penitent target = Core.Logic != null ? Core.Logic.Penitent : null;
        if (target != null && target.SpriteRenderer != null)
        {
            if (hold) target.SpriteRenderer.enabled = false;
            else if (!entryHeld && ClientActive) target.SpriteRenderer.enabled = true;
        }
    }

    private void ResetClientInstance()
    {
        SetEntryHold(null, false);
        SetKneelHold(false);
        ReleaseDeadHold();
        ReleaseLocalFall();
        penitentId = 0;
        aligned = false;
        sequence = 0;
        appliedSkin = "";
        activeLogged = false;
        blending = false;
        throwClearAt = -1f;
    }

    /// <summary>Client: a ClientCorrection arrived (reliable). It is applied in the next LateUpdate.</summary>
    internal static void ClientReceiveCorrection(ClientCorrectionData d)
    {
        if (!IsClientOwned(d.Slot)) return;
        if (d.Reason == ClientCorrectionReason.Teleport || d.Reason == ClientCorrectionReason.LevelChange || d.Reason == ClientCorrectionReason.Dead)
            ReleaseLocalFall();
        if (!ClientCorrectionReason.ShouldReplace(pendingCorrection, pending.Reason, d.Reason)) return;
        pending = d;
        pendingCorrection = true;
    }

    // ------------------------------------------------------------------ local fall hold (client)

    private static bool localFallHeld;
    private static Vector3 localFallPos;

    /// <summary>True on the online client's local Penitent when <paramref name="pen"/> is the main player (its own death is host-decided).</summary>
    internal static bool IsLocalClientPenitent(Penitent pen)
    {
        return pen != null && CoopNetworkManager.IsOnlineClient && Core.Logic != null && pen == Core.Logic.Penitent;
    }

    /// <summary>
    /// Client: the local Penitent fell out of the level (abyss trap). It is frozen where it was until the host reports a
    /// teleport, a level change or its death. The host's guest follows the frozen position and dies on the host side.
    /// </summary>
    internal static void HoldLocalFall(Penitent pen)
    {
        if (!IsLocalClientPenitent(pen)) return;
        if (!localFallHeld)
        {
            localFallHeld = true;
            localFallPos = pen.transform.position;
            LogInfo($"[ClientMove] cliente: caida fuera del nivel detenida en ({localFallPos.x:F1}, {localFallPos.y:F1}) hasta orden del anfitrion");
        }
        PlaceLocal(pen, localFallPos, zeroVelocity: true);
    }

    private static void ReleaseLocalFall()
    {
        localFallHeld = false;
    }

    // ------------------------------------------------------------------ local death ignored (client)

    private static readonly OncePerScene localDeathLog = new OncePerScene();

    /// <summary>
    /// Online client: the local Penitent's death is decided by the host. Reverts a local Status.Dead (hazards, falls, spikes)
    /// so no death state, PendingRevive, game over, DeadScreen or save runs on this PC. Returns true when a death was ignored.
    /// </summary>
    internal static bool IgnoreLocalDeath(Penitent pen)
    {
        if (!IsLocalClientPenitent(pen) || pen.Status == null || !pen.Status.Dead) return false;
        pen.Status.Dead = false;
        pen.DeathEventLaunched = false;
        if (localDeathLog.First(1)) LogInfo("[ClientMove] cliente: muerte local ignorada (la decide el anfitrion)");
        return true;
    }

    /// <summary>Online client: a local kill order (instant kill) for the main player is dropped entirely.</summary>
    internal static bool BlockLocalKill(Penitent pen)
    {
        if (!IsLocalClientPenitent(pen)) return false;
        if (localDeathLog.First(2)) LogInfo("[ClientMove] cliente: muerte local ignorada (la decide el anfitrion)");
        return true;
    }

    private void ClientTick()
    {
        if (!ClientActive) return;
        Penitent local = Core.Logic != null ? Core.Logic.Penitent : null;
        if (local == null || local.Status == null) return;
        float now = Time.unscaledTime;
        int slot = CoopNetworkManager.LocalAssignedSlot;

        // A new local Penitent appears on every level load: show it, and wait for fresh host state before sending anything.
        int id = local.GetInstanceID();
        if (id != penitentId)
        {
            penitentId = id;
            spawnTime = now;
            aligned = false;
            blending = false;
            appliedSkin = "";
            nextCosmetics = 0f;
            pendingCorrection = false;
            ReleaseDeadHold(); // the death hold belongs to the previous Penitent; re-entered below if the host still reports it dead
            ReleaseLocalFall();
            SetEntryHold(local, true);
            Player2ProgressionSync.ReapplyClientProgressionIfPending(local);
        }
        if (InsideLevelChange())
        {
            spawnTime = now;
            aligned = false;
            pendingCorrection = false;
            return;
        }

        if (now >= nextCosmetics)
        {
            nextCosmetics = now + 1f;
            ApplyLocalCosmetics(local, slot);
        }

        if (throwClearAt > 0f && now >= throwClearAt)
        {
            throwClearAt = -1f;
            ClearThrowBool(local);
        }

        if (!aligned)
        {
            // Hidden and input-blocked until the first host state of this scene arrives (or the timeout), then snapped in.
            SetEntryHold(local, true);
            CoopClientWorldSync.PlayerPuppet puppet = CoopClientWorldSync.Instance != null ? CoopClientWorldSync.Instance.TryGetPuppet(slot) : null;
            ushort localHash = EnemySyncRegistry.SceneHash16();
            bool sceneMatched = puppet != null && !puppet.IsDead
                && localHash != 0 && puppet.RawPosSceneHash == localHash
                && now - puppet.RawPosTime <= AlignMaxStateAge;
            bool newState = sceneMatched || (puppet != null && !puppet.IsDead
                && puppet.LastStateTime >= spawnTime + EntrySettleSeconds
                && now - puppet.LastStateTime <= AlignMaxStateAge);
            bool timedOut = now - spawnTime >= EntryTimeoutSeconds;
            if (!newState && !timedOut) return;
            if (puppet != null && puppet.Root != null)
            {
                // Newest raw host position received for this scene (the Root is still the interpolated track of the previous scene).
                // Falls back to the Root only when no post-load snapshot exists (timeout).
                bool rawIsCurrent = sceneMatched || puppet.RawPosTime >= spawnTime + EntrySettleSeconds;
                Vector3 entryPos = rawIsCurrent ? new Vector3(puppet.RawPos.x, puppet.RawPos.y, puppet.Root.transform.position.z) : puppet.Root.transform.position;
                puppet.Interp.Reset();
                puppet.Interp.Add(now, entryPos.x, entryPos.y);
                PlaceLocal(local, entryPos, zeroVelocity: true);
            }
            aligned = true;
            SetEntryHold(local, false);
            LogInfo($"[ClientMove] cliente: entrada en '{CurrentScene()}' lista ({(newState ? "estado nuevo del anfitrion" : "timeout, ultima posicion conocida")})");
        }

        if (pendingCorrection)
        {
            pendingCorrection = false;
            ApplyCorrection(local, pending);
        }
        if (localFallHeld) PlaceLocal(local, localFallPos, zeroVelocity: true);
        if (blending) StepBlend(local, now);
        UpdateDeadHold(local, now);
        if (kneelHeld && local.SpriteRenderer != null) local.SpriteRenderer.enabled = false;

        if (now >= nextSend)
        {
            // Accumulator: keeps the send cadence at SendInterval instead of quantizing to the frame rate.
            nextSend += SendInterval;
            if (now - nextSend > SendInterval) nextSend = now;
            SendOwnState(local, slot);
        }
    }

    private void SendOwnState(Penitent local, int slot)
    {
        if (CoopLobbyManager.HostSteamId == CSteamID.Nil) return;
        Vector3 pos = local.transform.position;
        float vx = 0f, vy = 0f;
        PlatformCharacterController ctrl = local.PlatformCharacterController;
        if (ctrl != null && ctrl.PlatformCharacterPhysics != null)
        {
            vx = ctrl.PlatformCharacterPhysics.HSpeed;
            vy = ctrl.PlatformCharacterPhysics.VSpeed;
        }
        Animator anim = local.Animator;
        ClientOwnFlags flags = ClientOwnFlags.None;
        if (local.Status.IsGrounded) flags |= ClientOwnFlags.Grounded;
        if (local.IsCrouched) flags |= ClientOwnFlags.Crouch;
        if (local.IsDashing) flags |= ClientOwnFlags.Dash;
        if (local.IsJumping) flags |= ClientOwnFlags.Jumping;
        if (local.Status.Dead) flags |= ClientOwnFlags.Dead;

        byte[] packet = ClientMovementCodec.Serialize(new ClientOwnStateData
        {
            Slot = (byte)slot,
            Sequence = ++sequence,
            PosX = pos.x,
            PosY = pos.y,
            VelX = vx,
            VelY = vy,
            FacingRight = local.SpriteRenderer == null || !local.SpriteRenderer.flipX,
            AnimFullHash = CoopAnimationStates.GetStateHash(anim),
            AnimNormTime = CoopAnimationStates.GetNormTime(anim),
            Flags = flags,
            AnimBools = CoopAnimationStates.ReadBools(anim)
        });
        CoopNetworkManager.SendPacket(CoopLobbyManager.HostSteamId, packet, CoopNetworkManager.CHANNEL_INPUT, EP2PSend.k_EP2PSendUnreliableNoDelay);

        if (!activeLogged)
        {
            activeLogged = true;
            LogInfo($"[ClientMove] cliente: movimiento local activo para P{slot + 1} (el cliente manda su posicion)");
        }
    }

    private const float MaxClientCorrectionError = 50f;  // larger errors are only accepted for Teleport / LevelChange
    private readonly OncePerScene discardLog = new OncePerScene();

    /// <summary>Client: why a host correction must be ignored (null = usable). Rejects NaN and (0,0) targets always.</summary>
    private static string CorrectionDiscardReason(ClientCorrectionData d, float dist)
    {
        if (float.IsNaN(d.X) || float.IsInfinity(d.X) || float.IsNaN(d.Y) || float.IsInfinity(d.Y)) return "destino NaN";
        if (Mathf.Abs(d.X) < OriginEpsilon && Mathf.Abs(d.Y) < OriginEpsilon) return "destino (0,0)";
        bool snapReason = d.Reason == ClientCorrectionReason.Teleport || d.Reason == ClientCorrectionReason.LevelChange;
        if (!snapReason && dist > MaxClientCorrectionError) return $"error {dist:F1} mayor que {MaxClientCorrectionError:F0}";
        return null;
    }

    private void ApplyCorrection(Penitent local, ClientCorrectionData d)
    {
        Vector3 cur = local.transform.position;
        Vector3 target = new Vector3(d.X, d.Y, cur.z);
        float dist = Vector2.Distance(new Vector2(cur.x, cur.y), new Vector2(d.X, d.Y));
        string discard = CorrectionDiscardReason(d, dist);
        if (discard != null)
        {
            if (discardLog.First(d.Reason))
                LogInfo($"[ClientMove] cliente: correccion descartada ('{ClientCorrectionReason.Name(d.Reason)}' en '{CurrentScene()}': {discard})");
            return;
        }
        if (clientCorrectionLog.First(d.Reason))
        {
            LogInfo($"[ClientMove] cliente: correccion del anfitrion '{ClientCorrectionReason.Name(d.Reason)}' en '{CurrentScene()}' -> ({d.X:F1}, {d.Y:F1}) error={dist:F2}");
        }
        // Teleports and level changes always snap; small errors are blended, larger ones snap.
        bool snap = d.Reason == ClientCorrectionReason.Teleport || d.Reason == ClientCorrectionReason.LevelChange;
        if (!snap && dist < CorrectionSnapDistance)
        {
            blending = true;
            blendTarget = target;
            blendUntil = Time.unscaledTime + CorrectionBlendSeconds;
        }
        else
        {
            blending = false;
            PlaceLocal(local, target, zeroVelocity: true);
        }
    }

    private void StepBlend(Penitent local, float now)
    {
        Vector3 cur = local.transform.position;
        float remaining = Mathf.Max(blendUntil - now, Time.unscaledDeltaTime);
        float k = Mathf.Clamp01(Time.unscaledDeltaTime / remaining);
        Vector3 next = Vector3.Lerp(cur, blendTarget, k);
        local.transform.position = new Vector3(next.x, next.y, cur.z);
        if (now >= blendUntil) blending = false;
    }

    private static void PlaceLocal(Penitent local, Vector3 target, bool zeroVelocity)
    {
        Vector3 cur = local.transform.position;
        local.transform.position = new Vector3(target.x, target.y, cur.z);
        PlatformCharacterController ctrl = local.PlatformCharacterController;
        if (ctrl == null) return;
        if (zeroVelocity && ctrl.PlatformCharacterPhysics != null)
        {
            ctrl.PlatformCharacterPhysics.HSpeed = 0f;
            ctrl.PlatformCharacterPhysics.VSpeed = 0f;
        }
        ctrl.ResetPreviousPosition();
    }

    /// <summary>Name label + chosen skin on the local Penitent, so it looks like its puppet did.</summary>
    private void ApplyLocalCosmetics(Penitent local, int slot)
    {
        if (slot < 0 || slot >= 4) return;
        var cfg = CoopGameConfig.Slots[slot];
        var pal = CoopGameConfig.Palette[Mathf.Clamp(cfg.ColorIndex, 0, CoopGameConfig.Palette.Length - 1)];
        string labelText = string.IsNullOrEmpty(cfg.Name) ? ("P" + (slot + 1)) : cfg.Name;
        CoopLocal.UpdateNameLabel(local.transform, labelText, pal.Color, outlineColor: (Color)pal.Outline);

        string skin = cfg.SkinId ?? "";
        if (skin.Length == 0 || Core.ColorPaletteManager == null) return;
        ColorPaletteSwapper swapper = local.GetComponentInChildren<ColorPaletteSwapper>();
        if (swapper == null) return;
        Sprite palette = Core.ColorPaletteManager.GetColorPaletteById(skin);
        SpriteRenderer sr = swapper.GetComponent<SpriteRenderer>();
        if (palette == null || palette.texture == null || sr == null) return;
        if (skin == appliedSkin && sr.sharedMaterial != null && sr.sharedMaterial.GetTexture("_PaletteTex") == palette.texture) return;
        ColorPaletteSwapper_ForcePlayer2TrueApostasy_Patch.ApplySkinToSwapper(swapper, skin);
        appliedSkin = skin;
    }

    /// <summary>
    /// Client: HitEvent for the main player. Visual-only feedback on the local Penitent: the hurt animation the game plays
    /// (AnimatorInyector.PlayerGetDamage only fires the Hurt trigger). No mod-made push, HP is never touched here.
    /// </summary>
    internal static void PlayLocalHurt(int dirX)
    {
        if (_instance == null) return;
        Penitent local = Core.Logic != null ? Core.Logic.Penitent : null;
        if (local == null || local.Status == null || local.Status.Dead || _instance.deadHeld) return;
        float now = Time.unscaledTime;
        if (now - _instance.lastHurt < HurtCooldown) return;
        _instance.lastHurt = now;
        try
        {
            if (local.AnimatorInyector != null)
            {
                local.AnimatorInyector.PlayerGetDamage(DamageArea.DamageType.Normal);
                _instance.throwClearAt = now + ThrowClearDelay;
            }
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "CoopClientMovement.PlayLocalHurt.anim");
        }
    }

    // ------------------------------------------------------------------ own death (visual only)

    private const string DeadBlockerName = "COOP_DEAD";
    private static readonly int DeathStateHash = Animator.StringToHash("Death");
    private static readonly int IdleStateHash = Animator.StringToHash("Idle");
    private static bool hostSaysDead;
    private bool deadHeld;
    private bool deadBlockerOn;
    private bool deadReachedEnd;
    private readonly OncePerScene deathLog = new OncePerScene();

    /// <summary>
    /// Client: the host reports this PC's main slot as dead / alive (WorldState IsDead). The host owns HP and death: the
    /// local Penitent never gets Status.Dead (Penitent.OnUpdate would raise game over / respawn / guilt), it only plays the
    /// vanilla Death animator state with input blocked until the host revives it.
    /// </summary>
    internal static void ClientSetOwnDead(bool dead)
    {
        hostSaysDead = dead;
        if (dead) ReleaseLocalFall();
    }

    private void SetDeadBlocker(bool on)
    {
        if (on == deadBlockerOn) return;
        try { Core.Input.SetBlocker(DeadBlockerName, blocking: on); deadBlockerOn = on; }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopClientMovement.DeadInput"); }
    }

    private void ReleaseDeadHold()
    {
        deadHeld = false;
        deadReachedEnd = false;
        SetDeadBlocker(false);
    }

    private void UpdateDeadHold(Penitent local, float now)
    {
        try
        {
            Animator anim = local.Animator;
            if (hostSaysDead && !deadHeld)
            {
                deadHeld = true;
                deadReachedEnd = false;
                blending = false;
                SetDeadBlocker(true);
                PlatformCharacterController ctrl = local.PlatformCharacterController;
                if (ctrl != null && ctrl.PlatformCharacterPhysics != null) ctrl.PlatformCharacterPhysics.HSpeed = 0f;
                if (anim != null && anim.HasState(0, DeathStateHash)) anim.Play(DeathStateHash, 0, 0f);
                if (deathLog.First(1)) LogInfo($"[ClientMove] cliente: el anfitrion reporta P{CoopNetworkManager.LocalAssignedSlot + 1} muerto, animacion de muerte local en '{CurrentScene()}'");
            }
            else if (!hostSaysDead && deadHeld)
            {
                ReleaseDeadHold();
                if (anim != null && anim.HasState(0, IdleStateHash)) anim.Play(IdleStateHash, 0, 0f);
                CoopClientWorldSync.PlayerPuppet puppet = CoopClientWorldSync.Instance != null
                    ? CoopClientWorldSync.Instance.TryGetPuppet(CoopNetworkManager.LocalAssignedSlot) : null;
                if (puppet != null && now - puppet.RawPosTime <= AlignMaxStateAge)
                {
                    puppet.Interp.Reset();
                    puppet.Interp.Add(now, puppet.RawPos.x, puppet.RawPos.y);
                    PlaceLocal(local, new Vector3(puppet.RawPos.x, puppet.RawPos.y, local.transform.position.z), zeroVelocity: true);
                }
                LogInfo($"[ClientMove] cliente: P{CoopNetworkManager.LocalAssignedSlot + 1} revivido por el anfitrion, de pie");
            }
            else if (deadHeld && anim != null)
            {
                // Keep the body down: nothing else may pull the animator out of Death (IS_DEAD is host-side state).
                AnimatorStateInfo st = anim.GetCurrentAnimatorStateInfo(0);
                if (st.shortNameHash == DeathStateHash)
                {
                    if (st.normalizedTime >= 0.95f) deadReachedEnd = true;
                }
                else if (!anim.IsInTransition(0) && anim.HasState(0, DeathStateHash))
                {
                    anim.Play(DeathStateHash, 0, deadReachedEnd ? 1f : 0f);
                }
            }
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "CoopClientMovement.DeadHold");
        }
    }

    private static readonly int ThrowHash = Animator.StringToHash("THROW");

    private static void ClearThrowBool(Penitent local)
    {
        try
        {
            if (local.Animator != null && !local.Status.Dead) local.Animator.SetBool(ThrowHash, false);
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "CoopClientMovement.ClearThrow");
        }
    }

    // =================================================================== HOST

    private const float HostInterpDelay = 0.05f;
    private const float StaleReportSeconds = 0.5f;
    /// <summary>No report of any kind for HostInterpDelay + this long means the feed is starved: corrections are held.</summary>
    private const float StarveHoldSeconds = 0.1f;
    private const float MaxSpeed = 25f;            // units per second
    private const float MinSpeedCheckStep = 2f;    // movement shorter than this per frame is never "too fast"
    private const float SafetyNetDistance = 8f;     // Divergence / Speed corrections only beyond this error (safety net)
    private const float DivergeSeconds = 0.5f;
    private const float AuthCorrectionDistance = 0.75f; // Teleport in a host-owned state: correct only if the client is further than this
    private const float AuthCorrectionMinError = 1.5f;  // Dead/Hurt/Blocked in a host-owned state: smaller errors are blended by the client
    private const float AuthCorrectionRateSeconds = 1f; // Dead/Hurt/Blocked: at most one correction per reason per this many seconds
    private const float AuthCorrectionInterval = 0.25f;
    private const float ResumeCorrectionDistance = 1.5f; // Resume: only correct when the client is further than this
    private const float AcceptAfterCorrection = 0.25f;
    private const float AcceptAfterLevelChange = 2f;
    private const float OriginEpsilon = 0.01f;       // a host copy this close to (0,0) is an unset position, never a real one
    private const float FreshInstanceSeconds = 1f;   // no correction built from a guest Penitent instance younger than this

    private sealed class HostSlotState
    {
        public int PenId;                 // instance id of the guest Penitent the state belongs to (0 = none yet)
        public float PenSince = -1f;      // when that instance was first seen by the host
        public readonly OncePerScene InvalidLog = new OncePerScene();
        public readonly SnapshotInterpolator Interp = new SnapshotInterpolator();
        public bool StarvedLastFrame; // NetDiag: counts one underrun per starvation episode
        public readonly SequenceFilter Seq = new SequenceFilter();
        public readonly OncePerScene CorrectionLog = new OncePerScene();
        public bool Has;            // interpolator holds fresh reports
        public bool HaveLast;       // lastX/lastY are valid (kept even while the host owns the state)
        public float LastRecvTime;
        public float LastPacketTime = -1f; // any report (accepted or rejected) arrived at this time
        public float LastX, LastY, LastVx, LastVy;
        public bool LastFacingRight = true;
        public ClientOwnFlags LastFlags;
        public int LastAnimHash;
        public byte LastAnimNorm;
        public ulong LastBools;
        public bool AnimOverriding;      // the guest shows the client's traversal animation (directional input ignored)
        public float AnimMismatchSince = -1f;
        public readonly OncePerScene AnimLog = new OncePerScene();
        public float RejectSince = -1f;
        public float DivergedFor;
        public float AcceptAfter;
        public bool WasAuth;
        public byte AuthReason;
        public float NextAuthSend;
        public readonly float[] NextCorrectionAt = new float[9]; // indexed by ClientCorrectionReason (1..8); 0 = may send
        public bool Tracking;
        public bool ActiveLogged;
        public bool GravityZeroed;
        public float SavedGravityScale = 3f;
    }

    private static void SetHostGravitySuppressed(HostSlotState st, Penitent pen, bool suppressed)
    {
        if (st == null || st.GravityZeroed == suppressed) return;
        PlatformCharacterController ctrl = pen != null ? pen.PlatformCharacterController : null;
        if (ctrl == null || ctrl.PlatformCharacterPhysics == null)
        {
            if (!suppressed) st.GravityZeroed = false;
            return;
        }
        if (suppressed)
        {
            float current = ctrl.PlatformCharacterPhysics.GravityScale;
            st.SavedGravityScale = current > 0.01f ? current : 3f;
            ctrl.PlatformCharacterPhysics.GravityScale = 0f;
            st.GravityZeroed = true;
        }
        else
        {
            ctrl.PlatformCharacterPhysics.GravityScale = st.SavedGravityScale > 0.01f ? st.SavedGravityScale : 3f;
            st.GravityZeroed = false;
        }
    }

    private static readonly HostSlotState[] hostStates = new HostSlotState[CoopPlayerRegistry.MaxPlayers];

    private static HostSlotState StateOf(int slot)
    {
        if (slot < 0 || slot >= hostStates.Length) return null;
        if (hostStates[slot] == null) hostStates[slot] = new HostSlotState();
        return hostStates[slot];
    }

    /// <summary>Host: forgets everything about a slot (new handshake, disconnect).</summary>
    internal static void HostResetSlot(int slot)
    {
        if (slot >= 0 && slot < hostStates.Length)
        {
            if (hostStates[slot] != null && hostStates[slot].GravityZeroed)
                SetHostGravitySuppressed(hostStates[slot], CoopPlayerRegistry.GetPenitent(slot), false);
            hostStates[slot] = null;
        }
        if (slot >= 0 && slot < fixupLogged.Length) fixupLogged[slot] = false;
        CoopNetworkManager.SetGuestMovementSuppressed(slot, false);
    }

    /// <summary>Host: a validated ClientOwnState of a slot whose client enabled client-side movement.</summary>
    internal static void HostReceive(int slot, ClientOwnStateData d)
    {
        HostSlotState st = StateOf(slot);
        if (st == null || !st.Seq.Accept(d.Sequence)) return;
        float now = Time.unscaledTime;

        // Always remember where the client says it is (used to decide corrections), even in a host-owned state.
        float prevX = st.LastX, prevY = st.LastY;
        bool hadLast = st.HaveLast;
        st.HaveLast = true;
        st.LastPacketTime = now;
        st.LastX = d.PosX; st.LastY = d.PosY; st.LastVx = d.VelX; st.LastVy = d.VelY;
        st.LastFacingRight = d.FacingRight; st.LastFlags = d.Flags;
        st.LastAnimHash = d.AnimFullHash; st.LastAnimNorm = d.AnimNormTime; st.LastBools = d.AnimBools;

        if (st.WasAuth || now < st.AcceptAfter) return; // reports from before a correction / during a host-owned state

        if (st.Has && hadLast)
        {
            // Packets can arrive bunched by network jitter: never measure over less than one send interval.
            float dt = Mathf.Max(now - st.LastRecvTime, 1f / 30f);
            float dist = Vector2.Distance(new Vector2(prevX, prevY), new Vector2(d.PosX, d.PosY));
            if (dt > 0.0001f && dist > MinSpeedCheckStep && dist / dt > MaxSpeed)
            {
                if (st.RejectSince < 0f) st.RejectSince = now; // impossible speed: not applied; see HostTick
                return;
            }
        }
        st.RejectSince = -1f;
        st.Has = true;
        st.LastRecvTime = now;
        st.Interp.Add(now, d.PosX, d.PosY, d.VelX, d.VelY);
    }

    /// <summary>Why the host owns the state of this guest right now (0 = it does not): see ClientCorrectionReason.</summary>
    private static byte AuthoritativeReason(Penitent pen, int slot)
    {
        if (InsideLevelChange()) return ClientCorrectionReason.LevelChange;
        if (pen.Status.Dead || Player2DeathState.IsPendingRevive(slot) || PlayerDeathFixShared.IsRespawningAllPlayers) return ClientCorrectionReason.Dead;
        if (PrieDieuCoopSync.IsKneeling) return ClientCorrectionReason.Teleport;
        if (pen.Status.IsHurt) return ClientCorrectionReason.Hurt;
        // Per-player blocks (own dash/parry/ladder lock) are NOT host-owned: the client's simulation drives them.
        if (pen.IsOnExecution) return ClientCorrectionReason.Blocked;
        Framework.Managers.InputManager input = Core.Input;
        if (input != null && (input.HasBlocker("CUTSCENE") || input.HasBlocker("DIALOG"))) return ClientCorrectionReason.Blocked;
        return 0;
    }

    // ---- reported animation (client-owned slots) ----

    private static readonly ulong TraversalMask = BoolMask("FALLING", "IS_CLIMBING_LADDER", "IS_GRABBING_LADDER", "LADDER_SLIDING",
        "IS_GRABBING_CLIFF_LEDE", "STICK_ON_WALL", "DASHING", "IS_JUMPING_OFF");
    private static readonly ulong ProtectedMask = BoolMask("ATTACKING", "AIR_ATTACKING", "CROUCH_ATTACKING", "IS_ATTACK_HOLD",
        "IS_ATTACK_CHARGED", "PARRY", "THROW", "VERTICAL_ATTACK", "IS_HURT", "IS_DEAD");
    private static readonly ulong GroundedMask = BoolMask("GROUNDED");
    private const float AnimReplayInterval = 0.1f;
    private const float WindowLogSeconds = 10f;
    private static int windowAnimPlays;
    private static int windowAnimBroadcasts;
    private static int windowFixupsSkipped;
    private static readonly int[] windowCorrections = new int[9];   // indexed by ClientCorrectionReason (1..8)
    private static readonly bool[] fixupLogged = new bool[4];       // per slot, reset with the handshake
    private static float nextWindowLog;

    private static ulong BoolMask(params string[] names)
    {
        ulong m = 0;
        for (int i = 0; i < names.Length; i++)
        {
            int idx = Array.IndexOf(CoopAnimationStates.SyncedBools, names[i]);
            if (idx >= 0) m |= 1UL << idx;
        }
        return m;
    }

    /// <summary>
    /// Locomotion / traversal reported by the client (fall, jump, dash, wall cling, ledge, ladder) that its host guest must
    /// show as reported. Attacks, parry, throw, hurt and death stay input / host driven (prayer and heal show no
    /// traversal bool and are never airborne, so they stay host driven too).
    /// </summary>
    private static bool IsTraversal(ulong bools)
    {
        if ((bools & ProtectedMask) != 0) return false;
        return (bools & TraversalMask) != 0 || (bools & GroundedMask) == 0;
    }

    /// <summary>Host: the animation the client of <paramref name="slot"/> currently shows (fresh report, not a host-owned state).</summary>
    internal static bool TryGetReportedAnim(int slot, out int hash, out byte norm, out ulong bools, out bool facingRight)
    {
        hash = 0; norm = 0; bools = 0; facingRight = true;
        HostSlotState st = slot >= 0 && slot < hostStates.Length ? hostStates[slot] : null;
        if (st == null || !st.HaveLast || st.WasAuth || st.LastAnimHash == 0) return false;
        if (Time.unscaledTime - st.LastPacketTime > StaleReportSeconds) return false;
        hash = st.LastAnimHash; norm = st.LastAnimNorm; bools = st.LastBools; facingRight = st.LastFacingRight;
        windowAnimBroadcasts++;
        return true;
    }

    private static void ClearAnimOverride(int slot, HostSlotState st)
    {
        st.AnimOverriding = false;
        st.AnimMismatchSince = -1f;
        CoopNetworkManager.SetGuestMovementSuppressed(slot, false);
    }

    /// <summary>Host: shows the client's traversal animation on its guest Penitent (Animator.Play only when it differs for a while).</summary>
    private static void ApplyReportedAnimation(int slot, HostSlotState st, Penitent pen, float now)
    {
        Animator a = pen.Animator;
        bool fresh = st.LastAnimHash != 0 && now - st.LastPacketTime <= StaleReportSeconds;
        if (a == null || !a.isActiveAndEnabled || !fresh || !IsTraversal(st.LastBools))
        {
            if (st.AnimOverriding) ClearAnimOverride(slot, st);
            return;
        }
        if (!st.AnimOverriding)
        {
            st.AnimOverriding = true;
            st.AnimMismatchSince = -1f;
            CoopNetworkManager.SetGuestMovementSuppressed(slot, true);
        }
        int hash = st.LastAnimHash;
        bool matches = a.GetCurrentAnimatorStateInfo(0).fullPathHash == hash
            || (a.IsInTransition(0) && a.GetNextAnimatorStateInfo(0).fullPathHash == hash);
        if (matches) { st.AnimMismatchSince = -1f; return; }
        if (st.AnimMismatchSince < 0f) { st.AnimMismatchSince = now; return; }
        if (now - st.AnimMismatchSince < AnimReplayInterval || !a.HasState(0, hash)) return;
        a.Play(hash, 0, st.LastAnimNorm / 255f);
        st.AnimMismatchSince = now;
        windowAnimPlays++;
        if (st.AnimLog.First(1)) LogInfo($"[ClientMove] host: animacion del cliente aplicada a P{slot + 1}");
    }

    private void HostTick()
    {
        if (Time.unscaledTime >= nextWindowLog)
        {
            if (nextWindowLog > 0f && (windowAnimPlays > 0 || windowAnimBroadcasts > 0 || windowFixupsSkipped > 0 || HasCorrections()))
                LogInfo($"[ClientMove] host ventana {WindowLogSeconds:F0}s: animOverrides={windowAnimPlays} animBroadcasts={windowAnimBroadcasts} " +
                        $"fixupsSkipped={windowFixupsSkipped} corrections={CorrectionsText()}");
            windowAnimPlays = 0;
            windowAnimBroadcasts = 0;
            windowFixupsSkipped = 0;
            Array.Clear(windowCorrections, 0, windowCorrections.Length);
            nextWindowLog = Time.unscaledTime + WindowLogSeconds;
        }
        for (int slot = 1; slot < CoopPlayerRegistry.MaxPlayers; slot++)
        {
            if (!CoopNetworkManager.IsClientMoveSlot(slot)) continue;
            HostSlotState st = StateOf(slot);
            Penitent pen = CoopPlayerRegistry.GetPenitent(slot);
            if (st == null || pen == null || pen.Status == null)
            {
                if (st != null)
                {
                    st.Has = false; st.Tracking = false; st.Interp.Reset();
                    if (st.AnimOverriding) ClearAnimOverride(slot, st);
                }
                continue;
            }
            try
            {
                HostTickSlot(slot, st, pen);
                if (!st.Tracking && st.AnimOverriding) ClearAnimOverride(slot, st);
                if (!st.Tracking && st.GravityZeroed) SetHostGravitySuppressed(st, pen, false);
            }
            catch (Exception e) { SwallowedExceptions.Report(e, "CoopClientMovement.HostTickSlot"); }
        }
    }

    private void HostTickSlot(int slot, HostSlotState st, Penitent pen)
    {
        float now = Time.unscaledTime;
        Vector3 cur = pen.transform.position;

        // A new guest Penitent instance (respawn, recreation after death) starts at an unset position: restart its track.
        int penId = pen.GetInstanceID();
        if (penId != st.PenId)
        {
            st.PenId = penId;
            st.PenSince = now;
            st.Interp.Reset();
            st.Has = false;
            st.Tracking = false;
            st.DivergedFor = 0f;
            st.RejectSince = -1f;
            st.GravityZeroed = false;
        }

        byte reason = AuthoritativeReason(pen, slot);

        if (reason != 0)
        {
            // The host owns this state: drop the reports, and pull the client to the host copy if it is elsewhere.
            SetHostGravitySuppressed(st, pen, false);
            st.Interp.Reset();
            st.Has = false;
            st.Tracking = false;
            if (reason != ClientCorrectionReason.LevelChange && now >= st.NextAuthSend)
            {
                // Teleport is always corrected beyond AuthCorrectionDistance. Dead/Hurt/Blocked need a larger error and are
                // rate-limited per reason, because the client blends small errors itself.
                bool teleport = reason == ClientCorrectionReason.Teleport;
                float limit = teleport ? AuthCorrectionDistance : AuthCorrectionMinError;
                bool far = !st.HaveLast || Vector2.Distance(new Vector2(st.LastX, st.LastY), new Vector2(cur.x, cur.y)) > limit;
                if (!st.WasAuth || far)
                {
                    // On entry the client is only corrected when it is not already where the host copy is.
                    if (far && (teleport || now >= st.NextCorrectionAt[reason]))
                    {
                        HostSendCorrection(pen, slot, st, cur, reason);
                        if (!teleport) st.NextCorrectionAt[reason] = now + AuthCorrectionRateSeconds;
                    }
                    st.NextAuthSend = now + AuthCorrectionInterval;
                }
            }
            st.WasAuth = true;
            st.AuthReason = reason;
            return;
        }

        if (st.WasAuth)
        {
            // The host-owned state ended: continue from the host copy.
            st.WasAuth = false;
            st.Has = false;
            st.Tracking = false;
            st.Interp.Reset();
            if (st.AuthReason == ClientCorrectionReason.LevelChange)
            {
                st.HaveLast = false;
                st.AcceptAfter = now + AcceptAfterLevelChange; // the client re-aligns itself after loading
            }
            else
            {
                if (!st.HaveLast || Vector2.Distance(new Vector2(st.LastX, st.LastY), new Vector2(cur.x, cur.y)) > ResumeCorrectionDistance)
                {
                    HostSendCorrection(pen, slot, st, cur, ClientCorrectionReason.Resume);
                }
                st.AcceptAfter = now + AcceptAfterCorrection;
            }
            return;
        }

        if (now < st.AcceptAfter) return;

        // Silent or not started: the host's own simulation from the remote input drives the guest, as without the feature.
        if (!st.Has || now - st.LastRecvTime > StaleReportSeconds)
        {
            st.Tracking = false;
            st.DivergedFor = 0f;
            return;
        }

        // Starved feed: no report of any kind for the move delay + StarveHoldSeconds. Hold every correction until fresh reports.
        bool noReports = now - st.LastPacketTime > HostInterpDelay + StarveHoldSeconds;
        // The interpolator is starved when its newest snapshot lags the render time. Rejected (impossible speed) reports
        // never reach it, so only divergence is gated on it; the speed timer keeps running on fresh reports.
        bool starved = noReports || st.Interp.IsStarved(now - HostInterpDelay, CoopNetDiag.PlayerStarveGap);
        if (starved && !st.StarvedLastFrame) CoopNetDiag.OnPlayerUnderrun();
        st.StarvedLastFrame = starved;
        if (noReports)
        {
            st.DivergedFor = 0f;
            if (st.RejectSince >= 0f) st.RejectSince = now; // the speed timer restarts once reports flow again
            return;
        }

        // Sustained impossible speed: the client is not where it says (or lagged hard): put it back.
        if (st.RejectSince >= 0f && now - st.RejectSince > DivergeSeconds)
        {
            // Safety net only: a rejected burst of reports is corrected only when the client is really far from its last report.
            float speedError = Vector2.Distance(new Vector2(cur.x, cur.y), new Vector2(st.LastX, st.LastY));
            if (speedError > SafetyNetDistance) HostSendCorrection(pen, slot, st, cur, ClientCorrectionReason.Speed);
            ResetTracking(st, now);
            return;
        }

        if (starved && st.Interp.Count > 0)
        {
            st.DivergedFor = 0f; // divergence is not judged on a lagging buffer
            return;
        }

        float x, y;
        if (!st.Interp.Sample(now - HostInterpDelay, out x, out y)) return;

        float dt = Time.unscaledDeltaTime;
        float dist = Vector2.Distance(new Vector2(cur.x, cur.y), new Vector2(x, y));
        bool tooFar = dist > SafetyNetDistance;
        bool tooFast = false; // speed is validated per report on receive; per-frame catch-up is not a speed violation
        if (tooFar || tooFast)
        {
            st.DivergedFor += dt;
            if (st.DivergedFor > DivergeSeconds)
            {
                HostSendCorrection(pen, slot, st, cur, tooFar ? ClientCorrectionReason.Divergence : ClientCorrectionReason.Speed);
                ResetTracking(st, now);
            }
            return; // hold the host copy meanwhile
        }
        st.DivergedFor = 0f;

        // Follow the client: position, vertical speed (no fake fall / landing on the host), facing.
        pen.transform.position = new Vector3(x, y, cur.z);
        PlatformCharacterController ctrl = pen.PlatformCharacterController;
        if (ctrl != null)
        {
            if (ctrl.PlatformCharacterPhysics != null)
            {
                ctrl.PlatformCharacterPhysics.VSpeed = st.LastVy;
                ctrl.PlatformCharacterPhysics.HSpeed = st.LastVx;
            }
            if (!st.Tracking || dist > MinSpeedCheckStep) ctrl.ResetPreviousPosition();
        }
        EntityOrientation wanted = st.LastFacingRight ? EntityOrientation.Right : EntityOrientation.Left;
        if (pen.GetOrientation() != wanted) pen.SetOrientation(wanted);
        st.Tracking = true;
        SetHostGravitySuppressed(st, pen, true);
        ApplyReportedAnimation(slot, st, pen, now);

        if (!st.ActiveLogged)
        {
            st.ActiveLogged = true;
            LogInfo($"[ClientMove] anfitrion: siguiendo la posicion del cliente para P{slot + 1}");
        }
    }

    private static void ResetTracking(HostSlotState st, float now)
    {
        st.Interp.Reset();
        st.Has = false;
        st.Tracking = false;
        st.DivergedFor = 0f;
        st.RejectSince = -1f;
        st.AcceptAfter = now + AcceptAfterCorrection;
    }

    private static bool HasCorrections()
    {
        for (int i = 1; i < windowCorrections.Length; i++) if (windowCorrections[i] > 0) return true;
        return false;
    }

    private static string CorrectionsText()
    {
        var parts = new List<string>();
        for (int i = 1; i < windowCorrections.Length; i++)
            if (windowCorrections[i] > 0) parts.Add($"{ClientCorrectionReason.Name((byte)i)}={windowCorrections[i]}");
        return parts.Count > 0 ? string.Join(",", parts.ToArray()) : "none";
    }

    /// <summary>Host: whether the guest copy <paramref name="pos"/> may be used as a correction target right now.</summary>
    private static bool HostCopyValid(Penitent pen, int slot, HostSlotState st, Vector3 pos, byte reason, float now)
    {
        string why = null;
        if (pen == null || pen.gameObject == null || !pen.gameObject.activeInHierarchy) why = "guest inactivo";
        else if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y)) why = "posicion NaN";
        else if (Mathf.Abs(pos.x) < OriginEpsilon && Mathf.Abs(pos.y) < OriginEpsilon) why = "posicion (0,0)";
        else if (st.PenSince < 0f || now - st.PenSince < FreshInstanceSeconds) why = "guest recien (re)spawneado";
        else if (PlayerDeathFixShared.IsRespawningAllPlayers || InsideLevelChange()) why = "reaparicion o cambio de nivel";
        else if (reason != ClientCorrectionReason.Dead && pen.Status != null && pen.Status.Dead) why = "guest muerto";
        if (why == null) return true;
        if (st.InvalidLog.First(reason))
            LogInfo($"[ClientMove] anfitrion: correccion '{ClientCorrectionReason.Name(reason)}' omitida para P{slot + 1} ({why})");
        return false;
    }

    private static void HostSendCorrection(Penitent pen, int slot, HostSlotState st, Vector3 pos, byte reason)
    {
        if (!HostCopyValid(pen, slot, st, pos, reason, Time.unscaledTime)) return;
        CoopNetworkManager.SendClientCorrection(slot, new ClientCorrectionData { Slot = (byte)slot, X = pos.x, Y = pos.y, Reason = reason });
        if (reason < windowCorrections.Length) windowCorrections[reason]++;
        if (st.CorrectionLog.First(reason))
        {
            LogInfo($"[ClientMove] anfitrion: correccion '{ClientCorrectionReason.Name(reason)}' enviada a P{slot + 1} en '{CurrentScene()}' -> ({pos.x:F1}, {pos.y:F1})");
        }
    }
}
