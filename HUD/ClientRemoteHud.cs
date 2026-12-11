using System;
using Gameplay.GameControllers.Penitent;
using UnityEngine;

namespace Blasphemous.CoopLocal;

/// <summary>
/// Where the numbers behind a player's HUD come from. On the online client a remote player has no live Penitent
/// (no guest is spawned), so HP, fervour, tears and flasks come from the host's WorldState (MultiPlayer.ClientVitals).
/// Host and local play keep reading the live Penitent of the slot, exactly as before.
/// </summary>
internal static class RemoteHudSource
{
    internal static bool UsesHostVitals => MultiPlayer.CoopNetworkManager.IsOnlineClient;

    /// <summary>True for the clone roots this mod instantiates (they must never be mistaken for the vanilla P1 bars).</summary>
    internal static bool IsCloneRoot(Transform t)
    {
        for (Transform c = t; c != null; c = c.parent)
        {
            if (c.name.StartsWith("PlayerHealth_P", StringComparison.Ordinal)
                || c.name.StartsWith("PlayerFervour_P", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Life of a slot: current and maximum. False when there is no data yet.</summary>
    internal static bool TryLife(int slot, out float current, out float max)
    {
        current = 0f;
        max = 0f;
        if (UsesHostVitals)
        {
            if (!MultiPlayer.ClientVitals.TryGet(slot, out MultiPlayer.ClientVitals.Entry e) || e.MaxHp <= 0f) return false;
            current = e.Hp;
            max = e.MaxHp;
            return true;
        }
        Penitent p = CoopPlayerRegistry.GetPenitent(slot);
        if (p == null || p.Stats == null || p.Stats.Life == null) return false;
        current = p.Stats.Life.Current;
        max = p.Stats.Life.Final;
        return true;
    }

    /// <summary>
    /// Fervour of a slot. The host does not sync the max without the prayer factor, so on the client both maxima are
    /// the synced max (the factor is 1 for remote players in practice).
    /// </summary>
    internal static bool TryFervour(int slot, out float current, out float maxWithoutFactor, out float maxWithFactor)
    {
        current = 0f;
        maxWithoutFactor = 0f;
        maxWithFactor = 0f;
        if (UsesHostVitals)
        {
            if (!MultiPlayer.ClientVitals.TryGet(slot, out MultiPlayer.ClientVitals.Entry e) || e.MaxFervour <= 0f) return false;
            current = e.Fervour;
            maxWithoutFactor = e.MaxFervour;
            maxWithFactor = e.MaxFervour;
            return true;
        }
        Penitent p = CoopPlayerRegistry.GetPenitent(slot);
        if (p == null || p.Stats == null || p.Stats.Fervour == null) return false;
        current = p.Stats.Fervour.Current;
        maxWithoutFactor = p.Stats.Fervour.CurrentMaxWithoutFactor;
        maxWithFactor = p.Stats.Fervour.CurrentMax;
        return true;
    }
}

/// <summary>
/// Online client: builds the HUD of every remote player (the host and the other players of the session) with the same
/// clones, sprites and placements the host uses for its P2-P4 guests. The local player keeps the vanilla P1 HUD.
/// Placement: CoopHealthBars.PlacementIndexFor ranks the remote players 1, 2, 3 in slot order.
/// </summary>
internal static class ClientRemoteHud
{
    private const float RetryInterval = 0.5f;
    private static float nextAttempt;

    /// <summary>Creates whatever is missing for every remote slot that already has vitals. Throttled; cheap otherwise.</summary>
    internal static void EnsureBars(Penitent local)
    {
        if (!MultiPlayer.CoopNetworkManager.IsOnlineClient || local == null) return;
        if (Time.unscaledTime < nextAttempt) return;
        nextAttempt = Time.unscaledTime + RetryInterval;

        bool built = false;
        for (int slot = 0; slot < 4; slot++)
        {
            if (CoopHealthBars.IsLocalSlot(slot)) continue;
            if (!MultiPlayer.ClientVitals.TryGet(slot, out MultiPlayer.ClientVitals.Entry _)) continue;
            if (IsBuilt(slot)) continue;
            Build(slot, local);
            built = true;
        }

        // New widgets start transparent (HudFade.PrepareHidden); the same controller that reveals the host's guest HUD reveals these.
        if (built) Player2HudFadeSync.ApplyCurrentFadeState();
    }

    /// <summary>Destroys every remote-player widget (scene change or leaving the session).</summary>
    internal static void DestroyAll()
    {
        for (int slot = 0; slot < 4; slot++)
        {
            CoopHealthBars.DestroySlot(slot);
            CoopFervourBars.DestroySlot(slot);
            CoopPurgeHUD.DestroySlot(slot);
        }
        Player2PurgePoints.DestroyWidgets();
        Player2PurgePoints.DataSlot = 1;
        nextAttempt = 0f;
    }

    private static void Build(int slot, Penitent local)
    {
        CoopHealthBars.EnsureCreated(slot, local);
        CoopFervourBars.EnsureCreated(slot, local);

        int placement = CoopHealthBars.PlacementIndexFor(slot);
        if (CoopGameConfig.IsHudLayout3Plus)
        {
            CoopPurgeHUD.EnsureClientSlot(slot, placement);
        }
        else if (placement == 1)
        {
            // 2P: the single remote player takes the same tears widget P2 uses on the host.
            Player2PurgePoints.DataSlot = slot;
            Player2PurgePoints.EnsureCreated(local);
        }
    }

    private static bool IsBuilt(int slot)
    {
        if (CoopHealthBars.GetSlot(slot).InstanceRoot == null) return false;
        if (CoopFervourBars.GetSlot(slot).InstanceRoot == null) return false;
        if (CoopGameConfig.IsHudLayout3Plus)
        {
            PurgeSlotWidget widget = CoopPurgeHUD.GetSlot(slot);
            return widget != null && widget.Root != null;
        }
        return CoopHealthBars.PlacementIndexFor(slot) == 1
            && Player2PurgePoints.DataSlot == slot
            && Player2PurgePoints.CloneRect != null;
    }
}
