using System;
using System.Reflection;
using Framework.Managers;
using Gameplay.UI;
using Gameplay.UI.Others;
using Gameplay.UI.Others.MenuLogic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Un cliente online entra en la partida del anfitrión con ChangeLevel directo, sin pasar por el flujo vanilla de
/// "elegir ranura -> Jugar" (NewMainMenu.InternalPlay). Si estaba en el menú principal, ese menú (y su pantalla de ranuras)
/// quedaba visible por debajo de la partida y se podía incluso iniciar otra. También limpia estado residual de MainMenu /
/// KeepFocus / EventSystem en transiciones entre partida y menú principal.
/// </summary>
internal static class CoopMainMenuCloser
{
    private static readonly FieldInfo MainMenuWidgetField = Reflect.Field(typeof(UIController), "mainMenuWidget");
    private static readonly FieldInfo SelectSaveSlotsWidgetField = Reflect.Field(typeof(NewMainMenu), "selectSaveSlotsWidget");
    private static readonly FieldInfo IsChoosingBackgroundField = Reflect.Field(typeof(NewMainMenu), "isChoosingBackground");
    private static readonly FieldInfo MenuButtonsNavEnabledField = Reflect.Field(typeof(NewMainMenu), "menuButtonsNavEnabled");
    private static readonly MethodInfo SetStateMethod = Reflect.Method(typeof(NewMainMenu), "SetState");
    private static readonly PropertyInfo SelectSaveSlotsIsShowingProp = Reflect.Property(typeof(SelectSaveSlots), "IsShowing");
    private static readonly FieldInfo KeepFocusFirstActivationField = Reflect.Field(typeof(KeepFocus), "firstActivation");
    private static readonly FieldInfo KeepFocusLastObjectField = Reflect.Field(typeof(KeepFocus), "lastFocusObject");
    private static readonly FieldInfo BlockingWidgetsField = Reflect.Field(typeof(UIController), "allUIBLockingWidgets");

    private static bool loggedActiveInGameplayScene;
    private static bool loggedMainMenuFocusInGameplayScene;
    private static string lastClearedGhostFocus;

    internal static NewMainMenu GetMainMenu()
    {
        if (UIController.instance != null && MainMenuWidgetField != null)
        {
            NewMainMenu widget = MainMenuWidgetField.GetValue(UIController.instance) as NewMainMenu;
            if (widget != null) return widget;
        }
        return UnityEngine.Object.FindObjectOfType<NewMainMenu>();
    }

