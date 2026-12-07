using System;
using System.Collections.Generic;
using System.Reflection;
using Gameplay.GameControllers.AnimationBehaviours.Player.SubStatesBehaviours;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Client puppets run the real Penitent AnimatorController, so every vanilla Player StateMachineBehaviour would fire
/// on them and act on null / on the client's own hidden penitent (crouch lock, heal blockers, NREs). Skip them all
/// when the Animator belongs to a puppet.
/// </summary>
[HarmonyPatch]
internal static class PuppetBehaviourGate
{
    private const string NamespacePrefix = "Gameplay.GameControllers.AnimationBehaviours.Player";
    private static readonly Type[] StateParams = { typeof(Animator), typeof(AnimatorStateInfo), typeof(int) };
    private static readonly Type[] MachineParams = { typeof(Animator), typeof(int) };
    private static readonly string[] StateNames = { "OnStateEnter", "OnStateUpdate", "OnStateExit" };
    private static readonly string[] MachineNames = { "OnStateMachineEnter", "OnStateMachineExit" };
    private static bool _logged;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        int count = 0;
        foreach (Type type in typeof(GroundAttackSubStateBehaviour).Assembly.GetTypes())
        {
            if (type == null || !typeof(StateMachineBehaviour).IsAssignableFrom(type)) continue;
            if (type.Namespace == null || !type.Namespace.StartsWith(NamespacePrefix, StringComparison.Ordinal)) continue;

            foreach (string n in StateNames)
            {
                MethodInfo m = AccessTools.DeclaredMethod(type, n, StateParams);
                if (m != null && !m.IsAbstract) { count++; yield return m; }
            }
            foreach (string n in MachineNames)
            {
                MethodInfo m = AccessTools.DeclaredMethod(type, n, MachineParams);
                if (m != null && !m.IsAbstract) { count++; yield return m; }
            }
        }

        if (!_logged)
        {
            _logged = true;
            Blasphemous.ModdingAPI.ModLog.Info($"[PuppetGate] {count} vanilla Player behaviour methods gated for client puppets"); // sin Main.CoopLocal: TargetMethods corre durante el constructor de CoopLocal, cuando aun es null
        }
    }

    [HarmonyPriority(Priority.First)]
    private static bool Prefix(object[] __args)
    {
        return !(__args != null && __args.Length > 0 && __args[0] is Animator a && CoopClientWorldSync.IsPuppetAnimator(a));
    }

    /// <summary>Diagnostic: behaviours on a puppet animator that the namespace filter does not cover.</summary>
    internal static void LogUncovered(Animator anim, int slot)
    {
        try
        {
            var names = new List<string>();
            foreach (StateMachineBehaviour b in anim.GetBehaviours<StateMachineBehaviour>())
            {
                Type t = b.GetType();
                if (t.Namespace == null || !t.Namespace.StartsWith(NamespacePrefix, StringComparison.Ordinal))
                {
                    string full = t.FullName;
                    if (!names.Contains(full)) names.Add(full);
                }
            }
            if (names.Count > 0)
            {
                Blasphemous.ModdingAPI.ModLog.Info($"[PuppetGate] P{slot + 1} puppet has behaviours outside the gate: {string.Join(", ", names.ToArray())}", Main.CoopLocal);
            }
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "puppet:gate-diag");
        }
    }
}
