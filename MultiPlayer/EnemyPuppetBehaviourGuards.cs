using System.Collections.Generic;
using System.Reflection;
using Gameplay.GameControllers.AnimationBehaviours.Enemies.CrossCrawler;
using Gameplay.GameControllers.Bosses.Quirce.Attack;
using Gameplay.GameControllers.Enemies.CauldronNun.AI;
using Gameplay.GameControllers.Enemies.MeltedLady.Animator;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Online client: WheelCarrier puppets have their behaviour/target neutralized, so the vanilla attack
/// StateMachineBehaviour throws NRE while the host drives the animator. Skip it on puppets.
/// </summary>
internal static class WheelCarrierAttackBehaviourGuard
{
    internal static bool ShouldSkip(Animator animator)
    {
        return CoopNetworkManager.IsOnlineClient && animator != null && animator.GetComponentInParent<CoopEnemyPuppet>() != null;
    }
}

[HarmonyPatch(typeof(WheelCarrierAttackBehaviour), nameof(WheelCarrierAttackBehaviour.OnStateUpdate))]
internal static class WheelCarrierAttackBehaviour_OnStateUpdate_PuppetGuard_Patch
{
    private static bool Prefix(Animator animator) => !WheelCarrierAttackBehaviourGuard.ShouldSkip(animator);
}

[HarmonyPatch(typeof(WheelCarrierAttackBehaviour), nameof(WheelCarrierAttackBehaviour.OnStateExit))]
internal static class WheelCarrierAttackBehaviour_OnStateExit_PuppetGuard_Patch
{
    private static bool Prefix(Animator animator) => !WheelCarrierAttackBehaviourGuard.ShouldSkip(animator);
}

/// <summary>
/// Online client: CauldronNun puppets have no local AI, so the ring animation event (CauldronNunAnimatorInyector.RingAnimationEvent)
/// calling TriggerAllTraps throws NRE while the host drives the animator. Skip it on puppets.
/// </summary>
[HarmonyPatch(typeof(CauldronNunBehaviour), "TriggerAllTraps")]
internal static class CauldronNunBehaviour_TriggerAllTraps_PuppetGuard_Patch
{
    private static bool Prefix(CauldronNunBehaviour __instance)
    {
        bool onPuppet = __instance.GetComponentInParent<CoopEnemyPuppet>() != null;
        return !(CoopNetworkManager.IsOnlineClient && onPuppet);
    }
}

/// <summary>
/// Online client: MeltedLady puppets have no local attack AI, so the projectile animation event
/// (MeltedLadyAnimatorInyector.LaunchProjectile) runs the boss projectile attack with its neutralized state and throws NRE
/// in DrawCompleteBeam while the host drives the animator. Projectile visuals are mirrored by EnemySyncAttacks. Skip the local shot on puppets.
/// </summary>
internal static class MeltedLadyPuppetGuard
{
    internal static bool OnPuppet(Component component)
    {
        return CoopNetworkManager.IsOnlineClient && component != null && component.GetComponentInParent<CoopEnemyPuppet>() != null;
    }

    internal static IEnumerable<MethodBase> DeclaredNamed(System.Type type, string name)
    {
        foreach (MethodInfo m in AccessTools.GetDeclaredMethods(type))
        {
            if (m.Name == name) yield return m;
        }
    }
}

[HarmonyPatch(typeof(BossInstantProjectileAttack))]
internal static class BossInstantProjectileAttack_Shoot_PuppetGuard_Patch
{
    private static IEnumerable<MethodBase> TargetMethods() => MeltedLadyPuppetGuard.DeclaredNamed(typeof(BossInstantProjectileAttack), "Shoot");

    private static bool Prefix(BossInstantProjectileAttack __instance) => !MeltedLadyPuppetGuard.OnPuppet(__instance);
}

[HarmonyPatch(typeof(MeltedLadyAnimatorInyector))]
internal static class MeltedLadyAnimatorInyector_LaunchProjectile_PuppetGuard_Patch
{
    private static IEnumerable<MethodBase> TargetMethods() => MeltedLadyPuppetGuard.DeclaredNamed(typeof(MeltedLadyAnimatorInyector), "LaunchProjectile");

    private static bool Prefix(MeltedLadyAnimatorInyector __instance) => !MeltedLadyPuppetGuard.OnPuppet(__instance);
}
