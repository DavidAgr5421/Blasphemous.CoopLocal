using Com.LuisPedroFonseca.ProCamera2D;
using CreativeSpore.SmartColliders;
using Framework.FrameworkCore;
using Framework.Managers;
using System;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Gameplay.UI.Others.UIGameLogic;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal;

internal class HealthBarSlotInfo
{
    public int SlotIndex;
    public PlayerHealth Instance;
    public GameObject InstanceRoot;
    public float Scale = 0.65f;
    public Vector2 AnchoredPosition;

    public RectTransform CloneRect => InstanceRoot != null ? InstanceRoot.GetComponent<RectTransform>() : null;

    public void BringToFront()
    {
        if (InstanceRoot != null)
        {
            InstanceRoot.transform.SetAsLastSibling();
        }
    }

    public void SetVisible(bool visible, bool instant = false)
    {
        HudFade.SetVisible(InstanceRoot, visible, instant);
    }
}

internal static class CoopHealthBars
{
    private static readonly MethodInfo OnPenitentReadyMethod = Reflect.Method(typeof(PlayerHealth), "OnPenitentReady");
    private static readonly FieldInfo LastBarWidthField = Reflect.Field(typeof(PlayerHealth), "lastBarWidth");
    private static readonly FieldInfo BackgroundMidField = Reflect.Field(typeof(PlayerHealth), "backgroundMid");
    private static readonly MethodInfo CalculateHealthBarSizeMethod = Reflect.Method(typeof(PlayerHealth), "CalculateHealthBarSize");
    private static readonly MethodInfo CalculateHealthBarMethod = Reflect.Method(typeof(PlayerHealth), "CalculateHealthBar");
    private static readonly MethodInfo CalculateLossBarMethod = Reflect.Method(typeof(PlayerHealth), "CalculateLossBar");
    private static readonly HealthBarSlotInfo[] slots = new HealthBarSlotInfo[4];
    private static PlayerHealth originalCache;
    private static Vector2 p1InitialPos;
    private static bool p1InitialPosRecorded;

    static CoopHealthBars()
    {
        for (int i = 0; i < 4; i++)
        {
            slots[i] = new HealthBarSlotInfo { SlotIndex = i };
        }
    }

    internal static HealthBarSlotInfo GetSlot(int slotIndex)
    {
        if (slotIndex >= 0 && slotIndex < slots.Length)
            return slots[slotIndex];
        return null;
    }

    internal static PlayerHealth OriginalHealth
    {
        get
        {
            if (originalCache == null)
            {
                originalCache = FindVanillaHealth();
                if (originalCache != null && !p1InitialPosRecorded)
                {
                    var rect = P1HealthRect;
                    if (rect != null)
                    {
                        p1InitialPos = rect.anchoredPosition;
                        p1InitialPosRecorded = true;
                    }
                }
            }
            return originalCache;
        }
    }

    // The vanilla bar, never one of the clones this mod made (a clone found first would be used as P1).
    private static PlayerHealth FindVanillaHealth()
    {
        foreach (PlayerHealth candidate in UnityEngine.Object.FindObjectsOfType<PlayerHealth>())
        {
            if (!RemoteHudSource.IsCloneRoot(candidate.transform)) return candidate;
        }
        return null;
    }

    internal static RectTransform P1HealthRect
    {
        get
        {
            var orig = OriginalHealth;
            if (orig == null) return null;
            Transform parent = orig.transform.parent; // Contenedor "Health Bar"
            return (parent != null ? parent : orig.transform) as RectTransform;
        }
    }

