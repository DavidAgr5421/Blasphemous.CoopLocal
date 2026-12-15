using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using DG.Tweening;
using Framework.Managers;
using Gameplay.GameControllers.Penitent;
using HarmonyLib;
using Tools.Level;
using Tools.Level.Interactables;
using Tools.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Online client: vanilla InputNotifier only shows its "E" icon from CollisionSensor.OnPenitentEnter, which is raised
/// by the hidden local mirror penitent, not by the visible puppet. This drives the icon from the puppet's distance instead.
/// </summary>
internal static class CoopClientInteractPrompts
{
    internal static bool Driving;

    private const float Range = 2.8f;
    private static readonly FieldInfo ConnectField = Reflect.Field(typeof(InputNotifier), "connectToInteractable");
    private static readonly FieldInfo IconField = Reflect.Field(typeof(InputNotifier), "inputIcon");
    private static readonly FieldInfo AlwaysShowField = Reflect.Field(typeof(InputNotifier), "AllwaysShow");
    private static readonly FieldInfo SpriteField = Reflect.Field(typeof(InputNotifier), "spriteRenderer");

    private static readonly Dictionary<InputNotifier, bool> shown = new Dictionary<InputNotifier, bool>();
    private static InputNotifier[] notifiers = new InputNotifier[0];
    private static int cachedScene = -1;
    private static float nextScan;
    private static float nextTick;

    internal static void Tick()
    {
        if (!CoopNetworkManager.IsOnlineClient) return;
        CoopClientPrieKneel.Tick();
        if (Time.unscaledTime < nextTick) return;
        nextTick = Time.unscaledTime + 0.1f;

        try
        {
            int sceneHandle = SceneManager.GetActiveScene().GetHashCode();
            if (sceneHandle != cachedScene || Time.unscaledTime >= nextScan)
            {
                if (sceneHandle != cachedScene) shown.Clear();
                cachedScene = sceneHandle;
                nextScan = Time.unscaledTime + 2f;
                notifiers = UnityEngine.Object.FindObjectsOfType<InputNotifier>();
            }

            Transform puppet = CoopClientWorldSync.Instance?.TryGetPuppetTransform(CoopNetworkManager.LocalAssignedSlot);

            for (int i = 0; i < notifiers.Length; i++)
            {
                InputNotifier n = notifiers[i];
                if (n == null) continue;
                if (AlwaysShowField != null && (bool)AlwaysShowField.GetValue(n)) continue;

                Interactable inter = ConnectField?.GetValue(n) as Interactable;
                InputIcon icon = IconField?.GetValue(n) as InputIcon;
                if (icon == null) continue;

                bool want = puppet != null && inter != null && inter.CanBeConsumed() && !inter.BeingUsed && !inter.Locked
                    && Vector2.Distance(puppet.position, inter.transform.position) <= Range;

                shown.TryGetValue(n, out bool was);
                if (want == was) continue;
                shown[n] = want;

                Driving = true;
                try
                {
                    if (want)
                    {
                        icon.Fade(1f, 0.15f);
                        icon.RefreshIcon();
                        SpriteRenderer sr = SpriteField?.GetValue(n) as SpriteRenderer;
                        if (sr != null) sr.DOFade(1f, 0.15f);
                    }
                    else
                    {
                        icon.Fade(0f, 0.15f);
                    }
                }
                finally { Driving = false; }
            }
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "CoopClientInteractPrompts:tick");
        }
    }
}

[HarmonyPatch(typeof(InputNotifier), "DelayerShowNotification")]
internal static class InputNotifier_DelayerShow_ClientPrompt_Patch
{
    private static bool Prefix() => !(CoopNetworkManager.IsOnlineClient && !CoopClientInteractPrompts.Driving);
}

[HarmonyPatch(typeof(InputNotifier), "HideNotification")]
internal static class InputNotifier_Hide_ClientPrompt_Patch
{
    private static bool Prefix() => !(CoopNetworkManager.IsOnlineClient && !CoopClientInteractPrompts.Driving);
}

/// <summary>
/// Online client: the host plays the prie-dieu kneel animation on its own copy of the prie-dieu's child animator
/// (the penitent sprite is hidden meanwhile). The host streams that animator's state; here a stripped clone of the
/// local prie-dieu's interactorAnimator plays it and the P1 puppet is hidden meanwhile.
/// </summary>
internal static class CoopClientPrieKneel
{
    private const int HostMainSlot = 0;
    private const float TimeoutSeconds = 120f;
    private static readonly FieldInfo AnimatorField = Reflect.Field(typeof(Interactable), "interactorAnimator");
    private static readonly FieldInfo ShrineAnimatorField = Reflect.Field(typeof(Interactable), "interactableAnimator");

    private struct KneelClone
    {
        public GameObject Go;
        public Animator Anim;
        public SpriteRenderer Sr;
    }

    private static readonly Dictionary<int, KneelClone> clones = new Dictionary<int, KneelClone>();
    private static readonly HashSet<int> hiddenSlots = new HashSet<int>();
    private static string cloneKey;
    private static int cloneScene;
    private static float lastPacket;

    private static PrieDieu FindPrieDieu(string key)
    {
        foreach (PrieDieu p in UnityEngine.Object.FindObjectsOfType<PrieDieu>())
            if (p != null && CoopOnlineSync.PrieKey(p) == key) return p;
        return null;
    }

