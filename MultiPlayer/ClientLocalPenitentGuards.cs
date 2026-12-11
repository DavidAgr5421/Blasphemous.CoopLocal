using System;
using System.Reflection;
using Blasphemous.ModdingAPI;
using Gameplay.GameControllers.Penitent;
using HarmonyLib;

using AnimatorInyector = Gameplay.GameControllers.Penitent.Animator.AnimatorInyector;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Online client: the hidden local Penitent is snapped onto its puppet by CoopClientWorldSync.LateUpdate while its physics
/// VSpeed keeps integrating. AnimatorInyector.CheckStuntFall then sees a fake long fall, sets IsFallingStunt, and the
/// landing behaviour plays the hard-landing camera shake. Skip the stunt-fall check on the online client (only when
/// client-side movement is off: with it on the local Penitent has real physics) and, on the host, for the guests whose
/// position their client owns.
/// </summary>
[HarmonyPatch]
internal static class ClientLocalPenitentStuntFallGuard
{
    private const string TargetMethodName = "CheckStuntFall";
    private static MethodBase _target;
    private static bool _logged;

    private static bool Prepare()
    {
        _target = AccessTools.Method(typeof(AnimatorInyector), TargetMethodName);
        return _target != null;
    }

    private static MethodBase TargetMethod() => _target;

    private static bool Prefix(AnimatorInyector __instance)
    {
        Penitent penitent = __instance.GetComponentInParent<Penitent>();

        // Client-side movement: the client's local Penitent has real physics (no suppression); the host suppresses the
        // check on the guest whose position the client owns (the host copy is placed by the client, so a "fall" is fake).
        if (CoopNetworkManager.IsOnlineHost)
        {
            int slot = CoopPlayerRegistry.GetPlayerIndex(penitent);
            if (!CoopNetworkManager.IsClientMoveSlot(slot)) return true;
        }
        else if (!CoopNetworkManager.IsOnlineClient || CoopClientMovement.ClientActive)
        {
            return true;
        }

        if (penitent != null && penitent.IsFallingStunt)
        {
            try
            {
                Traverse.Create(penitent).Property("IsFallingStunt").SetValue(false);
            }
            catch (Exception e)
            {
                SwallowedExceptions.Report(e, "ClientLocalPenitentGuards.ClearStuntFall");
            }
        }

        if (!_logged)
        {
            _logged = true;
            if (Main.CoopLocal != null) ModLog.Info("[ClientGuards] stunt-fall suppressed on online client", Main.CoopLocal);
        }
        return false;
    }
}
