using System.Collections.Generic;
using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Replicates the Penitent animator: layer-0 state hash + normalized time + a bitmask of the controller's bool params.
/// The client puppet applies the bools every packet and force-plays the state when it diverges.
/// </summary>
public static class CoopAnimationStates
{
    // Fixed order = bit index in the ulong mask. All verified as Bool params in the Penitent controller.
    public static readonly string[] SyncedBools =
    {
        "GROUNDED", "RUNNING", "RUN_STEP", "IS_CROUCH", "CROUCH_ATTACKING", "ATTACKING", "AIR_ATTACKING", "DASHING",
        "FALLING", "AXIS_THRESHOLD", "IS_CLIMBING_LADDER", "IS_GRABBING_LADDER", "IS_COLLIDING_LADDER", "STEP_ON_LADDER",
        "LADDER_SLIDING", "IS_GRABBING_CLIFF_LEDE", "STICK_ON_WALL", "IS_HURT", "IS_DEAD", "IS_JUMPING_OFF",
        "CAN_JUMP_OFF", "CAN_AIR_ATTACK", "IS_ATTACK_HOLD", "IS_ATTACK_CHARGED", "CHARGE_ATTACK_TIER", "IS_IDLE_MODE",
        "IS_DIALOGUE_MODE", "JOYSTICK_UP", "JOYSTICK_DOWN", "PARRY", "THROW", "VERTICAL_ATTACK", "DEMAKE"
    };

    private static readonly int[] BoolHashes = BuildHashes();

    // Per-controller: which synced bools the animator actually has (bit mask of indices).
    private static readonly Dictionary<int, ulong> ControllerParamMask = new Dictionary<int, ulong>();

    private static int[] BuildHashes()
    {
        int[] h = new int[SyncedBools.Length];
        for (int i = 0; i < h.Length; i++) h[i] = Animator.StringToHash(SyncedBools[i]);
        return h;
    }

    private static ulong GetParamMask(Animator anim)
    {
        RuntimeAnimatorController c = anim.runtimeAnimatorController;
        int key = c != null ? c.GetInstanceID() : 0;
        if (ControllerParamMask.TryGetValue(key, out ulong mask)) return mask;

        mask = 0;
        foreach (AnimatorControllerParameter p in anim.parameters)
        {
            if (p.type != AnimatorControllerParameterType.Bool) continue;
            for (int i = 0; i < BoolHashes.Length; i++)
            {
                if (BoolHashes[i] == p.nameHash) mask |= 1UL << i;
            }
        }
        ControllerParamMask[key] = mask;
        return mask;
    }

    public static int GetStateHash(Animator anim)
    {
        return anim == null ? 0 : anim.GetCurrentAnimatorStateInfo(0).fullPathHash;
    }

    public static byte GetNormTime(Animator anim)
    {
        if (anim == null) return 0;
        float t = anim.GetCurrentAnimatorStateInfo(0).normalizedTime;
        t = t - Mathf.Floor(t);
        return (byte)Mathf.Clamp(Mathf.RoundToInt(t * 255f), 0, 255);
    }

    public static ulong ReadBools(Animator anim)
    {
        if (anim == null) return 0;
        ulong mask = GetParamMask(anim);
        ulong bits = 0;
        for (int i = 0; i < BoolHashes.Length; i++)
        {
            if ((mask & (1UL << i)) != 0 && anim.GetBool(BoolHashes[i])) bits |= 1UL << i;
        }
        return bits;
    }

    public static void WriteBools(Animator anim, ulong bits)
    {
        if (anim == null) return;
        ulong mask = GetParamMask(anim);
        for (int i = 0; i < BoolHashes.Length; i++)
        {
            if ((mask & (1UL << i)) != 0) anim.SetBool(BoolHashes[i], (bits & (1UL << i)) != 0);
        }
    }
}