    internal static RectTransform GetDecorationRect(int slotIndex)
    {
        try
        {
            if (slotIndex == 0)
            {
                var orig = OriginalHealth;
                if (orig == null) return null;
                Transform parent = orig.transform.parent;
                if (parent != null)
                {
                    for (int i = 0; i < parent.childCount; i++)
                    {
                        Transform c = parent.GetChild(i);
                        if (c != orig.transform && c.GetComponent<RectTransform>() != null)
                        {
                            return c as RectTransform;
                        }
                    }
                }
                return (RectTransform)BackgroundMidField?.GetValue(orig);
            }
            else
            {
                var slot = GetSlot(slotIndex);
                if (slot == null || slot.InstanceRoot == null) return null;
                Transform root = slot.InstanceRoot.transform;
                for (int i = 0; i < root.childCount; i++)
                {
                    Transform c = root.GetChild(i);
                    if (slot.Instance != null && c != slot.Instance.transform && c.GetComponent<RectTransform>() != null)
                    {
                        return c as RectTransform;
                    }
                }
                if (slot.Instance != null)
                {
                    return (RectTransform)BackgroundMidField?.GetValue(slot.Instance);
                }
                return null;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Slot of a bar this mod cloned (slot 0 exists only on the online client); -1 for the vanilla P1 bar.</summary>
    internal static int GetSlotForInstance(PlayerHealth health)
    {
        if (health == null) return -1;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] != null && slots[i].Instance == health)
                return i;
        }
        return -1;
    }

