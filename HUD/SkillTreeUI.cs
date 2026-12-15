using Gameplay.GameControllers.Penitent;
using Framework.Managers;
using Gameplay.UI.Others.MenuLogic;
using Gameplay.UI.Others.UIGameLogic;
using HarmonyLib;
using Rewired;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal;

// Fase 1 / Ronda 88 — Skill Tree UI sombra P2 (pestaña Habilidades y Santuario Mea Culpa).
// Sincroniza visualmente nodos desbloqueados, nivel de Mea Culpa, lágrimas de enmienda (Purge),
// botón de compra (buttonUnlock) y desbloqueo de habilidades propio de P2.
internal static class SkillTreeUIHelper
{
    internal static readonly FieldInfo UnlockMaskField = Reflect.Field(typeof(NewInventory_LayoutSkill), "unlockMask");
    internal static readonly FieldInfo TimePressingField = Reflect.Field(typeof(NewInventory_LayoutSkill), "timePressingUnlock");
    internal static readonly FieldInfo TimeToUnlockField = Reflect.Field(typeof(NewInventory_LayoutSkill), "timeToUnlockSKill");
    internal static readonly FieldInfo CachedSkillsField = Reflect.Field(typeof(NewInventory_LayoutSkill), "cachedSkills");
    internal static readonly FieldInfo CurrentSelectedField = Reflect.Field(typeof(NewInventory_LayoutSkill), "currentSelected");
    internal static readonly FieldInfo InEditModeField = Reflect.Field(typeof(NewInventory_LayoutSkill), "inEditMode");
    private static readonly FieldInfo CurrentLayoutField = Reflect.Field(typeof(NewInventoryWidget), "currentLayout");
    internal static readonly FieldInfo PurgeControlField = Reflect.Field(typeof(NewInventory_LayoutSkill), "purgeControl");
    internal static readonly FieldInfo PurgeTextField = Reflect.Field(typeof(PlayerPurgePoints), "text");
    internal static readonly FieldInfo MaxTierField = Reflect.Field(typeof(NewInventory_LayoutSkill), "maxTier");
    internal static readonly FieldInfo RewiredField = Reflect.Field(typeof(NewInventory_LayoutSkill), "rewired");
    internal static readonly FieldInfo LoadingFxField = Reflect.Field(typeof(NewInventory_LayoutSkill), "_loadingPurchaseFxEvent");
    internal static readonly MethodInfo PlayLoadingFxMethod = Reflect.Method(typeof(NewInventory_LayoutSkill), "PlayLoadingPurchaseFx");
    internal static readonly MethodInfo StopLoadingFxMethod = Reflect.Method(typeof(NewInventory_LayoutSkill), "StopLoadingPurchaseFx");
    internal static readonly FieldInfo SoundUnlockField = Reflect.Field(typeof(NewInventory_LayoutSkill), "soundUnlockSkill");
    internal static readonly MethodInfo UpdateAllSkillsMethod = Reflect.Method(typeof(NewInventory_LayoutSkill), "UpdateAllSKills");
    internal static readonly MethodInfo SelectSkillMethod = Reflect.Method(typeof(NewInventory_LayoutSkill), "SelectSkill");
    internal static readonly FieldInfo DescriptionButtonUnlockField = Reflect.Field(typeof(NewInventory_Description), "buttonUnlock");
    internal static readonly FieldInfo LayoutDescriptionField = Reflect.Field(typeof(NewInventory_LayoutSkill), "description");

    // Diagnóstico de calibración del árbol: rects de pantalla (píxeles, origen abajo-izquierda) del panel de descripción y de nodos clave
    internal static void LogTreeRects(NewInventory_LayoutSkill layout)
    {
        if (Main.CoopLocal == null || layout == null) return;

        var cachedSkills = CachedSkillsField.GetValue(layout) as List<NewInventory_Skill>;
        var desc = LayoutDescriptionField?.GetValue(layout) as NewInventory_Description;

        Blasphemous.ModdingAPI.ModLog.Info($"[TreeRects] Screen={Screen.width}x{Screen.height}", Main.CoopLocal);
        Blasphemous.ModdingAPI.ModLog.Info(FormatTreeRect("DESCRIPCION", desc != null ? desc.transform : null), Main.CoopLocal);

        string[] ids = { "COMBO_1", "LUNGE_1", SwordElementalUpgrades.SkillVeneno1, SwordElementalUpgrades.SkillSangrado1, SwordElementalUpgrades.SkillElectrico1, SwordElementalUpgrades.SkillMaldicion1 };
        foreach (string id in ids)
        {
            NewInventory_Skill node = cachedSkills?.Find(s => s != null && s.GetSkillId() == id);
            Blasphemous.ModdingAPI.ModLog.Info(FormatTreeRect(id, node != null ? node.transform : null), Main.CoopLocal);
        }
    }

