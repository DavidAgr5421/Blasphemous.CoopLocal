using System.Collections.Generic;
using Framework.FrameworkCore;
using Framework.Managers;
using Gameplay.GameControllers.Effects.Player.Healing;
using Gameplay.GameControllers.Effects.Player.Sparks;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Gameplay.GameControllers.Penitent.Abilities;
using Gameplay.GameControllers.Penitent.Attack;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Replicates remote player combat and prayer visuals (sword slash arcs, parry sparks/sound, heal aura, prayer cast flash)
/// from the host to online clients so non-local player puppets render full combat feedback.
/// </summary>
internal static class CoopPlayerVfxEvents
{
    private const float RateLimitSeconds = 0.04f;
    private static readonly float[] lastSentAt = new float[CoopPlayerRegistry.MaxPlayers * 8];
    private static readonly Dictionary<int, SwordAnimatorInyector> puppetSlashInyectors = new Dictionary<int, SwordAnimatorInyector>();
    private static readonly Dictionary<int, HealingAura> puppetHealAuras = new Dictionary<int, HealingAura>();

    internal static void Reset()
    {
        System.Array.Clear(lastSentAt, 0, lastSentAt.Length);
        puppetSlashInyectors.Clear();
        puppetHealAuras.Clear();
    }

    private static bool CanSend() => CoopNetworkManager.IsOnlineHost && CoopNetworkManager.ConnectedClientCount > 0;

    private static bool Allow(int slot, byte kind)
    {
        int key = slot * 8 + (kind & 7);
        if (key < 0 || key >= lastSentAt.Length) return false;
        float now = Time.unscaledTime;
        if (lastSentAt[key] > 0f && now >= lastSentAt[key] && now - lastSentAt[key] < RateLimitSeconds) return false;
        lastSentAt[key] = now;
        return true;
    }

    private static byte FlagsFor(Penitent pen)
    {
        bool facingRight = pen != null && pen.GetOrientation() == EntityOrientation.Right;
        return facingRight ? (byte)1 : (byte)0;
    }

