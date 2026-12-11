using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using DG.Tweening;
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
    private const int KneelSlot = 0; // host's P1 (only host P1 uses are sampled host-side)
    private const float TimeoutSeconds = 120f;
    private static readonly FieldInfo AnimatorField = Reflect.Field(typeof(Interactable), "interactorAnimator");

    private static GameObject clone;
    private static Animator cloneAnim;
    private static string cloneKey;
    private static int cloneScene;
    private static float lastPacket;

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
        if (clone == null || cloneKey != key)
        {
            End();
            if (!Create(key, flip)) return;
        }
        if (cloneAnim != null) cloneAnim.Play(hash, 0, norm);
    }

    private static bool Create(string key, bool flip)
    {
        PrieDieu prie = null;
        foreach (PrieDieu p in UnityEngine.Object.FindObjectsOfType<PrieDieu>())
            if (p != null && CoopOnlineSync.PrieKey(p) == key) { prie = p; break; }
        Animator src = prie != null ? AnimatorField?.GetValue(prie) as Animator : null;
        if (src == null) return false;

        GameObject go = UnityEngine.Object.Instantiate(src.gameObject);
        go.name = "ClientPrieDieu_KneelVisual";
        go.transform.position = src.transform.position;
        go.transform.localScale = src.transform.localScale;
        foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>())
            if (mb != null) UnityEngine.Object.Destroy(mb);
        foreach (Collider2D col in go.GetComponentsInChildren<Collider2D>())
            if (col != null) UnityEngine.Object.Destroy(col);

        cloneAnim = go.GetComponent<Animator>();
        SpriteRenderer sr = go.GetComponentInChildren<SpriteRenderer>();
        if (sr != null)
        {
            sr.flipX = flip;
            sr.enabled = true;
            Transform puppet = CoopClientWorldSync.Instance?.TryGetPuppetTransform(KneelSlot);
            SpriteRenderer puppetSr = puppet != null ? puppet.GetComponent<SpriteRenderer>() : null;
            if (puppetSr != null && puppetSr.material != null) sr.material = new Material(puppetSr.material);
        }

        clone = go;
        cloneKey = key;
        cloneScene = SceneManager.GetActiveScene().GetHashCode();
        CoopClientWorldSync.Instance?.SetKneelHidden(KneelSlot, true);
        return true;
    }

    internal static void End()
    {
        if (clone != null) UnityEngine.Object.Destroy(clone);
        bool had = cloneKey != null;
        clone = null;
        cloneAnim = null;
        cloneKey = null;
        if (had) CoopClientWorldSync.Instance?.SetKneelHidden(KneelSlot, false);
    }

    internal static void Tick()
    {
        if (cloneKey == null) return;
        if (clone == null || SceneManager.GetActiveScene().GetHashCode() != cloneScene || Time.unscaledTime - lastPacket > TimeoutSeconds)
            End();
    }
}
