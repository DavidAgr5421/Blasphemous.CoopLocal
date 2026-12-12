using System.Collections.Generic;
using Framework.FrameworkCore;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.Framework.Damage;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Contact detection for this PC's own sword on enemy puppets (online client, client-side movement).
/// Puppets take no local damage (the host decides it). The vanilla attack animation and blood already show the
/// hit, so here the sword only marks the contact and replays the host's hurt animation state (NotifyHit).
/// The host's HitEvent for the same hit is deduplicated for <see cref="DedupeSeconds"/>.
/// </summary>
internal static class CoopLocalHitFeedback
{
    /// <summary>A host HitEvent closer than this to a local contact skips its white blink.</summary>
    internal const float DedupeSeconds = 0.25f;
    private const int MaxTracked = 256;

    private static readonly Dictionary<uint, float> lastLocalHit = new Dictionary<uint, float>();
    private static string firstLogScene = "";

    /// <summary>True when this PC's sword made contact with the puppet <paramref name="netId"/> within <see cref="DedupeSeconds"/>.</summary>
    internal static bool RecentLocalHit(uint netId)
    {
        if (!lastLocalHit.TryGetValue(netId, out float last)) return false;
        float now = Time.unscaledTime;
        return now >= last && now - last < DedupeSeconds;
    }

    private static void Record(uint netId)
    {
        if (lastLocalHit.Count >= MaxTracked) lastLocalHit.Clear();
        lastLocalHit[netId] = Time.unscaledTime;
    }

    private static void LogFirstInScene(string enemyName)
    {
        string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (firstLogScene == scene) return;
        firstLogScene = scene;
        Blasphemous.ModdingAPI.ModLog.Info($"[ClientHit] golpe local detectado sobre {enemyName}", Main.CoopLocal);
    }

    /// <summary>Counts one local attack window (swing) of this PC's Penitent.</summary>
    [HarmonyPatch(typeof(Gameplay.GameControllers.Penitent.Animator.PenitentAttackAnimations), "OpenAttackWindow")]
    internal static class PenitentAttackAnimations_OpenAttackWindow_ClientSwing_Patch
    {
        private static void Postfix(Gameplay.GameControllers.Penitent.Animator.PenitentAttackAnimations __instance)
        {
            try
            {
                if (!CoopNetworkManager.IsOnlineClient || __instance == null) return;
                Penitent owner = __instance.GetComponentInParent<Penitent>();
                Penitent local = Core.Logic != null ? Core.Logic.Penitent : null;
                if (owner == null || owner != local) return;
                CoopNetDiag.OnSwing();
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopLocalHitFeedback.swing"); }
        }
    }

    /// <summary>
    /// Local sword contact on puppets: runs before the vanilla target loop, so the list still holds this swing's targets.
    /// Only the local Penitent's own sword counts; damage is still blocked by the EnemySyncClient prefixes.
    /// </summary>
    [HarmonyPatch(typeof(Gameplay.GameControllers.Entities.Weapon.Weapon), "AttackDamageableEntities")]
    internal static class Weapon_AttackDamageableEntities_ClientLocalHit_Patch
    {
        private static void Prefix(Gameplay.GameControllers.Entities.Weapon.Weapon __instance, List<IDamageable> ___DamageableEntities)
        {
            try
            {
                if (!CoopNetworkManager.IsOnlineClient || __instance == null) return;
                if (___DamageableEntities == null || ___DamageableEntities.Count == 0) return;

                Penitent attacker = __instance.GetComponentInParent<Penitent>();
                Penitent local = Core.Logic != null ? Core.Logic.Penitent : null;
                if (attacker == null || attacker != local) return;

                for (int i = 0; i < ___DamageableEntities.Count; i++)
                {
                    Component target = ___DamageableEntities[i] as Component;
                    if (target == null) continue;

                    Enemy enemy = target.GetComponentInParent<Enemy>();
                    if (enemy == null) continue;

                    CoopEnemyPuppet puppet = enemy.gameObject.GetComponent<CoopEnemyPuppet>();
                    if (puppet == null || !puppet.Alive) continue;
                    if (!EnemySyncRegistry.TryGetNetId(enemy, out uint netId)) continue;
                    if (RecentLocalHit(netId)) continue;

                    Record(netId);
                    CoopNetDiag.OnLocalHit();
                    CoopHitEvents.FlashTarget(enemy.gameObject, enemy.SpriteRenderer);
                    LogFirstInScene(enemy.name);
                }
            }
            catch (System.Exception e) { SwallowedExceptions.Report(e, "CoopLocalHitFeedback.contact"); }
        }
    }
}
