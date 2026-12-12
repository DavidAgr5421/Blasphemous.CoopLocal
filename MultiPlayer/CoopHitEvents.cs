using System.Collections.Generic;
using System.Reflection;
using Framework.Managers;
using Gameplay.GameControllers.Effects.Entity;
using Gameplay.GameControllers.Enemies.Framework.Damage;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Gameplay.GameControllers.Penitent.Damage;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Hit feedback for the online session. The online client blocks every damage locally, so the host sends one
/// HitEvent per hit (enemies and players, at most one per target every RateLimitSeconds) and the client plays
/// the white blink for hits dealt by others (the local Penitent plays its own hurt). Host only sends; the client only applies.
/// </summary>
internal static class CoopHitEvents
{
    internal const float RateLimitSeconds = 0.08f;
    internal const float BlinkDuration = 0.12f;

    private const ulong PlayerKeyBase = 1UL << 32; // keeps player keys apart from enemy net ids
    private static readonly Dictionary<ulong, float> lastSent = new Dictionary<ulong, float>();
    private static readonly FieldInfo EntityRendererField = Reflect.Field(typeof(MasterShaderEffects), "EntityRenderer");
    private static readonly FieldInfo DamageMaterialField = Reflect.Field(typeof(MasterShaderEffects), "damageEffectTestMaterial");
    private static Material damageMaterialSource; // damage-effect material borrowed from a live MasterShaderEffects (cached)
    private static string damageMaterialSearchScene = "";
    private static string firstFailureScene = "";
    /// <summary>
    /// Called once from the mod startup. Host enemy hits are sent by the EnemyDamageArea.TakeDamage postfix below:
    /// the vanilla static OnDamagedGlobal event does not fire for every attacker (guest hits were never sent).
    /// </summary>
    internal static void EnsureSubscribed()
    {
    }

    internal static bool CanSend() => CoopNetworkManager.IsOnlineHost && CoopNetworkManager.ConnectedClientCount > 0;

    // ---------------------------------------------------------------- host: send

    /// <summary>
    /// Host: every enemy hit, whoever dealt it (P1 or a guest penitent). Runs after vanilla TakeDamage, so Hp is post-hit.
    /// The rate limit is keyed by enemy AND attacker, so a guest hit is not dropped by a P1 hit a moment earlier.
    /// </summary>
    [HarmonyPatch(typeof(EnemyDamageArea), nameof(EnemyDamageArea.TakeDamage))]
    internal static class EnemyDamageArea_TakeDamage_HostHitEvent_Patch
    {
        private static void Postfix(EnemyDamageArea __instance, Hit hit)
        {
            try
            {
                if (__instance == null || !CanSend()) return;
                SendEnemyHit(__instance.GetComponentInParent<Enemy>(), hit);
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopHitEvents.enemy"); }
        }
    }

    private static void SendEnemyHit(Enemy enemy, Hit hit)
    {
        if (enemy == null || !EnemySyncRegistry.TryGetNetId(enemy, out uint netId)) return;

        int attackerSlot = AttackerSlot(hit);
        // Key layout: enemy net id in the high bits, attacker slot + 1 in the low 3 bits (slots are 0..3).
        if (!Allow(((ulong)netId << 3) | (ulong)(attackerSlot + 1))) return;

        Broadcast(new HitEventData
        {
            Kind = HitEventKind.Enemy,
            Id = netId,
            DirX = DirectionFrom(hit, enemy.transform.position.x),
            Hp = ClampHp(enemy.Stats != null && enemy.Stats.Life != null ? enemy.Stats.Life.Current : 0f)
        });
        CoopNetDiag.OnEnemyHitTxBySource(attackerSlot >= 1);
    }

    /// <summary>Penitent slot that dealt the hit (0 = host P1), or -1 when the attacker is not a penitent.</summary>
    private static int AttackerSlot(Hit hit)
    {
        GameObject attacker = hit.AttackingEntity;
        if (attacker == null) return -1;
        Penitent penitent = attacker.GetComponentInParent<Penitent>();
        return penitent != null ? CoopPlayerRegistry.GetPlayerIndex(penitent) : -1;
    }