    internal static void ResetForMainMenuEntry()
    {
        loggedActiveInGameplayScene = false;
        loggedMainMenuFocusInGameplayScene = false;

        try
        {
            NewMainMenu menu = GetMainMenu();
            if (menu != null)
            {
                menu.StopAllCoroutines();

                try
                {
                    SelectSaveSlots widget = SelectSaveSlotsWidgetField?.GetValue(menu) as SelectSaveSlots;
                    if (widget != null)
                    {
                        widget.Clear();
                    }
                }
                catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:ResetSaveSlots"); }

                try { IsChoosingBackgroundField?.SetValue(menu, false); }
                catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:ResetChoosingBg"); }

                try { MenuButtonsNavEnabledField?.SetValue(menu, true); }
                catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:ResetButtonsNav"); }

                try
                {
                    KeepFocus[] keepFocuses = menu.GetComponentsInChildren<KeepFocus>(true);
                    if (keepFocuses != null)
                    {
                        for (int i = 0; i < keepFocuses.Length; i++)
                        {
                            KeepFocus kf = keepFocuses[i];
                            if (kf == null) continue;
                            kf.enabled = true;
                            KeepFocusFirstActivationField?.SetValue(kf, false);
                            KeepFocusLastObjectField?.SetValue(kf, null);
                        }
                    }
                }
                catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:ResetKeepFocus"); }
            }

            EventSystem es = EventSystem.current;
            if (es != null)
            {
                es.sendNavigationEvents = true;
                es.SetSelectedGameObject(null);
            }
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:ResetForMainMenuEntry"); }
    }

    internal static void CloseIfOpen()
    {
        try
        {
            NewMainMenu menu = GetMainMenu();
            if (menu == null || (!menu.currentlyActive && !menu.gameObject.activeSelf)) return;

            // La corrutina ShowSlotSaveWidget, al terminar, arrancaría OTRA partida con la ranura marcada: se detiene.
            menu.StopAllCoroutines();

            try
            {
                SelectSaveSlots widget = SelectSaveSlotsWidgetField?.GetValue(menu) as SelectSaveSlots;
                if (widget != null)
                {
                    // IsShowing tiene el setter privado: por reflexión (el acceso directo falla al compilar el método con JIT).
                    SelectSaveSlotsIsShowingProp?.SetValue(widget, false, null);
                }
            }
            catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:widget"); }

            try
            {
                if (SetStateMethod != null)
                {
                    ParameterInfo[] ps = SetStateMethod.GetParameters();
                    if (ps.Length == 1)
                    {
                        SetStateMethod.Invoke(menu, new object[] { Enum.ToObject(ps[0].ParameterType, 0) }); // MenuState.OFF
                    }
                }
            }
            catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:state"); }

            if (Core.LevelManager != null) Core.LevelManager.ActivatePrecachedScene();
            if (UIController.instance != null) UIController.instance.HideMainMenu();
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            if (Core.Audio != null && Core.Audio.Ambient != null) Core.Audio.Ambient.StopCurrent();

            if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Info("[CoopNetwork] Menú principal cerrado para entrar a la partida del anfitrión.", Main.CoopLocal);
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser"); }
    }

    internal static void EnsureClosedInGameplay()
    {
        loggedActiveInGameplayScene = false;
        loggedMainMenuFocusInGameplayScene = false;

        try
        {
            NewMainMenu menu = GetMainMenu();
            if (menu != null && (menu.currentlyActive || menu.gameObject.activeSelf))
            {
                if (Main.CoopLocal != null)
                {
                    Blasphemous.ModdingAPI.ModLog.Warn(
                        $"[CoopMainMenuCloser] MainMenu seguía activo al cargar escena de juego (currentlyActive={menu.currentlyActive}, activeSelf={menu.gameObject.activeSelf}); cerrando.",
                        Main.CoopLocal);
                }
                CloseIfOpen();
            }

            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null)
            {
                bool vanillaMenuOpen = UIController.instance != null && (UIController.instance.IsShowingMenu || UIController.instance.IsShowingInventory);
                if (!vanillaMenuOpen && !CoopGameSetupPatches.IsAnyCoopModalOpen && !CoopPlayerPauseMenu.IsOpen)
                {
                    if (Main.CoopLocal != null)
                    {
                        Blasphemous.ModdingAPI.ModLog.Warn(
                            $"[CoopMainMenuCloser] EventSystem mantenía foco residual al cargar partida: {GetHierarchyPath(es.currentSelectedGameObject.transform)}; limpiando.",
                            Main.CoopLocal);
                    }
                    es.SetSelectedGameObject(null);
                }
            }
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:EnsureClosedInGameplay"); }
    }

    internal static bool IsAnyUiOpen(UIController ui)
    {
        try
        {
            if (CoopPlayerPauseMenu.IsOpen || CoopGameSetupPatches.IsAnyCoopModalOpen || CoopDebugMenu.IsOpen
                || Blasphemous.CoopLocal.Combat.BossDebugTeleportManager.IsMenuOpen || HudLayoutDebugEditor.IsOpen || PrieDieuCoopSync.IsKneeling)
            {
                return true;
            }
            if (ui == null) return true;
            if (ui.IsShowingMenu || ui.IsShowingInventory || ui.IsShowingPopUp() || ui.IsTutorialActive()) return true;
            var dialog = ui.GetDialog();
            if (dialog != null && dialog.IsShowingDialog()) return true;
            if (Core.Dialog != null && Core.Dialog.InDialog) return true;
            if (Core.Input != null && (Core.Input.HasBlocker("INVENTORY") || Core.Input.HasBlocker("UIBLOCKING"))) return true;

            var list = BlockingWidgetsField != null ? BlockingWidgetsField.GetValue(ui) as System.Collections.IList : null;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var w = list[i] as BasicUIBlockingWidget;
                    if (w != null && (w.IsActive() || w.IsFading)) return true;
                }
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    internal static void GuardGameplayEventSystem()
    {
        try
        {
            if (Core.Logic == null || Core.Logic.IsMenuScene() || UIController.instance == null) return;

            NewMainMenu menu = GetMainMenu();
            if (menu != null && menu.gameObject.activeSelf)
            {
                if (!loggedActiveInGameplayScene)
                {
                    loggedActiveInGameplayScene = true;
                    if (Main.CoopLocal != null)
                    {
                        Blasphemous.ModdingAPI.ModLog.Warn(
                            $"[CoopMainMenuCloser] MainMenu detectado activo en gameplay (currentlyActive={menu.currentlyActive}, activeSelf={menu.gameObject.activeSelf}); cerrando.",
                            Main.CoopLocal);
                    }
                }
                CloseIfOpen();
            }

            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null && menu != null && es.currentSelectedGameObject.transform.IsChildOf(menu.transform))
            {
                if (!loggedMainMenuFocusInGameplayScene)
                {
                    loggedMainMenuFocusInGameplayScene = true;
                    if (Main.CoopLocal != null)
                    {
                        Blasphemous.ModdingAPI.ModLog.Warn(
                            $"[CoopMainMenuCloser] Foco en objeto de MainMenu durante gameplay: {GetHierarchyPath(es.currentSelectedGameObject.transform)} activeInHierarchy={es.currentSelectedGameObject.activeInHierarchy}; limpiando.",
                            Main.CoopLocal);
                    }
                }
                es.SetSelectedGameObject(null);
            }

            if (es != null && es.currentSelectedGameObject != null && !Core.Logic.IsAttrackScene() && !IsAnyUiOpen(UIController.instance))
            {
                string path = GetHierarchyPath(es.currentSelectedGameObject.transform);
                if (path != lastClearedGhostFocus)
                {
                    lastClearedGhostFocus = path;
                    if (Main.CoopLocal != null)
                    {
                        Blasphemous.ModdingAPI.ModLog.Warn(
                            $"[CoopMainMenuCloser] EventSystem mantenía foco fantasma fuera de menú: {path}; limpiando.",
                            Main.CoopLocal);
                    }
                }
                es.SetSelectedGameObject(null);
            }
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopMainMenuCloser:GuardGameplayEventSystem"); }
    }

    private static string GetHierarchyPath(Transform t)
    {
        if (t == null) return "<null>";
        System.Text.StringBuilder sb = new System.Text.StringBuilder(t.name);
        Transform cur = t.parent;
        while (cur != null)
        {
            sb.Insert(0, cur.name + "/");
            cur = cur.parent;
        }
        return sb.ToString();
    }
}

[HarmonyLib.HarmonyPatch(typeof(KeepFocus), "Update")]
internal static class KeepFocus_Update_GhostMenuGuard_Patch
{
    private static bool Prefix()
    {
        if (Core.Logic == null || Core.Logic.IsMenuScene() || Core.Logic.IsAttrackScene()) return true;
        if (UIController.instance == null) return true;
        if (!CoopMainMenuCloser.IsAnyUiOpen(UIController.instance))
        {
            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null)
            {
                es.SetSelectedGameObject(null);
            }
            return false;
        }
        return true;
    }
}