    private static void Broadcast(Penitent pen, byte kind, int param = 0)
    {
        if (pen == null || !CanSend()) return;
        int slot = CoopPlayerRegistry.GetPlayerIndex(pen);
        if (slot < 0 || slot >= CoopPlayerRegistry.MaxPlayers) return;
        if (!Allow(slot, kind)) return;

        byte[] packet = PlayerVfxCodec.Serialize(new PlayerVfxEventData
        {
            Slot = (byte)slot,
            Kind = kind,
            Param = param,
            Flags = FlagsFor(pen)
        });
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
        {
            CoopNetworkManager.SendPacket(id, packet, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
    }

    // ------------------------------------------------------------------ host hooks

    [HarmonyPatch(typeof(SwordAnimatorInyector), nameof(SwordAnimatorInyector.SetSlashAnimation))]
    internal static class SwordAnimatorInyector_SetSlashAnimation_Vfx_Patch
    {
        private static void Postfix(SwordAnimatorInyector __instance, PenitentSword.SwordSlash slashType)
        {
            try
            {
                if (!CanSend() || __instance == null || !__instance.enabled) return;
                Penitent pen = __instance.OwnerEntity as Penitent ?? __instance.GetComponentInParent<Penitent>();
                if (pen == null) return;
                int packed = (((int)slashType.Type & 0xFF) << 16) | ((slashType.Level & 0xFF) << 8) | (slashType.Color & 0xFF);
                Broadcast(pen, PlayerVfxKind.SwordSlash, packed);
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.slash"); }
        }
    }

    [HarmonyPatch(typeof(PenitentSword), nameof(PenitentSword.SuccessParryChance))]
    internal static class PenitentSword_SuccessParryChance_Vfx_Patch
    {
        private static void Postfix(PenitentSword __instance, bool __result)
        {
            try
            {
                if (!__result || !CanSend() || __instance == null) return;
                Penitent pen = __instance.GetComponentInParent<Penitent>();
                Broadcast(pen, PlayerVfxKind.ParryClash);
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.parry"); }
        }
    }

    [HarmonyPatch(typeof(HealingAura), nameof(HealingAura.StartAura))]
    internal static class HealingAura_StartAura_Vfx_Patch
    {
        private static void Postfix(HealingAura __instance)
        {
            try
            {
                if (!CanSend() || __instance == null) return;
                Penitent pen = __instance.GetComponentInParent<Penitent>();
                Broadcast(pen, PlayerVfxKind.HealStart);
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.healStart"); }
        }
    }

    [HarmonyPatch(typeof(HealingAura), nameof(HealingAura.StopAura))]
    internal static class HealingAura_StopAura_Vfx_Patch
    {
        private static void Postfix(HealingAura __instance)
        {
            try
            {
                if (!CanSend() || __instance == null) return;
                Penitent pen = __instance.GetComponentInParent<Penitent>();
                Broadcast(pen, PlayerVfxKind.HealStop);
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.healStop"); }
        }
    }

    [HarmonyPatch(typeof(PrayerUse), "StartUsingPrayer")]
    internal static class PrayerUse_StartUsingPrayer_Vfx_Patch
    {
        private static void Postfix(PrayerUse __instance)
        {
            try
            {
                if (!CanSend() || __instance == null) return;
                Penitent pen = __instance.EntityOwner as Penitent ?? __instance.GetComponentInParent<Penitent>();
                Broadcast(pen, PlayerVfxKind.PrayerCast);
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.prayer"); }
        }
    }

    // ------------------------------------------------------------------ client playback

    internal static void Apply(PlayerVfxEventData d)
    {
        if (!CoopNetworkManager.IsOnlineClient) return;
        if (CoopClientMovement.IsClientOwned(d.Slot)) return;

        CoopClientWorldSync.PlayerPuppet puppet = CoopClientWorldSync.Instance != null
            ? CoopClientWorldSync.Instance.TryGetPuppet(d.Slot)
            : null;
        if (puppet == null || puppet.Root == null) return;

        switch (d.Kind)
        {
            case PlayerVfxKind.SwordSlash:
                PlaySlash(puppet, d.Param, (d.Flags & 1) != 0);
                break;
            case PlayerVfxKind.ParryClash:
                PlayParry(puppet);
                break;
            case PlayerVfxKind.HealStart:
                PlayHeal(puppet, start: true, (d.Flags & 1) != 0);
                break;
            case PlayerVfxKind.HealStop:
                PlayHeal(puppet, start: false, (d.Flags & 1) != 0);
                break;
            case PlayerVfxKind.PrayerCast:
                PlayPrayer(puppet);
                break;
        }
    }

    private static void PlaySlash(CoopClientWorldSync.PlayerPuppet puppet, int packed, bool facingRight)
    {
        try
        {
            SwordAnimatorInyector inyector = GetOrCreatePuppetSlash(puppet);
            if (inyector == null) return;
            var slash = new PenitentSword.SwordSlash
            {
                Type = (PenitentSword.AttackType)((packed >> 16) & 0xFF),
                Level = (packed >> 8) & 0xFF,
                Color = packed & 0xFF
            };
            inyector.SetSlashAnimation(slash);
            if (inyector.SpriteRenderer != null) inyector.SpriteRenderer.flipX = !facingRight;
        }
        catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.applySlash"); }
    }

    private static SwordAnimatorInyector GetOrCreatePuppetSlash(CoopClientWorldSync.PlayerPuppet puppet)
    {
        if (puppetSlashInyectors.TryGetValue(puppet.SlotIndex, out SwordAnimatorInyector cached) && cached != null)
            return cached;

        Penitent basePenitent = Core.Logic != null ? Core.Logic.Penitent : null;
        if (basePenitent == null) return null;
        SwordAnimatorInyector template = basePenitent.GetComponentInChildren<SwordAnimatorInyector>();
        if (template == null) return null;

        GameObject clone = Object.Instantiate(template.gameObject, puppet.Root.transform, false);
        clone.name = $"PuppetSlash_P{puppet.SlotIndex + 1}";
        foreach (Collider2D col in clone.GetComponentsInChildren<Collider2D>(true)) Object.Destroy(col);

        SwordAnimatorInyector inyector = clone.GetComponent<SwordAnimatorInyector>();
        if (inyector == null)
        {
            Object.Destroy(clone);
            return null;
        }
        inyector.enabled = false;
        inyector.OwnerEntity = basePenitent;
        if (inyector.SpriteRenderer != null && puppet.Renderer != null)
        {
            inyector.SpriteRenderer.sortingLayerName = puppet.Renderer.sortingLayerName;
            inyector.SpriteRenderer.sortingOrder = puppet.Renderer.sortingOrder + 1;
        }

        puppetSlashInyectors[puppet.SlotIndex] = inyector;
        return inyector;
    }

    private static void PlayParry(CoopClientWorldSync.PlayerPuppet puppet)
    {
        try
        {
            Penitent basePenitent = Core.Logic != null ? Core.Logic.Penitent : null;
            SwordSparkSpawner spawner = basePenitent != null ? basePenitent.GetComponentInChildren<SwordSparkSpawner>() : null;
            if (spawner != null) spawner.GetSwordSpark(puppet.Root.transform.position);
            Core.Audio?.PlayOneShot("event:/SFX/Penitent/Combat/ParryHit");
        }
        catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.applyParry"); }
    }

    private static void PlayHeal(CoopClientWorldSync.PlayerPuppet puppet, bool start, bool facingRight)
    {
        try
        {
            HealingAura aura = GetOrCreatePuppetHealAura(puppet);
            if (aura == null) return;
            if (start) aura.StartAura(facingRight ? EntityOrientation.Right : EntityOrientation.Left);
            else aura.StopAura();
        }
        catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.applyHeal"); }
    }

    private static HealingAura GetOrCreatePuppetHealAura(CoopClientWorldSync.PlayerPuppet puppet)
    {
        if (puppetHealAuras.TryGetValue(puppet.SlotIndex, out HealingAura cached) && cached != null)
            return cached;

        Penitent basePenitent = Core.Logic != null ? Core.Logic.Penitent : null;
        Healing healing = basePenitent != null ? basePenitent.GetComponentInChildren<Healing>() : null;
        if (healing == null || healing.HealingAura == null) return null;

        GameObject clone = Object.Instantiate(healing.HealingAura, puppet.Root.transform, false);
        clone.name = $"PuppetHealAura_P{puppet.SlotIndex + 1}";
        HealingAura aura = clone.GetComponentInChildren<HealingAura>();
        if (aura == null)
        {
            Object.Destroy(clone);
            return null;
        }
        puppetHealAuras[puppet.SlotIndex] = aura;
        return aura;
    }

    private static void PlayPrayer(CoopClientWorldSync.PlayerPuppet puppet)
    {
        try
        {
            Core.Audio?.PlayOneShot("event:/SFX/Penitent/Prayers/PrayerCast");
            CoopHitEvents.FlashTarget(puppet.Root, puppet.Renderer);
        }
        catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopPlayerVfx.applyPrayer"); }
    }
}