    /// <summary>Host: a player was hit (Harmony postfix on the penitent's damage area).</summary>
    [HarmonyPatch(typeof(PenitentDamageArea), nameof(PenitentDamageArea.TakeDamage))]
    internal static class PenitentDamageArea_TakeDamage_HitEvent_Patch
    {
        private static void Postfix(PenitentDamageArea __instance, Hit hit)
        {
            try
            {
                if (!CanSend()) return;
                Penitent penitent = __instance != null ? __instance.GetComponentInParent<Penitent>() : null;
                if (penitent == null) penitent = Core.Logic?.Penitent;
                int slot = CoopPlayerRegistry.GetPlayerIndex(penitent);
                if (slot < 0 || slot >= CoopPlayerRegistry.MaxPlayers) return;
                if (!Allow(PlayerKeyBase + (ulong)slot)) return;

                Broadcast(new HitEventData
                {
                    Kind = HitEventKind.Player,
                    Id = (uint)slot,
                    DirX = DirectionFrom(hit, penitent.transform.position.x),
                    Hp = ClampHp(penitent.Stats != null && penitent.Stats.Life != null ? penitent.Stats.Life.Current : 0f)
                });
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopHitEvents.player"); }
        }
    }

    private static bool Allow(ulong key)
    {
        float now = Time.unscaledTime;
        if (lastSent.TryGetValue(key, out float last) && now >= last && now - last < RateLimitSeconds) return false;
        lastSent[key] = now;
        if (lastSent.Count > 256) lastSent.Clear();
        return true;
    }

    /// <summary>-1 / 1 when the target is pushed away from the attacker, 0 when unknown or aligned.</summary>
    private static sbyte DirectionFrom(Hit hit, float targetX)
    {
        GameObject attacker = hit.AttackingEntity;
        if (attacker == null) return 0;
        float dx = targetX - attacker.transform.position.x;
        if (dx > 0.01f) return 1;
        if (dx < -0.01f) return -1;
        return 0;
    }

    private static short ClampHp(float hp)
    {
        return (short)Mathf.Clamp(Mathf.RoundToInt(hp), 0, short.MaxValue);
    }

    private static void Broadcast(HitEventData d)
    {
        CoopNetDiag.OnHitTx(d.Kind == HitEventKind.Enemy);
        byte[] bytes = HitEventCodec.Serialize(d);
        foreach (CSteamID id in CoopNetworkManager.ConnectedClientIds())
        {
            CoopNetworkManager.SendPacket(id, bytes, CoopNetworkManager.CHANNEL_RELIABLE, EP2PSend.k_EP2PSendReliable);
        }
    }

    // ---------------------------------------------------------------- client: apply

    internal static void Apply(HitEventData d)
    {
        CoopNetDiag.OnHitRx();
        if (d.Kind == HitEventKind.Enemy) ApplyEnemy(d);
        else if (d.Kind == HitEventKind.Player) ApplyPlayer(d);
    }

    private static void ApplyEnemy(HitEventData d)
    {
        if (!EnemySyncRegistry.TryGet(d.Id, out EnemySyncRegistry.Entry reg) || reg.Enemy == null)
        {
            CoopNetDiag.OnHitFailed();
            return;
        }
        GameObject enemy = reg.Enemy.gameObject;
        // This PC's sword already contacted this puppet a moment ago (CoopLocalHitFeedback): the vanilla attack
        // already showed that hit, so skip the duplicate blink, but still force the animation replay for the host hit.
        bool localRecent = CoopLocalHitFeedback.RecentLocalHit(d.Id);
        try
        {
            CoopEnemyPuppet puppet = enemy.GetComponent<CoopEnemyPuppet>();
            if (puppet != null) puppet.NotifyHit(); // forces the next snapshot anim state to replay (see CoopEnemyPuppet)
        }
        catch (System.Exception e) { ReportVisualFailure("enemy-anim", e); }

        if (localRecent)
        {
            CoopNetDiag.OnHitDeduped();
            CoopNetDiag.OnHitApplied();
            return;
        }

        if (FlashTarget(enemy, null)) CoopNetDiag.OnHitApplied();
        else CoopNetDiag.OnHitNoFlashTarget();
    }