    /// <summary>Full hierarchy path of a transform, for diagnostics.</summary>
    internal static string HierarchyPath(Transform t)
    {
        string path = t.name;
        for (Transform p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
        return path;
    }

    internal static void BringToFrontAll()
    {
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i]?.BringToFront();
        }
    }

    internal static void SetVisibleAll(bool visible, bool instant = false)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i]?.SetVisible(visible, instant);
        }
    }

    internal static void DestroySlot(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= slots.Length) return;
        HealthBarSlotInfo slot = slots[slotIndex];
        if (slot?.InstanceRoot != null)
        {
            UnityEngine.Object.Destroy(slot.InstanceRoot);
            slot.InstanceRoot = null;
            slot.Instance = null;
        }
    }

    private const string MarkerObjectName = "CoopRemoteMarker";

    internal static bool IsLocalSlot(int slot)
    {
        int[] mine = Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.LocalAssignedSlots;
        return mine != null && Array.IndexOf(mine, slot) >= 0;
    }

    /// <summary>
    /// Placement index used for a bar's HUD position. On the online client, remote slots (host and guests)
    /// are ranked in ascending slot order and take placements 1, 2, 3 so none lands on the vanilla P1 bar.
    /// Host and local play keep the slot index unchanged.
    /// </summary>
    internal static int PlacementIndexFor(int slot)
    {
        if (!Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient || IsLocalSlot(slot)) return slot;
        int rank = 0;
        for (int i = 0; i < slot; i++)
        {
            if (!IsLocalSlot(i)) rank++;
        }
        return Mathf.Min(rank + 1, slots.Length - 1);
    }

    /// <summary>Marker word for a bar of a player that is not local to this PC: null means no marker.</summary>
    internal static string MarkerWord(int slot)
    {
        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient) return slot == 0 ? "[ANFITRIÓN]" : "[ONLINE]";
        return CoopGameConfig.IsRemoteSlot(slot) ? "[ONLINE]" : null;
    }

    /// <summary>Writes "[MARKER] Name" in the slot's palette color (outline in the palette outline color).</summary>
    internal static void ApplyMarkerStyle(Text label, Outline outline, int slot)
    {
        if (label == null) return;
        string word = MarkerWord(slot);
        if (word == null) return;
        var cfg = CoopGameConfig.Slots[slot];
        string name = string.IsNullOrEmpty(cfg.Name) ? ("P" + (slot + 1)) : cfg.Name;
        var pal = CoopGameConfig.Palette[Mathf.Clamp(cfg.ColorIndex, 0, CoopGameConfig.Palette.Length - 1)];
        string text = word + " " + name;
        if (label.text != text) label.text = text;
        label.color = pal.Color;
        if (outline != null) outline.effectColor = pal.Outline;
    }

    private static void AddRemoteMarker(GameObject root, int slot)
    {
        if (MarkerWord(slot) == null) return;
        var go = new GameObject(MarkerObjectName, typeof(RectTransform), typeof(Text), typeof(Outline));
        go.transform.SetParent(root.transform, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -6f);
        rect.sizeDelta = new Vector2(260f, 22f);
        rect.localScale = Vector3.one;

        Text label = go.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        label.fontSize = 16;
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.UpperCenter;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.raycastTarget = false;

        Outline outline = go.GetComponent<Outline>();
        outline.effectDistance = new Vector2(1.5f, -1.5f);
        ApplyMarkerStyle(label, outline, slot);
    }

    /// <summary>
    /// Creates the health bar of one slot. Returns false when nothing was created: the vanilla bar or the slot's penitent
    /// is not ready yet (CoopPlayers.TickGuestHudRetry retries). Never binds a slot to Core.Logic.Penitent (P1).
    /// </summary>
    internal static bool EnsureCreated(int slotIndex, Penitent penitent)
    {
        if (slotIndex < 0 || slotIndex >= slots.Length) return false;
        // Slot 0 (host P1) gets a clone only on the online client, where the vanilla bar shows this PC's own player.
        if (slotIndex == 0 && !Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient) return false;
        HealthBarSlotInfo slot = slots[slotIndex];

        if (slot.InstanceRoot != null)
        {
            UnityEngine.Object.Destroy(slot.InstanceRoot);
            slot.InstanceRoot = null;
            slot.Instance = null;
        }

        PlayerHealth original = OriginalHealth;
        if (original == null) return false;
        if (penitent == null) return false;

        Canvas canvas = original.GetComponentInParent<Canvas>();
        while (canvas != null && canvas.transform.parent != null)
        {
            Canvas parentCanvas = canvas.transform.parent.GetComponentInParent<Canvas>();
            if (parentCanvas == null) break;
            canvas = parentCanvas;
        }
        Transform cloneParent = canvas != null ? canvas.transform : original.transform.parent;
        Transform originalParent = original.transform.parent;
        GameObject sourceToClone = originalParent != null ? originalParent.gameObject : original.gameObject;

        GameObject cloneObject = UnityEngine.Object.Instantiate(sourceToClone, cloneParent);
        cloneObject.name = $"PlayerHealth_P{slotIndex + 1}";
        HudCloneCleaner.DumpOnce("Health ORIGINAL parent", sourceToClone.transform);
        // Por simetría: que el clon de vida no arrastre una copia de fervor/matraces de P1.
        int stripped = HudCloneCleaner.StripForeign(cloneObject,
            new[] { typeof(PlayerFervour), typeof(PlayerFlask) },
            new[] { typeof(PlayerHealth) });
        if (stripped > 0) DashParryDebugLog.Log($"[HudClone] Health P{slotIndex + 1}: eliminados {stripped} sub-árboles de fervor duplicados.");
        HudCloneCleaner.DumpOnce("Health CLONE (tras limpiar)", cloneObject.transform);
        AddRemoteMarker(cloneObject, slotIndex); // added as the last child so GetDecorationRect still finds the original decoration first
        slot.InstanceRoot = cloneObject;
        slot.Instance = cloneObject.GetComponentInChildren<PlayerHealth>();

        if (slot.Instance != null && LastBarWidthField != null)
        {
            LastBarWidthField.SetValue(slot.Instance, -1f);
        }

        HudFade.PrepareHidden(slot.InstanceRoot);

        RectTransform rect = cloneObject.GetComponent<RectTransform>();
        if (rect != null)
        {
            bool is3Plus = CoopGameConfig.IsHudLayout3Plus;
            // Ancla, posición y escala salen del contexto del jugador (layout guardado + modo 2P / 3-4P).
            CoopPlayerContext.HudPlacement placement = CoopPlayers.Get(PlacementIndexFor(slotIndex)).GetHudPlacement(CoopPlayerContext.HudElement.Health, is3Plus);
            rect.anchorMin = placement.Anchor;
            rect.anchorMax = placement.Anchor;
            rect.pivot = placement.Anchor;
            slot.Scale = placement.Scale;
            slot.AnchoredPosition = placement.Position;

            rect.anchoredPosition = slot.AnchoredPosition;
            rect.localScale = Vector3.one * slot.Scale;
        }

        // Aplicar posición personalizada guardada para P1 si existe (solo si no es 0,0 por defecto)
        if (HudLayoutConfig.Current.isCustomSaved && (HudLayoutConfig.Current.p1_health.x != 0f || HudLayoutConfig.Current.p1_health.y != 0f))
        {
            var p1Rect = P1HealthRect;
            if (p1Rect != null)
            {
                p1Rect.anchoredPosition = HudLayoutConfig.Current.p1_health.Position;
                p1Rect.localScale = Vector3.one * HudLayoutConfig.Current.p1_health.scale;
            }
        }

        OnPenitentReadyMethod.Invoke(slot.Instance, new object[] { penitent });

        if (slot.Instance != null)
        {
            slot.Instance.enabled = true;
            var driver = cloneObject.GetComponent<CoopHealthBarDriver>();
            if (driver == null) driver = cloneObject.AddComponent<CoopHealthBarDriver>();
            driver.Init(slotIndex, slot.Instance);
            driver.SetMarker(cloneObject.transform.Find(MarkerObjectName)?.GetComponent<Text>());

            if (CalculateHealthBarSizeMethod != null) CalculateHealthBarSizeMethod.Invoke(slot.Instance, null);
            if (CalculateHealthBarMethod != null) CalculateHealthBarMethod.Invoke(slot.Instance, null);
            if (CalculateLossBarMethod != null) CalculateLossBarMethod.Invoke(slot.Instance, null);

            // Asegurar que la barra de vida y de pérdida comiencen 100% llenas de forma inmediata
            FieldInfo hField = Reflect.Field(typeof(PlayerHealth), "health");
            FieldInfo lField = Reflect.Field(typeof(PlayerHealth), "loss");
            float targetRatio = 1f;
            if (RemoteHudSource.UsesHostVitals)
            {
                if (RemoteHudSource.TryLife(slotIndex, out float curLife, out float maxLife) && maxLife > 0f) targetRatio = curLife / maxLife;
            }
            else if (penitent.Stats?.Life != null && penitent.Stats.Life.Final > 0f)
            {
                targetRatio = penitent.Stats.Life.Current / penitent.Stats.Life.Final;
            }

            Image hImg = hField?.GetValue(slot.Instance) as Image;
            Image lImg = lField?.GetValue(slot.Instance) as Image;
            if (hImg != null) hImg.fillAmount = targetRatio;
            if (lImg != null) lImg.fillAmount = targetRatio;
        }

        // Bars start transparent (PrepareHidden). The fade sync only reveals on a visibility change, so a bar created
        // after the last change would stay invisible: reveal it now when the vanilla HUD is already showing.
        if (Player2HudFadeSync.ShouldP2HudBeVisible()) slot.SetVisible(true, instant: true);

        CanvasGroup rootGroup = cloneObject.GetComponent<CanvasGroup>();
        float rootAlpha = rootGroup != null ? rootGroup.alpha : -1f;
        string canvasName = canvas != null ? canvas.name : "none";
        bool penitentIsRegistry = penitent == CoopPlayerRegistry.GetPenitent(slotIndex);
        DashParryDebugLog.Log($"[HudClone] Health P{slotIndex + 1} recreated: path={HierarchyPath(cloneObject.transform)}, canvas={canvasName}, alpha={rootAlpha:0.00}, penitentIsRegistry={penitentIsRegistry}");
        return true;
    }
}