    internal static void Receive(byte[] data)
    {
        string key; byte kind; int hash; float norm; bool flip;
        using (MemoryStream ms = new MemoryStream(data))
        using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
        {
            r.ReadByte();
            key = r.ReadString();
            kind = r.ReadByte();
            hash = r.ReadInt32();
            norm = r.ReadSingle();
            flip = r.ReadBoolean();
        }

        if (kind == 2) { End(); return; }

        lastPacket = Time.unscaledTime;

        if (kind == 3)
        {
            PrieDieu prie = FindPrieDieu(key);
            Animator shrineAnim = prie != null ? ShrineAnimatorField?.GetValue(prie) as Animator : null;
            if (shrineAnim != null && shrineAnim.gameObject.activeInHierarchy && shrineAnim.isActiveAndEnabled && hash != 0)
            {
                shrineAnim.Play(hash, 0, norm);
            }
            return;
        }

        if (cloneKey != key) End();
        if (!EnsureClones(key, flip)) return;

        foreach (var kvp in clones)
        {
            KneelClone c = kvp.Value;
            if (kvp.Key == HostMainSlot && c.Sr != null) c.Sr.flipX = flip;
            if (c.Anim != null && c.Anim.isActiveAndEnabled && hash != 0)
                c.Anim.Play(hash, 0, norm);
        }
    }

    private static Texture2D ResolveSlotPalette(int slot)
    {
        Texture2D tex = ColorPaletteSwapper_ForcePlayer2TrueApostasy_Patch.GetPlayerPaletteTexture(slot);
        if (tex != null) return tex;

        Transform puppet = CoopClientWorldSync.Instance?.TryGetPuppetTransform(slot);
        SpriteRenderer puppetSr = puppet != null ? puppet.GetComponent<SpriteRenderer>() : null;
        if (puppetSr != null && puppetSr.material != null)
        {
            tex = puppetSr.material.GetTexture("_PaletteTex") as Texture2D;
            if (tex != null) return tex;
        }

        if (slot == CoopNetworkManager.LocalAssignedSlot)
        {
            Penitent local = Core.Logic != null ? Core.Logic.Penitent : null;
            if (local != null && local.SpriteRenderer != null && local.SpriteRenderer.material != null)
            {
                tex = local.SpriteRenderer.material.GetTexture("_PaletteTex") as Texture2D;
                if (tex != null) return tex;
            }
        }
        return null;
    }

    private static bool EnsureClones(string key, bool hostFlip)
    {
        PrieDieu prie = FindPrieDieu(key);
        Animator src = prie != null ? AnimatorField?.GetValue(prie) as Animator : null;
        if (src == null) return false;

        List<int> slots = CoopClientWorldSync.Instance != null
            ? CoopClientWorldSync.Instance.GetActiveSlotIndices()
            : new List<int>();
        if (!slots.Contains(HostMainSlot)) slots.Add(HostMainSlot);

        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            if (clones.ContainsKey(slot)) continue;

            Vector3 pos = src.transform.position;
            bool slotFlip = hostFlip;
            if (slot > 0)
            {
                PrieDieuCoopSync.PlacementInfo placement = PrieDieuCoopSync.GetPlacementForSlot(slot, src.transform.position);
                pos = placement.TargetPos;
                slotFlip = placement.FlipX;
            }

            GameObject go = UnityEngine.Object.Instantiate(src.gameObject);
            go.SetActive(true);
            go.name = $"ClientPrieDieu_KneelVisual_P{slot + 1}";
            go.transform.position = pos;
            go.transform.localScale = src.transform.localScale;
            foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>())
                if (mb != null) UnityEngine.Object.Destroy(mb);
            foreach (Collider2D col in go.GetComponentsInChildren<Collider2D>())
                if (col != null) UnityEngine.Object.Destroy(col);

            Animator anim = go.GetComponent<Animator>();
            if (anim != null) anim.enabled = true;

            SpriteRenderer sr = go.GetComponentInChildren<SpriteRenderer>();
            if (sr != null)
            {
                sr.flipX = slotFlip;
                sr.enabled = true;
                if (sr.material != null) sr.material = new Material(sr.material);
                Texture2D pTex = ResolveSlotPalette(slot);
                if (pTex != null && sr.material != null) sr.material.SetTexture("_PaletteTex", pTex);
            }

            clones[slot] = new KneelClone { Go = go, Anim = anim, Sr = sr };
            CoopClientWorldSync.Instance?.SetKneelHidden(slot, true);
            hiddenSlots.Add(slot);
        }

        if (clones.Count == 0) return false;
        cloneKey = key;
        cloneScene = SceneManager.GetActiveScene().GetHashCode();
        CoopClientMovement.SetKneelHold(true);
        return true;
    }

    internal static void End()
    {
        foreach (var kvp in clones)
        {
            if (kvp.Value.Go != null) UnityEngine.Object.Destroy(kvp.Value.Go);
        }
        clones.Clear();

        foreach (int slot in hiddenSlots)
        {
            CoopClientWorldSync.Instance?.SetKneelHidden(slot, false);
        }
        hiddenSlots.Clear();

        bool had = cloneKey != null;
        cloneKey = null;
        if (had) CoopClientMovement.SetKneelHold(false);
    }

    internal static void Tick()
    {
        if (cloneKey == null) return;
        if (clones.Count == 0 || SceneManager.GetActiveScene().GetHashCode() != cloneScene || Time.unscaledTime - lastPacket > TimeoutSeconds)
            End();
    }
}
