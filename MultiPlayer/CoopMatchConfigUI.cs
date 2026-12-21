using System;
using Steamworks;
using UnityEngine;
using UnityEngine.UI;
using Gameplay.UI.Widgets;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Player setup of an existing save slot, shown when the host picks "EDITAR JUGADORES" in <see cref="CoopPrematchChoiceUI"/>.
/// A vertical list (<see cref="CoopPlayerListScreen"/>) with one row per player: add / remove players (1 to 4), toggle each row
/// between keyboard, gamepad and online (Steam P2P, with its room code). "COMENZAR PARTIDA" then walks every local player through
/// the shared per-player page (<see cref="CoopLocalSlotCustomizer"/>: name, color, skin and the gamepad binding step) and starts the match.
/// </summary>
public class CoopMatchConfigUI : MonoBehaviour
{
    private static CoopMatchConfigUI _instance;
    public static CoopMatchConfigUI Instance
    {
        get
        {
            if (_instance == null)
            {
                CreateUI();
            }
            return _instance;
        }
    }

    public static bool IsOpen { get; private set; }

    // Callbacks y datos del slot
    private int currentSlotIndex = 0;
    private SaveSlot activeSaveSlot;
    private Action onPlayCallback;
    private Action onCancelCallback;

    // Componentes del Canvas
    private GameObject rootCanvasObj;

    // Player list + shared per-player page (same page as the online join flow and the new game setup)
    private CoopPlayerListScreen listScreen;
    private CoopPlayerListRequest listRequest;
    private LocalPlayerListModel model;
    private CoopPlayerCustomizeScreen customizeScreen;

    private string copyFeedback = "";
    private float feedbackTimer = 0f;

    private Font gameFont;