// Driver propio de la barra de vida clonada (P2-P4). Se ejecuta en LateUpdate (después del Update
// vanilla/parcheado) y escribe el relleno directamente desde las stats del jugador dueño, de modo
// que la barra siempre refleja la vida real aunque el PlayerHealth clon esté desactivado, su
// _damageTimeElapsed quede desincronizado o una capa quede mal ordenada.
internal sealed class CoopHealthBarDriver : MonoBehaviour
{
    private static readonly FieldInfo HealthField = Reflect.Field(typeof(PlayerHealth), "health");
    private static readonly FieldInfo LossField = Reflect.Field(typeof(PlayerHealth), "loss");

    private int slotIndex;
    private PlayerHealth health;
    private Image healthImg;
    private Image lossImg;
    private float lossHoldTimer;
    private float lastTarget = 1f;
    private Text marker;
    private string lastMarkerWord = "";
    private string lastMarkerName = "";

    internal void SetMarker(Text label)
    {
        marker = label;
        lastMarkerWord = "";
        lastMarkerName = "";
    }

    /// <summary>Keeps the marker text in step with the slot's name (cosmetics can arrive after the bar).</summary>
    private void RefreshMarker()
    {
        if (marker == null) return;
        string word = CoopHealthBars.MarkerWord(slotIndex);
        string name = CoopGameConfig.Slots[slotIndex].Name;
        if (word == lastMarkerWord && name == lastMarkerName) return;
        lastMarkerWord = word;
        lastMarkerName = name;
        CoopHealthBars.ApplyMarkerStyle(marker, marker.GetComponent<Outline>(), slotIndex);
    }