    private static string FormatTreeRect(string name, Transform t)
    {
        RectTransform rt = t as RectTransform;
        if (rt == null) return $"[TreeRects] {name}: no encontrado";

        Vector3[] corners = new Vector3[4];
        rt.GetWorldCorners(corners); // orden: abajo-izq, arriba-izq, arriba-der, abajo-der

        Canvas canvas = rt.GetComponentInParent<Canvas>();
        Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;
        Vector2 bl = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
        Vector2 tr = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);

        string mode = canvas != null ? canvas.renderMode.ToString() : "sin Canvas";
        return $"[TreeRects] {name}: BL=({bl.x:F0},{bl.y:F0}) TR=({tr.x:F0},{tr.y:F0}) size={tr.x - bl.x:F0}x{tr.y - bl.y:F0} renderMode={mode}";
    }

    internal static bool CanUnlockNoPointsP2(string skillId)
    {
        if (string.IsNullOrEmpty(skillId) || Core.SkillManager == null) return false;
        var skill = Core.SkillManager.GetSkill(skillId);
        int activeIdx = Player2MenuView.ActivePlayerIndex;
        if (skill == null || Player2SkillManager.IsUnlocked(activeIdx, skillId)) return false;
        Penitent activePenitent = CoopPlayerRegistry.GetPenitent(activeIdx);
        float mea = activePenitent != null ? activePenitent.Stats.MeaCulpa.Final : 0f;
        if (mea < skill.tier) return false;
        string parent = skill.GetParentSkill();
        if (!string.IsNullOrEmpty(parent) && !Player2SkillManager.IsUnlocked(activeIdx, parent)) return false;
        return true;
    }

    internal static bool CanUnlockWithPointsP2(string skillId)
    {
        if (!CanUnlockNoPointsP2(skillId)) return false;
        var skill = Core.SkillManager.GetSkill(skillId);
        int activeIdx = Player2MenuView.ActivePlayerIndex;
        Penitent activePenitent = CoopPlayerRegistry.GetPenitent(activeIdx);
        if (skill == null || activePenitent == null || activePenitent.Stats == null || activePenitent.Stats.Purge == null) return false;
        float currentPurge = Mathf.Clamp(activePenitent.Stats.Purge.Current, 0f, 9999999f);
        return currentPurge >= skill.cost;
    }

    internal static bool IsInAltarEditMode(NewInventoryWidget widget)
    {
        if (widget == null || CurrentLayoutField == null || InEditModeField == null) return false;
        if (CurrentLayoutField.GetValue(widget) is NewInventory_LayoutSkill skillLayout && skillLayout != null)
        {
            return (bool)InEditModeField.GetValue(skillLayout);
        }
        return false;
    }

    internal static void InvokeLoadingFx(NewInventory_LayoutSkill layout, bool play)
    {
        if (layout == null || LoadingFxField == null) return;
        MethodInfo method = play ? PlayLoadingFxMethod : StopLoadingFxMethod;
        if (method == null) return;
        object ev = LoadingFxField.GetValue(layout);
        object[] args = new object[] { ev };
        method.Invoke(layout, args);
        if (args[0] != null)
        {
            LoadingFxField.SetValue(layout, args[0]);
        }
    }

    internal static void RefreshP2PurgeDisplay(NewInventory_LayoutSkill instance)
    {
        MenuPurgeDisplaySync.RefreshAllMenuPurgeCounters();

        if (instance == null || PurgeControlField == null)
        {
            return;
        }
        var purgeControl = PurgeControlField.GetValue(instance) as PlayerPurgePoints;
        if (purgeControl != null)
        {
            purgeControl.RefreshPoints(false);
        }
    }
}

