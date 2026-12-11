using System;
using Framework.Managers;
using Gameplay.GameControllers.Effects.Player.Recolor;
using Gameplay.GameControllers.Penitent;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Live, animated Penitent preview for the player customization screen.
/// The frames come from the game's own Penitent prefab (<c>Resources.Load&lt;Penitent&gt;("Core/Penitent")</c>, the same
/// asset the mod spawns guests from): a hidden SpriteRenderer + Animator driven by the prefab's controller (idle state,
/// unscaled time, events off) uses a copy of the prefab's palette-swap material, whose <c>_PaletteTex</c> is set to the
/// chosen skin exactly like <see cref="ColorPaletteSwapper_ForcePlayer2TrueApostasy_Patch.ApplySkinToSwapper"/> does.
/// A dedicated orthographic camera renders only that sprite into a point-filtered RenderTexture shown by a RawImage at an
/// integer scale, so the result is pixel-perfect and uses the real game shader (no uGUI shader compatibility concerns).
/// </summary>
internal sealed class CoopPenitentPreview
{
    private const int PreviewLayer = 31;
    private const string PaletteProperty = "_PaletteTex";
    private static readonly string[] IdleStateNames = { "Idle", "IDLE", "idle" };

    private static int instanceCount;
    private static bool sourceResolved;
    private static RuntimeAnimatorController sourceController;
    private static Material sourceMaterial;
    private static Sprite sourceSprite;
    private static string sourceBodyPath = "";
    private static bool loggedFailure, loggedIdleMissing;

    private readonly RawImage image;
    private readonly int index;
    private GameObject rig;
    private SpriteRenderer body;
    private Animator animator;
    private Camera cam;
    private RenderTexture texture;
    private Material material;
    private string appliedSkin;
    private int rtWidth, rtHeight;

    private CoopPenitentPreview(RawImage image, int index)
    {
        this.image = image;
        this.index = index;
    }