    /// <summary>Compact state (fill, alpha, active) for the host's per-second HUD diagnostics.</summary>
    internal string DebugState()
    {
        CanvasGroup group = GetComponent<CanvasGroup>();
        float alpha = group != null ? group.alpha : -1f;
        float fill = healthImg != null ? healthImg.fillAmount : -1f;
        return $"fill={fill:0.00} alpha={alpha:0.00} active={gameObject.activeInHierarchy}";
    }

    internal void Init(int slot, PlayerHealth instance)
    {
        slotIndex = slot;
        health = instance;
        healthImg = HealthField?.GetValue(instance) as Image;
        lossImg = LossField?.GetValue(instance) as Image;
        EnforceLayerOrder();
    }

    // La barra de pérdida va detrás de la de vida, ambas delante del fondo.
    private void EnforceLayerOrder()
    {
        if (healthImg == null || lossImg == null) return;
        if (healthImg.transform.parent == lossImg.transform.parent
            && healthImg.transform.GetSiblingIndex() < lossImg.transform.GetSiblingIndex())
        {
            int hi = healthImg.transform.GetSiblingIndex();
            int li = lossImg.transform.GetSiblingIndex();
            lossImg.transform.SetSiblingIndex(hi);
            healthImg.transform.SetSiblingIndex(li);
        }
    }

    private void LateUpdate()
    {
        if (health == null || healthImg == null) return;
        float target;
        if (RemoteHudSource.UsesHostVitals)
        {
            // Online client: a remote player has no local Penitent; its bar follows the host's vitals (ClientVitals).
            // Visibility is left to Player2HudFadeSync, the same controller that shows the host's guest bars.
            if (!RemoteHudSource.TryLife(slotIndex, out float cur, out float max) || max <= 0f) return;
            target = Mathf.Clamp01(cur / max);
            RefreshMarker();
            if (!health.enabled) health.enabled = true;
            if (!healthImg.enabled) healthImg.enabled = true;
            if (lossImg != null && !lossImg.enabled) lossImg.enabled = true;
        }
        else
        {
            Penitent p = CoopPlayerRegistry.GetPenitent(slotIndex);
            if (p == null || p.Stats == null || p.Stats.Life == null || p.Stats.Life.Final <= 0f) return;

            if (!health.enabled) health.enabled = true;
            if (!healthImg.enabled) healthImg.enabled = true;
            if (lossImg != null && !lossImg.enabled) lossImg.enabled = true;

            target = Mathf.Clamp01(p.Stats.Life.Current / p.Stats.Life.Final);
        }
        float dt = Time.unscaledDeltaTime;

        // Vida: baja rápido, sube rápido.
        healthImg.fillAmount = Mathf.MoveTowards(healthImg.fillAmount, target, 1.6f * dt);
        if (Mathf.Abs(healthImg.fillAmount - target) < 0.002f) healthImg.fillAmount = target;

        // Pérdida: se queda un instante y luego cae hacia la vida actual.
        if (lossImg != null)
        {
            if (target < lastTarget - 0.0001f) lossHoldTimer = 0.35f;
            if (lossImg.fillAmount < target)
            {
                lossImg.fillAmount = target;
            }
            else if (lossHoldTimer > 0f)
            {
                lossHoldTimer -= dt;
            }
            else
            {
                lossImg.fillAmount = Mathf.MoveTowards(lossImg.fillAmount, target, 0.5f * dt);
            }
        }
        lastTarget = target;
    }
}