[HarmonyPatch(typeof(NewInventory_LayoutSkill), "ShowLayout")]
internal static class SkillLayout_ShowLayout_P2_Patch
{
    private static void Prefix(NewInventoryWidget.TabType tabType)
    {
        if (tabType == NewInventoryWidget.TabType.Abilities)
        {
            Player2StatsSync.ReconcileMeaCulpaAcrossPlayers();
        }
    }

    private static void Postfix(NewInventory_LayoutSkill __instance, NewInventoryWidget.TabType tabType, bool editMode)
    {
        if (tabType != NewInventoryWidget.TabType.Abilities)
        {
            return;
        }

        MenuPurgeDisplaySync.RefreshAllMenuPurgeCounters();

        if (CoopGameConfig.EnableElementalUpgrades)
        {
            SwordElementalUpgrades.EnsureSkillTreeNodesInjected(__instance);
        }

        SwordElementalUpgrades.ApplyDescPanelTransform(SkillTreeUIHelper.LayoutDescriptionField?.GetValue(__instance) as NewInventory_Description);
        SkillTreeUIHelper.LogTreeRects(__instance);

        Player2StatsSync.ReconcileMeaCulpaAcrossPlayers();

        var maxTier = SkillTreeUIHelper.MaxTierField?.GetValue(__instance) as Text;
        int activeIdx = Player2MenuView.ActivePlayerIndex;
        Penitent activePenitent = activeIdx > 0 ? CoopPlayerRegistry.GetPenitent(activeIdx) : Core.Logic?.Penitent;
        float mea = activeIdx > 0 && activePenitent != null
            ? activePenitent.Stats.MeaCulpa.Final
            : (Core.SkillManager != null ? Core.SkillManager.GetCurrentMeaCulpa() : 0f);
        if (maxTier != null)
        {
            maxTier.text = ((int)mea).ToString();
        }

        if (Main.CoopLocal != null)
        {
            float ownerPurge = (activePenitent?.Stats?.Purge != null) ? activePenitent.Stats.Purge.Current : -1f;
            Blasphemous.ModdingAPI.ModLog.Info($"[SkillTree] ShowLayout owner=P{activeIdx + 1} editMode={editMode} meaCulpa={mea:F0} purge={ownerPurge:F0}", Main.CoopLocal);
        }

        if (Player2MenuView.IsSkillP2View)
        {
            SkillTreeUIHelper.RefreshP2PurgeDisplay(__instance);
            SkillTreeUIHelper.UpdateAllSkillsMethod?.Invoke(__instance, null);
            int curSelected = (int)SkillTreeUIHelper.CurrentSelectedField.GetValue(__instance);
            if (curSelected >= 0)
            {
                SkillTreeUIHelper.SelectSkillMethod?.Invoke(__instance, new object[] { curSelected, false });
            }
        }
    }
}

[HarmonyPatch(typeof(NewInventory_Description), "SetKill")]
internal static class SkillDescription_SetKill_P2_Patch
{
    private static void Postfix(NewInventory_Description __instance, string skillId, bool editmode)
    {
        SwordElementalUpgrades.ApplyDescriptionTextScale(__instance);

        if (!Player2MenuView.IsSkillP2View) return;
        var buttonUnlock = SkillTreeUIHelper.DescriptionButtonUnlockField?.GetValue(__instance) as GameObject;
        if (buttonUnlock != null)
        {
            buttonUnlock.SetActive(editmode && SkillTreeUIHelper.CanUnlockWithPointsP2(skillId));
        }
    }
}

[HarmonyPatch(typeof(NewInventory_Description), "SetObject")]
internal static class SkillDescription_SetObject_TextScale_Patch
{
    private static void Postfix(NewInventory_Description __instance)
    {
        SwordElementalUpgrades.ApplyDescriptionTextScale(__instance);
    }
}

