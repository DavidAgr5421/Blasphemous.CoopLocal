using Gameplay.GameControllers.AnimationBehaviours.Enemies.CrossCrawler;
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