// Facade compatible con todo el código existente de Player2HealthBar
internal static class Player2HealthBar
{
    internal static float Scale
    {
        get => CoopHealthBars.GetSlot(1).Scale;
        set => CoopHealthBars.GetSlot(1).Scale = value;
    }

    internal static Vector2 AnchoredPosition
    {
        get => CoopHealthBars.GetSlot(1).AnchoredPosition;
        set => CoopHealthBars.GetSlot(1).AnchoredPosition = value;
    }

    internal static PlayerHealth Instance => CoopHealthBars.GetSlot(1)?.Instance;
    internal static RectTransform CloneRect => CoopHealthBars.GetSlot(1)?.CloneRect;

    internal static void BringToFront() => CoopHealthBars.BringToFrontAll();
    internal static void SetVisible(bool visible, bool instant = false) => CoopHealthBars.SetVisibleAll(visible, instant);
    internal static void EnsureCreated(Penitent p2) => CoopHealthBars.EnsureCreated(1, p2);
}

[HarmonyPatch(typeof(PlayerHealth), "OnPenitentReady")]
internal static class PlayerHealth_OnPenitentReady_P2_Patch
{
    private static void Prefix(PlayerHealth __instance, ref Penitent penitent)
    {
        int slot = CoopHealthBars.GetSlotForInstance(__instance);
        if (slot > 0)
        {
            Penitent p = CoopPlayerRegistry.GetPenitent(slot);
            if (p != null)
            {
                penitent = p;
            }
        }
    }
}

[HarmonyPatch(typeof(PlayerHealth), "BarTarget", MethodType.Getter)]
internal static class PlayerHealth_BarTarget_P2_Patch
{
    private static void Postfix(PlayerHealth __instance, ref float __result)
    {
        int slot = CoopHealthBars.GetSlotForInstance(__instance);
        if (slot < 0)
        {
            return;
        }
        __result = (RemoteHudSource.TryLife(slot, out float current, out float final) && final > 0f)
            ? (current / final)
            : 0f;
    }
}

[HarmonyPatch(typeof(PlayerHealth), "CalculateHealthBarSize")]
internal static class PlayerHealth_CalculateHealthBarSize_P2_Patch
{
    private static readonly FieldInfo LastBarWidthField = Reflect.Field(typeof(PlayerHealth), "lastBarWidth");
    private static readonly FieldInfo BackgroundStartSizeField = Reflect.Field(typeof(PlayerHealth), "backgroundStartSize");
    private static readonly FieldInfo EndFillSizeField = Reflect.Field(typeof(PlayerHealth), "endFillSize");
    private static readonly FieldInfo BackgroundMidField = Reflect.Field(typeof(PlayerHealth), "backgroundMid");
    private static readonly FieldInfo HealthTransformField = Reflect.Field(typeof(PlayerHealth), "healthTransform");
    private static readonly FieldInfo LossTransformField = Reflect.Field(typeof(PlayerHealth), "lossTransform");
    private static readonly FieldInfo BackgroundFillTransformField = Reflect.Field(typeof(PlayerHealth), "backgroundFillTransform");