[HarmonyPatch(typeof(NewInventory_LayoutSkill), "Update")]
internal static class SkillLayout_Update_P2_Patch
{
    private static bool Prefix(NewInventory_LayoutSkill __instance)
    {
        SwordElementalUpgrades.MarkSkillLayoutActive(__instance);

        if (CoopGameConfig.EnableElementalUpgrades)
        {
            SwordElementalUpgrades.HandleSkillTreeShortcuts(__instance);
        }

        // Editor HUD/Árbol (F7) abierto: el menú no recibe input (P1 vanilla ni P2)
        if (HudLayoutDebugEditor.IsOpen) return false;

        bool inEditMode = (bool)SkillTreeUIHelper.InEditModeField.GetValue(__instance);
        if (!inEditMode) return false;

        var cachedSkills = SkillTreeUIHelper.CachedSkillsField.GetValue(__instance) as List<NewInventory_Skill>;
        int currentSelected = (int)SkillTreeUIHelper.CurrentSelectedField.GetValue(__instance);
        if (cachedSkills == null || currentSelected < 0 || currentSelected >= cachedSkills.Count) return false;

        int activeIdx = Player2MenuView.ActivePlayerIndex;
        bool isGuestView = activeIdx > 0;
        string skillId = cachedSkills[currentSelected].GetSkillId();
        bool canUnlock = isGuestView
            ? SkillTreeUIHelper.CanUnlockWithPointsP2(skillId)
            : (Core.SkillManager != null && Core.SkillManager.CanUnlockSkill(skillId));

        float timePressing = (float)SkillTreeUIHelper.TimePressingField.GetValue(__instance);
        float timeToUnlock = (float)SkillTreeUIHelper.TimeToUnlockField.GetValue(__instance);
        var unlockMask = SkillTreeUIHelper.UnlockMaskField.GetValue(__instance) as Image;
        Player rewired = SkillTreeUIHelper.RewiredField.GetValue(__instance) as Player;
        if (rewired == null)
        {
            rewired = ReInput.players.GetPlayer(0);
            SkillTreeUIHelper.RewiredField.SetValue(__instance, rewired);
        }

        if (canUnlock)
        {
            bool ownerUsesKb = (activeIdx == Player2Input.ActiveKeyboardPlayerIndex);
            bool rewiredBuy = rewired != null && (rewired.GetButton(52) || rewired.GetButton(50));
            bool ownerAttack = Player2Input.GetAttackHeld(activeIdx);
            bool ownerJump = Player2Input.GetJumpHeld(activeIdx);
            bool ownerEnter = ownerUsesKb && (Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter) || Input.GetKey(KeyCode.Space));
            bool holdingBuy = rewiredBuy || ownerAttack || ownerJump || ownerEnter;

            if (holdingBuy)
            {
                timePressing += Time.unscaledDeltaTime;
                SkillTreeUIHelper.TimePressingField.SetValue(__instance, timePressing);
                SkillTreeUIHelper.InvokeLoadingFx(__instance, play: true);
                if (timePressing >= timeToUnlock)
                {
                    SkillTreeUIHelper.TimePressingField.SetValue(__instance, 0f);
                    bool unlocked = false;
                    if (!isGuestView)
                    {
                        unlocked = Core.SkillManager != null && Core.SkillManager.UnlockSkill(skillId);
                        if (unlocked && Main.CoopLocal != null)
                        {
                            Blasphemous.ModdingAPI.ModLog.Info($"[SkillTree] P1 unlocked '{skillId}'", Main.CoopLocal);
                        }
                    }
                    else
                    {
                        Penitent activePenitent = CoopPlayerRegistry.GetPenitent(activeIdx);
                        var skill = Core.SkillManager != null ? Core.SkillManager.GetSkill(skillId) : null;
                        float cost = skill != null ? skill.cost : 0f;
                        if (activePenitent != null && activePenitent.Stats != null && activePenitent.Stats.Purge != null)
                        {
                            float currentPurge = Mathf.Clamp(activePenitent.Stats.Purge.Current, 0f, 9999999f);
                            if (currentPurge >= cost)
                            {
                                activePenitent.Stats.Purge.Current = Mathf.Max(0f, currentPurge - cost);
                            }
                        }
                        Player2SkillManager.SetUnlocked(activeIdx, skillId, true);
                        Player2SkillManager.Persist();
                        if (CoopGameConfig.EnableElementalUpgrades && SwordElementalUpgrades.IsElementalSkill(skillId))
                        {
                            SwordElementalUpgrades.GrantMatchingHeartOnUnlock(skillId, isPlayer2: true, playerIndex: activeIdx);
                        }
                        if (activePenitent != null)
                        {
                            Player2StatsSync.SaveCurrentVitals(activePenitent, activeIdx);
                        }
                        unlocked = true;
                        if (Main.CoopLocal != null)
                        {
                            Blasphemous.ModdingAPI.ModLog.Info($"[SkillTree] P{activeIdx + 1} unlocked '{skillId}'", Main.CoopLocal);
                        }
                    }

                    if (unlocked)
                    {
                        SkillTreeUIHelper.RefreshP2PurgeDisplay(__instance);
                        SkillTreeUIHelper.UpdateAllSkillsMethod?.Invoke(__instance, null);
                        SkillTreeUIHelper.SelectSkillMethod?.Invoke(__instance, new object[] { currentSelected, false });
                        string snd = (string)SkillTreeUIHelper.SoundUnlockField.GetValue(__instance);
                        if (Core.Audio != null && !string.IsNullOrEmpty(snd)) Core.Audio.PlayOneShot(snd);
                        SkillTreeUIHelper.InvokeLoadingFx(__instance, play: false);
                    }
                }
            }
            else
            {
                if (timePressing > 0f) SkillTreeUIHelper.InvokeLoadingFx(__instance, play: false);
                SkillTreeUIHelper.TimePressingField.SetValue(__instance, 0f);
            }
        }
        else
        {
            if (timePressing > 0f) SkillTreeUIHelper.InvokeLoadingFx(__instance, play: false);
            SkillTreeUIHelper.TimePressingField.SetValue(__instance, 0f);
        }