    /// <summary>
    /// Builds the preview inside <paramref name="parent"/> (centred at <paramref name="pos"/>, at most
    /// <paramref name="maxSize"/> UI units). Returns null (and logs once) when no Penitent sprite source exists.
    /// </summary>
    internal static CoopPenitentPreview TryCreate(Transform parent, Vector2 pos, Vector2 maxSize)
    {
        if (!ResolveSource()) return null;

        GameObject go = new GameObject("PenitentPreview", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchoredPosition = pos;
        RawImage raw = go.AddComponent<RawImage>();
        raw.raycastTarget = false;
        raw.color = Color.white;

        CoopPenitentPreview preview = new CoopPenitentPreview(raw, instanceCount++);
        Rect r = sourceSprite.rect;
        // Room for the idle frame plus some margin (the sword and cloth move a bit), multiple of 8 pixels.
        preview.rtHeight = Mathf.Clamp(Mathf.CeilToInt(r.height * 1.35f / 8f) * 8, 64, 256);
        preview.rtWidth = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(r.width * 1.35f, preview.rtHeight) / 8f) * 8, 64, 256);
        int scale = Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(maxSize.x / preview.rtWidth, maxSize.y / preview.rtHeight)));
        rt.sizeDelta = new Vector2(preview.rtWidth * scale, preview.rtHeight * scale);
        go.SetActive(false);
        return preview;
    }

    /// <summary>Finds the Penitent prefab's controller, palette material and a reference frame (once).</summary>
    private static bool ResolveSource()
    {
        if (sourceResolved) return sourceMaterial != null && sourceSprite != null;
        sourceResolved = true;
        string reason = null;
        try
        {
            Penitent prefab = Resources.Load<Penitent>("Core/Penitent");
            if (prefab == null) reason = "Resources.Load<Penitent>(\"Core/Penitent\") returned null";
            else
            {
                ColorPaletteSwapper swapper = prefab.GetComponentInChildren<ColorPaletteSwapper>(true);
                SpriteRenderer sr = swapper != null ? swapper.GetComponent<SpriteRenderer>() : null;
                if (sr == null) sr = prefab.GetComponentInChildren<SpriteRenderer>(true);
                if (sr == null) reason = "no SpriteRenderer in the Penitent prefab";
                else if (sr.sharedMaterial == null || !sr.sharedMaterial.HasProperty(PaletteProperty)) reason = "Penitent material has no " + PaletteProperty;
                else if (sr.sprite == null) reason = "Penitent SpriteRenderer has no sprite";
                else
                {
                    sourceMaterial = sr.sharedMaterial;
                    sourceSprite = sr.sprite;
                    Animator anim = sr.GetComponent<Animator>();
                    if (anim == null) anim = sr.GetComponentInParent<Animator>();
                    if (anim == null) anim = prefab.GetComponentInChildren<Animator>(true);
                    if (anim != null && anim.runtimeAnimatorController != null && (anim.transform == sr.transform || sr.transform.IsChildOf(anim.transform)))
                    {
                        sourceController = anim.runtimeAnimatorController;
                        sourceBodyPath = RelativePath(anim.transform, sr.transform);
                    }
                }
            }
        }
        catch (Exception e)
        {
            reason = e.GetType().Name + ": " + e.Message;
            SwallowedExceptions.Report(e, "CoopPenitentPreview.ResolveSource");
        }

        if (reason != null) LogFailureOnce(reason);
        else if (sourceController == null) Log("[CoopPreview] Penitent animator not found: showing a static frame.");
        return sourceMaterial != null && sourceSprite != null;
    }

    private static string RelativePath(Transform root, Transform target)
    {
        string path = "";
        for (Transform t = target; t != null && t != root; t = t.parent)
            path = path.Length == 0 ? t.name : t.name + "/" + path;
        return path;
    }

    internal static void LogFailureOnce(string reason)
    {
        if (loggedFailure) return;
        loggedFailure = true;
        Log("[CoopPreview] Animated Penitent preview unavailable (" + reason + "); using the static skin preview image.");
    }

    private static void Log(string message)
    {
        if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Info(message, Main.CoopLocal);
    }

    // ------------------------------------------------------------------ rig

    private bool EnsureRig()
    {
        if (rig != null && body != null && cam != null && texture != null) return true;
        try
        {
            Teardown();
            // Far away from any scene content and on its own layer: only the preview camera ever sees it.
            Vector3 origin = new Vector3(-30000f - 500f * index, -30000f, 0f);
            rig = new GameObject("CoopPenitentPreviewRig");
            UnityEngine.Object.DontDestroyOnLoad(rig);
            rig.layer = PreviewLayer;
            rig.transform.position = origin;

            // Recreate the animator -> body hierarchy so the clips' curve paths still bind.
            GameObject animGo = new GameObject("Animator");
            animGo.layer = PreviewLayer;
            animGo.transform.SetParent(rig.transform, false);
            Transform bodyT = animGo.transform;
            if (sourceBodyPath.Length > 0)
            {
                foreach (string part in sourceBodyPath.Split('/'))
                {
                    GameObject child = new GameObject(part);
                    child.layer = PreviewLayer;
                    child.transform.SetParent(bodyT, false);
                    bodyT = child.transform;
                }
            }

            material = new Material(sourceMaterial);
            body = bodyT.gameObject.AddComponent<SpriteRenderer>();
            body.sharedMaterial = material;
            body.sprite = sourceSprite;
            appliedSkin = null;

            if (sourceController != null)
            {
                animator = animGo.AddComponent<Animator>();
                PuppetBehaviourGate.RegisterPreviewAnimator(animator);
                animator.runtimeAnimatorController = sourceController;
                animator.updateMode = AnimatorUpdateMode.UnscaledTime;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.applyRootMotion = false;
                animator.fireEvents = false;
            }

            texture = new RenderTexture(rtWidth, rtHeight, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                name = "CoopPenitentPreviewRT"
            };
            texture.Create();

            GameObject camGo = new GameObject("Camera");
            camGo.layer = PreviewLayer;
            camGo.transform.SetParent(rig.transform, false);
            float ppu = sourceSprite.pixelsPerUnit > 0f ? sourceSprite.pixelsPerUnit : 32f;
            Bounds b = sourceSprite.bounds;
            // Feet a few pixels above the bottom edge, horizontally centred on the reference frame.
            float bottom = b.min.y - (rtHeight * 0.08f) / ppu;
            camGo.transform.localPosition = new Vector3(b.center.x, bottom + (rtHeight * 0.5f) / ppu, -10f);
            cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = (rtHeight * 0.5f) / ppu;
            cam.aspect = (float)rtWidth / rtHeight;
            cam.cullingMask = 1 << PreviewLayer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 50f;
            cam.depth = -90f;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.targetTexture = texture;

            image.texture = texture;
            rig.SetActive(false);
            return true;
        }
        catch (Exception e)
        {
            SwallowedExceptions.Report(e, "CoopPenitentPreview.EnsureRig");
            LogFailureOnce("rig creation failed: " + e.Message);
            Teardown();
            return false;
        }
    }

    private void Teardown()
    {
        if (animator != null) PuppetBehaviourGate.UnregisterPreviewAnimator(animator);
        if (cam != null) cam.targetTexture = null;
        if (image != null) image.texture = null;
        if (texture != null) { texture.Release(); UnityEngine.Object.Destroy(texture); }
        if (material != null) UnityEngine.Object.Destroy(material);
        if (rig != null) UnityEngine.Object.Destroy(rig);
        texture = null;
        material = null;
        rig = null;
        body = null;
        animator = null;
        cam = null;
    }

    private void PlayIdle()
    {
        if (animator == null || animator.runtimeAnimatorController == null) return;
        try
        {
            foreach (AnimatorControllerParameter p in animator.parameters)
            {
                if (p.type == AnimatorControllerParameterType.Bool && p.name == "GROUNDED") animator.SetBool(p.nameHash, true);
            }
            foreach (string name in IdleStateNames)
            {
                int hash = Animator.StringToHash(name);
                if (animator.HasState(0, hash))
                {
                    animator.Play(hash, 0, 0f);
                    return;
                }
            }
            if (!loggedIdleMissing)
            {
                loggedIdleMissing = true;
                Log("[CoopPreview] No idle state found in the Penitent controller; playing its default state.");
            }
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopPenitentPreview.PlayIdle"); }
    }

    // ------------------------------------------------------------------ public API

    /// <summary>Shows / hides the preview; the rig (camera + animator) only runs while visible.</summary>
    /// <returns>False when the rig could not be built (caller falls back to the static preview).</returns>
    internal bool SetVisible(bool visible)
    {
        if (!visible)
        {
            if (rig != null) rig.SetActive(false);
            if (image != null) image.gameObject.SetActive(false);
            return true;
        }
        if (!EnsureRig()) return false;
        bool wasActive = rig.activeSelf;
        rig.SetActive(true);
        image.gameObject.SetActive(true);
        if (!wasActive) PlayIdle();
        return true;
    }

    /// <summary>Applies the skin's palette texture to the preview material (live, on every skin change).</summary>
    internal void SetSkin(string skinId)
    {
        if (material == null || string.IsNullOrEmpty(skinId) || skinId == appliedSkin) return;
        try
        {
            Sprite palette = Core.ColorPaletteManager != null ? Core.ColorPaletteManager.GetColorPaletteById(skinId) : null;
            if (palette == null || palette.texture == null) return;
            material.SetTexture(PaletteProperty, palette.texture);
            appliedSkin = skinId;
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopPenitentPreview.SetSkin"); }
    }
}