    private static void ApplyPlayer(HitEventData d)
    {
        int slot = (int)d.Id;
        if (slot < 0 || slot >= CoopPlayerRegistry.MaxPlayers)
        {
            CoopNetDiag.OnHitFailed();
            return;
        }

        // This PC's own Penitent: PlayLocalHurt only triggers the Hurt animation; run the vanilla white blink here.
        if (CoopHealthBars.IsLocalSlot(slot))
        {
            Penitent local = Core.Logic != null ? Core.Logic.Penitent : null;
            bool localFlashed = local != null && FlashTarget(local.gameObject, local.SpriteRenderer);
            if (localFlashed) CoopNetDiag.OnHitApplied();
            else CoopNetDiag.OnHitNoFlashTarget();
            return;
        }

        bool flashed = false;
        try
        {
            // The visible puppet of a remote slot (all its renderers are tinted).
            CoopClientWorldSync.PlayerPuppet puppet = CoopClientWorldSync.Instance != null
                ? CoopClientWorldSync.Instance.TryGetPuppet(slot)
                : null;
            if (puppet != null) flashed |= FlashTarget(puppet.Root, null);
        }
        catch (System.Exception e) { ReportVisualFailure("player-flash", e); }

        if (flashed) CoopNetDiag.OnHitApplied();
        else CoopNetDiag.OnHitNoFlashTarget();
    }

    /// <summary>
    /// Runs the vanilla white damage blink (MasterShaderEffects.DamageEffectBlink) on the target. Puppets have no
    /// MasterShaderEffects, so one is added to the body renderer; the vanilla blink then runs unchanged. No tint fallback.
    /// Returns true when the blink ran.
    /// </summary>
    internal static bool FlashTarget(GameObject target, SpriteRenderer single)
    {
        if (target == null) return false;
        try
        {
            SpriteRenderer body = single != null ? single : target.GetComponentInChildren<SpriteRenderer>();
            MasterShaderEffects fx = target.GetComponentInChildren<MasterShaderEffects>();
            if (fx == null)
            {
                if (body == null) return false;
                fx = body.gameObject.AddComponent<MasterShaderEffects>();
            }
            if (EntityRendererField != null && body != null && EntityRendererField.GetValue(fx) as SpriteRenderer == null)
            {
                EntityRendererField.SetValue(fx, body);
            }
            return TryEnsureDamageMaterial(fx) && TryBlink(fx);
        }
        catch (System.Exception e)
        {
            ReportVisualFailure("blink", e);
            return false;
        }
    }

    /// <summary>
    /// Vanilla DamageEffectBlink falls back to the private damageEffectTestMaterial field when its material argument is
    /// null, and SetDamageEffectFromMaterial dereferences that material with no null check. Puppets never get the
    /// field set (the vanilla enemy prefab assigns it, the puppet does not), so it is copied from a live instance.
    /// </summary>
    private static bool TryEnsureDamageMaterial(MasterShaderEffects fx)
    {
        if (DamageMaterialField == null) return false;
        if (DamageMaterialField.GetValue(fx) as Material != null) return true;
        Material source = ResolveDamageMaterialSource();
        if (source == null) return false;
        DamageMaterialField.SetValue(fx, source);
        return true;
    }

    /// <summary>Finds a damage material on any MasterShaderEffects that has one; searched once per scene.</summary>
    private static Material ResolveDamageMaterialSource()
    {
        if (damageMaterialSource != null) return damageMaterialSource;
        string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (damageMaterialSearchScene == scene) return null;
        damageMaterialSearchScene = scene;
        foreach (MasterShaderEffects candidate in Resources.FindObjectsOfTypeAll<MasterShaderEffects>())
        {
            Material m = DamageMaterialField.GetValue(candidate) as Material;
            if (m != null)
            {
                damageMaterialSource = m;
                break;
            }
        }
        return damageMaterialSource;
    }

    /// <summary>
    /// Vanilla DamageEffectBlink -> SetDamageEffectFromMaterial reads the private EntityRenderer (.material) with no null
    /// check, so only call it when the renderer is set.
    /// </summary>
    private static bool TryBlink(MasterShaderEffects fx)
    {
        SpriteRenderer renderer = EntityRendererField?.GetValue(fx) as SpriteRenderer;
        if (renderer == null) return false;
        fx.DamageEffectBlink(0f, BlinkDuration);
        return true;
    }

    /// <summary>Logs the first visual failure of each scene with its stack trace (ModLog); every failure goes to SwallowedExceptions.</summary>
    private static void ReportVisualFailure(string where, System.Exception e)
    {
        CoopNetDiag.OnHitFailed();
        string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (firstFailureScene != scene)
        {
            firstFailureScene = scene;
            try { Blasphemous.ModdingAPI.ModLog.Error($"[CoopHitEvents] hit feedback '{where}' failed in '{scene}': {e}", Main.CoopLocal); }
            catch (System.Exception) { }
        }
        SwallowedExceptions.Report(e, "CoopHitEvents:" + where);
    }
}