        if (unlockMask != null)
        {
            float cur = (float)SkillTreeUIHelper.TimePressingField.GetValue(__instance);
            unlockMask.fillAmount = cur / timeToUnlock;
        }
        return false;
    }
}

[HarmonyPatch(typeof(NewInventory_Skill), "UpdateStatus")]
internal static class SkillItem_UpdateStatus_P2_Patch
{
    private static readonly FieldInfo SkillIdField = Reflect.Field(typeof(NewInventory_Skill), "skill");
    private static readonly FieldInfo BackLockedField = Reflect.Field(typeof(NewInventory_Skill), "backgorundLocked");
    private static readonly FieldInfo BackUnlockedField = Reflect.Field(typeof(NewInventory_Skill), "backgorundUnLocked");
    private static readonly FieldInfo BackEnabledField = Reflect.Field(typeof(NewInventory_Skill), "backgorundEnabled");
    private static readonly FieldInfo SkillImageField = Reflect.Field(typeof(NewInventory_Skill), "skillImage");
    private static readonly FieldInfo TierTextField = Reflect.Field(typeof(NewInventory_Skill), "tierText");
    private static readonly FieldInfo DisabledColorField = Reflect.Field(typeof(NewInventory_Skill), "disabledColor");

    private static bool Prefix(NewInventory_Skill __instance)
    {
        string skillId = (string)SkillIdField.GetValue(__instance);
        bool isP2View = Player2MenuView.IsSkillP2View;
        bool isElemental = CoopGameConfig.EnableElementalUpgrades && SwordElementalUpgrades.IsElementalSkill(skillId);

        // Nodos vanilla para P1: intactos al flujo original del juego
        if (!isP2View && !isElemental) return true;

        var backLocked = BackLockedField.GetValue(__instance) as GameObject;
        var backUnlocked = BackUnlockedField.GetValue(__instance) as GameObject;
        var backEnabled = BackEnabledField.GetValue(__instance) as GameObject;
        var skillImage = SkillImageField.GetValue(__instance) as Image;
        var tierText = TierTextField.GetValue(__instance) as Text;
        var disabledColor = (Color)DisabledColorField.GetValue(__instance);

        var skill = Core.SkillManager.GetSkill(skillId);
        if (backLocked != null) backLocked.SetActive(false);
        if (backUnlocked != null) backUnlocked.SetActive(false);
        if (backEnabled != null) backEnabled.SetActive(false);
        if (tierText != null) tierText.text = "";

        if (skillImage != null && skill != null) skillImage.sprite = skill.smallImage;

        int activeIdx = Player2MenuView.ActivePlayerIndex;
        Penitent activePenitent = CoopPlayerRegistry.GetPenitent(activeIdx);

        bool isUnlocked = isP2View
            ? Player2SkillManager.IsUnlocked(activeIdx, skillId)
            : (Core.SkillManager != null && Core.SkillManager.IsSkillUnlocked(skillId));

        bool canUnlock = false;
        if (!isUnlocked && skill != null)
        {
            float mea = isP2View && activePenitent != null
                ? activePenitent.Stats.MeaCulpa.Final
                : (Core.SkillManager != null ? Core.SkillManager.GetCurrentMeaCulpa() : 1f);

            if (mea >= skill.tier)
            {
                string parent = skill.GetParentSkill();
                if (string.IsNullOrEmpty(parent))
                {
                    canUnlock = true;
                }
                else
                {
                    canUnlock = isP2View
                        ? Player2SkillManager.IsUnlocked(activeIdx, parent)
                        : (Core.SkillManager != null && Core.SkillManager.IsSkillUnlocked(parent));
                }
            }
        }

        bool isLocked = false;
        if (isUnlocked)
        {
            if (backUnlocked != null) backUnlocked.SetActive(true);
            if (skillImage != null && skill != null) skillImage.sprite = skill.smallImageBuyed;
        }
        else if (canUnlock)
        {
            if (backEnabled != null) backEnabled.SetActive(true);
        }
        else
        {
            if (tierText != null && skill != null)
            {
                tierText.text = skill.tier.ToString();
                tierText.color = disabledColor;
            }
            isLocked = true;
        }
        if (backLocked != null) backLocked.SetActive(isLocked);
        if (skillImage != null) skillImage.gameObject.SetActive(!isLocked);
        return false;
    }
}