    private static bool Prefix(PlayerHealth __instance)
    {
        int slot = CoopHealthBars.GetSlotForInstance(__instance);
        if (slot < 0)
        {
            return true;
        }
        if (!RemoteHudSource.TryLife(slot, out _, out float final))
        {
            return false;
        }

        float lastBarWidth = (float)LastBarWidthField.GetValue(__instance);
        if (final == lastBarWidth)
        {
            return false;
        }
        LastBarWidthField.SetValue(__instance, final);

        float backgroundStartSize = (float)BackgroundStartSizeField.GetValue(__instance);
        float endFillSize = (float)EndFillSizeField.GetValue(__instance);
        float num = Mathf.Max(final - backgroundStartSize - endFillSize, 0f);

        RectTransform backgroundMid = (RectTransform)BackgroundMidField.GetValue(__instance);
        RectTransform healthTransform = (RectTransform)HealthTransformField.GetValue(__instance);
        RectTransform lossTransform = (RectTransform)LossTransformField.GetValue(__instance);
        RectTransform backgroundFillTransform = (RectTransform)BackgroundFillTransformField.GetValue(__instance);

        backgroundMid.sizeDelta = new Vector2(num, backgroundMid.sizeDelta.y);
        lossTransform.sizeDelta = new Vector2(final, lossTransform.sizeDelta.y);
        healthTransform.sizeDelta = new Vector2(final, healthTransform.sizeDelta.y);
        backgroundFillTransform.sizeDelta = new Vector2(final, healthTransform.sizeDelta.y);
        return false;
    }
}

[HarmonyPatch(typeof(PlayerHealth), "CalculateLossBar")]
internal static class PlayerHealth_CalculateLossBar_P2_Patch
{
    private static readonly FieldInfo LossField = Reflect.Field(typeof(PlayerHealth), "loss");
    private static readonly FieldInfo CurveField = Reflect.Field(typeof(PlayerHealth), "HealthLossAnimationCurve");
    private static readonly FieldInfo DamageTimeElapsedField = Reflect.Field(typeof(PlayerHealth), "_damageTimeElapsed");

    private static bool Prefix(PlayerHealth __instance)
    {
        int slot = CoopHealthBars.GetSlotForInstance(__instance);
        if (slot < 0)
        {
            return true;
        }
        if (!RemoteHudSource.TryLife(slot, out float current, out float max))
        {
            return false;
        }

        float target = current / max;
        Image loss = (Image)LossField.GetValue(__instance);
        if (loss != null && !Mathf.Approximately(loss.fillAmount, target))
        {
            float elapsed = (float)DamageTimeElapsedField.GetValue(__instance) + Time.deltaTime;
            DamageTimeElapsedField.SetValue(__instance, elapsed);
            AnimationCurve curve = (AnimationCurve)CurveField.GetValue(__instance);
            if (curve != null)
            {
                loss.fillAmount = Mathf.Lerp(loss.fillAmount, target, curve.Evaluate(elapsed));
            }
        }
        return false;
    }
}

[HarmonyPatch(typeof(PlayerHealth), "CalculateHealthBar")]
internal static class PlayerHealth_CalculateHealthBar_P2_Patch
{
    private static readonly FieldInfo HealthField = Reflect.Field(typeof(PlayerHealth), "health");
    private static readonly FieldInfo SpeedField = Reflect.Field(typeof(PlayerHealth), "speed");
    private static readonly FieldInfo DamageTimeElapsedField = Reflect.Field(typeof(PlayerHealth), "_damageTimeElapsed");

    private static bool Prefix(PlayerHealth __instance)
    {
        int slot = CoopHealthBars.GetSlotForInstance(__instance);
        if (slot < 0)
        {
            return true;
        }
        if (!RemoteHudSource.TryLife(slot, out float current, out float max))
        {
            return false;
        }

        float target = current / max;
        Image health = (Image)HealthField.GetValue(__instance);
        if (health != null && !Mathf.Approximately(health.fillAmount, target))
        {
            float elapsed = (float)DamageTimeElapsedField.GetValue(__instance) + Time.deltaTime;
            DamageTimeElapsedField.SetValue(__instance, elapsed);
            float speed = (float)SpeedField.GetValue(__instance);
            health.fillAmount = Mathf.Lerp(health.fillAmount, target, elapsed * speed);
        }
        return false;
    }
}