    private static GameObject CreateUiElement(string name, Transform parent)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go;
    }

    private static void CreateUI()
    {
        if (_instance != null) return;

        GameObject go = new GameObject("CoopMatchConfigUI", typeof(RectTransform));
        UnityEngine.Object.DontDestroyOnLoad(go);
        _instance = go.AddComponent<CoopMatchConfigUI>();
        _instance.BuildInterface();
    }

    public static void Show(int slotIndex, SaveSlot slot, Action onPlay, Action onCancel)
    {
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopMatchConfigUI] Show invocado para ranura {slotIndex}", Main.CoopLocal);
        }
        CreateUI();
        _instance.currentSlotIndex = slotIndex;
        _instance.activeSaveSlot = slot;
        _instance.onPlayCallback = onPlay;
        _instance.onCancelCallback = onCancel;
        _instance.Open();
    }

    public static void Hide()
    {
        if (_instance != null && IsOpen)
        {
            _instance.Close();
        }
    }

    private void BuildInterface()
    {
        if (rootCanvasObj != null) return;

        gameFont = CoopGameSetupUI.GetGameFont();

        rootCanvasObj = CreateUiElement("CoopMatchConfigCanvas", transform);
        Canvas canvas = rootCanvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32500;

        CanvasScaler scaler = rootCanvasObj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        rootCanvasObj.AddComponent<GraphicRaycaster>();

        // Fondo oscuro
        GameObject darkOverlay = CreateUiElement("DarkOverlay", rootCanvasObj.transform);

        RectTransform doRt = darkOverlay.GetComponent<RectTransform>();
        doRt.anchorMin = Vector2.zero;
        doRt.anchorMax = Vector2.one;
        doRt.sizeDelta = Vector2.zero;
        Image doImg = darkOverlay.AddComponent<Image>();
        doImg.color = new Color(0.03f, 0.03f, 0.04f, 0.94f);
        CoopUiStyle.StyleOverlay(doImg);

        // Lista de jugadores y página de personalización por jugador (ocultas hasta abrir)
        listScreen = new CoopPlayerListScreen(rootCanvasObj.transform, gameFont);
        customizeScreen = new CoopPlayerCustomizeScreen(rootCanvasObj.transform, gameFont);

        rootCanvasObj.SetActive(false);
    }

    private void Open()
    {
        try
        {
            BuildInterface();
            IsOpen = true;
            copyFeedback = "";
            feedbackTimer = 0f;
            if (customizeScreen != null) customizeScreen.Hide();

            // Deshabilitar navegación vanilla de Unity UI
            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }

            // Cargar datos de la ranura
            CoopSaveManager.TargetSetupSlot = currentSlotIndex;
            var slotData = CoopSaveManager.GetSlotData(currentSlotIndex);
            CoopSaveManager.ApplyConfigToGame(slotData);

            // Una fila por jugador de la partida guardada (1 a 4; los puestos online y saltar se mantienen)
            int initialCount = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 1, 4) : 1;
            model = CoopLocalPlayerSetup.BuildModel(initialCount, 1, allowOnline: true, allowSkip: true);
            for (int i = 0; i < model.Count; i++) model[i].JoystickKey = "";
            EnsureRoomCodeIfOnline();

            listRequest = new CoopPlayerListRequest
            {
                Title = CoopLoc.T("CONFIGURACIÓN DE PARTIDA GUARDADA", "SAVED MATCH CONFIGURATION"),
                Subtitle = BuildHeaderInfo(),
                StartLabel = CoopLoc.T("COMENZAR PARTIDA", "START MATCH"),
                BackLabel = CoopLoc.T("VOLVER", "BACK"),
                Model = model,
                StatusText = RoomCodeStatus,
                OnTick = HandleExtraKeys,
                OnChanged = EnsureRoomCodeIfOnline,
                OnStart = StartPlayerPages,
                OnBack = Close
            };

            if (rootCanvasObj != null)
            {
                rootCanvasObj.SetActive(true);
                // Aplicar fuente auténtica del juego a toda la ventana
                CoopGameSetupUI.ApplyGameFont(rootCanvasObj);
                listScreen.Begin(listRequest);
                CoopUiFontScaler.NotifyMenuShown();
            }
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
            if (Main.CoopLocal != null)
            {
                Blasphemous.ModdingAPI.ModLog.Info($"[CoopMatchConfigUI] Ventana abierta exitosamente para ranura {currentSlotIndex}", Main.CoopLocal);
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[CoopMatchConfigUI] Error abriendo interfaz: {ex}");
            IsOpen = false;
            onPlayCallback?.Invoke();
        }
    }

    private void Close()
    {
        IsOpen = false;
        if (customizeScreen != null) customizeScreen.Hide();
        if (listScreen != null) listScreen.Hide();

        if (rootCanvasObj != null)
        {
            rootCanvasObj.SetActive(false);
        }

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = true;
        }

        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
        SelectSaveSlots_OnAcceptSlots_CoopSetup_Patch.SuppressVanillaSaveSlotsFrames = 5;
        onCancelCallback?.Invoke();
    }

    private bool ModelHasOnline()
    {
        if (model == null) return false;
        for (int i = 0; i < model.Count; i++)
            if (model[i].Mode == LocalPlayerMode.Online) return true;
        return false;
    }

    private void EnsureRoomCodeIfOnline()
    {
        if (!ModelHasOnline()) return;
        if (string.IsNullOrEmpty(CoopLobbyManager.ActiveRoomCode))
        {
            CoopLobbyManager.Instance.CreateHostLobby((success, code) => { });
        }
    }

    private string RoomCodeStatus()
    {
        if (feedbackTimer > 0f && !string.IsNullOrEmpty(copyFeedback)) return copyFeedback;
        if (!ModelHasOnline()) return "";
        string code = CoopLobbyManager.ActiveRoomCode;
        return string.IsNullOrEmpty(code)
            ? CoopLoc.T("Código de sala: generando...", "Room code: generating...")
            : CoopLoc.T("Código de sala: ", "Room code: ") + CoopCodeFont.Mark(code) + CoopLoc.T("    [C] Copiar", "    [C] Copy");
    }

    private static readonly System.Reflection.FieldInfo ZoneTextField = Reflect.Field(typeof(SaveSlot), "ZoneText");
    private static readonly System.Reflection.FieldInfo PurgeTextField = Reflect.Field(typeof(SaveSlot), "PurgeText");

    private string BuildHeaderInfo()
    {
        string zoneStr = CoopLoc.T("Desconocido", "Unknown");
        string tearsStr = "0";

        try
        {
            if (activeSaveSlot != null)
            {
                var zTxt = ZoneTextField?.GetValue(activeSaveSlot) as Text;
                if (zTxt != null && !string.IsNullOrEmpty(zTxt.text))
                    zoneStr = zTxt.text;

                var pTxt = PurgeTextField?.GetValue(activeSaveSlot) as Text;
                if (pTxt != null && !string.IsNullOrEmpty(pTxt.text))
                    tearsStr = pTxt.text;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[CoopMatchConfigUI] Error leyendo info de ranura: {ex.Message}");
        }

        return CoopLoc.T(
            $"RANURA {currentSlotIndex + 1}   |   ZONA: {zoneStr}   |   LÁGRIMAS: {tearsStr}",
            $"SLOT {currentSlotIndex + 1}   |   ZONE: {zoneStr}   |   TEARS: {tearsStr}");
    }

    private void Update()
    {
        if (!IsOpen) return;

        // Deseleccionar cualquier objeto ajeno
        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            if (UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject != null &&
                rootCanvasObj != null &&
                !UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.transform.IsChildOf(rootCanvasObj.transform))
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }
        }

        if (feedbackTimer > 0f) feedbackTimer -= Time.unscaledDeltaTime;

        // Página de personalización abierta: recibe toda la entrada
        if (customizeScreen != null && customizeScreen.IsVisible)
        {
            customizeScreen.Update();
            return;
        }

        if (listScreen != null && listScreen.IsVisible) listScreen.Update();
    }

    /// <summary>Extra keys of the list while it accepts input: copy the room code ([C] or the gamepad X button).</summary>
    private void HandleExtraKeys()
    {
        if (Input.GetKeyDown(KeyCode.C) || Input.GetKeyDown(KeyCode.JoystickButton2)
            || (Player2Pad.P1Pad != null && Player2Pad.ButtonDown(Player2Pad.P1Pad, "X Button", "Button X", "Square", "Button 2", "X")))
        {
            CopyRoomCode();
        }
    }

    private void CopyRoomCode()
    {
        string code = CoopLobbyManager.ActiveRoomCode;
        if (!string.IsNullOrEmpty(code))
        {
            GUIUtility.systemCopyBuffer = code;
            copyFeedback = CoopLoc.T("✔ ¡Código copiado!", "✔ Code copied!");
            feedbackTimer = 2.5f;
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/EquipItem");
        }
        else
        {
            copyFeedback = "⚠ Sin sala online activa";
            feedbackTimer = 2.0f;
        }
    }

    /// <summary>"COMENZAR PARTIDA": applies the list, then every local player goes through the shared per-player page.</summary>
    private void StartPlayerPages()
    {
        CoopLocalPlayerSetup.Apply(model, false);

        int[] localSlots = CoopLocalSlotCustomizer.LocalSlots(CoopGameConfig.PlayerCount);
        if (localSlots.Length == 0)
        {
            StartGame();
            return;
        }

        listScreen.Hide();
        bool opened = CoopLocalSlotCustomizer.Open(customizeScreen, CoopCustomizeMode.HostMatchConfig, localSlots,
            CoopGameConfig.PlayerCount, 0, StartGame, OnPagesBack);
        if (!opened) StartGame();
    }

    /// <summary>Back from the first player page: the list again with the same rows.</summary>
    private void OnPagesBack()
    {
        if (listScreen != null && listRequest != null) listScreen.Begin(listRequest);
    }

    private void StartGame()
    {
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info($"[CoopMatchConfigUI] Iniciando partida para ranura {currentSlotIndex}", Main.CoopLocal);
        }
        // Guardar configuración modificada en la ranura
        var slotData = CoopSaveManager.GetSlotData(currentSlotIndex);
        CoopSaveManager.SyncConfigFromGame(slotData);
        slotData.HasCompletedSetup = true;
        CoopSaveManager.SaveSlot(currentSlotIndex);

        IsOpen = false;
        if (customizeScreen != null) customizeScreen.Hide();
        if (listScreen != null) listScreen.Hide();
        if (rootCanvasObj != null) rootCanvasObj.SetActive(false);

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = true;
        }

        onPlayCallback?.Invoke();
    }
}