[HarmonyPatch(typeof(NewInventory_Skill), "SetFocus")]
internal static class SkillItem_SetFocus_P2_Patch
{
    private static readonly FieldInfo SkillIdField = Reflect.Field(typeof(NewInventory_Skill), "skill");
    private static readonly FieldInfo FocusField = Reflect.Field(typeof(NewInventory_Skill), "focus");
    private static readonly FieldInfo CostField = Reflect.Field(typeof(NewInventory_Skill), "cost");
    private static readonly FieldInfo CostTextField = Reflect.Field(typeof(NewInventory_Skill), "costText");
    private static readonly FieldInfo NormalColorField = Reflect.Field(typeof(NewInventory_Skill), "nomalColor");
    private static readonly FieldInfo DisabledColorField = Reflect.Field(typeof(NewInventory_Skill), "disabledColor");

    private static bool Prefix(NewInventory_Skill __instance, bool bFocus, bool editMode)
    {
        if (!Player2MenuView.IsSkillP2View) return true;
        string skillId = (string)SkillIdField.GetValue(__instance);
        var focus = FocusField.GetValue(__instance) as GameObject;
        var cost = CostField.GetValue(__instance) as GameObject;
        var costText = CostTextField.GetValue(__instance) as Text;
        var normalColor = (Color)NormalColorField.GetValue(__instance);
        var disabledColor = (Color)DisabledColorField.GetValue(__instance);

        int activeIdx = Player2MenuView.ActivePlayerIndex;
        var skill = Core.SkillManager.GetSkill(skillId);
        bool canNoPoints = SkillTreeUIHelper.CanUnlockNoPointsP2(skillId);
        bool showCost = bFocus && !Player2SkillManager.IsUnlocked(activeIdx, skillId) && (editMode || canNoPoints);
        if (focus != null) focus.SetActive(bFocus);
        if (cost != null) cost.SetActive(showCost);
        if (costText != null) costText.gameObject.SetActive(showCost);
        bool useDisabledColor = true;
        if (showCost)
        {
            if (!canNoPoints)
            {
                if (costText != null) costText.text = "???";
            }
            else
            {
                if (costText != null && skill != null) costText.text = skill.cost.ToString();
                bool canAfford = SkillTreeUIHelper.CanUnlockWithPointsP2(skillId);
                useDisabledColor = !canAfford || !editMode;
            }
        }
        if (costText != null) costText.color = !useDisabledColor ? normalColor : disabledColor;
        return false;
    }
}
