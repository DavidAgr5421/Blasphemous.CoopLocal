using System;
using System.Collections;
using System.Collections.Generic;
using Framework.Managers;
using Gameplay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal;

public class CoopPlayerPauseMenu : MonoBehaviour
{
    private static CoopPlayerPauseMenu _instance;
    public static bool IsOpen { get; private set; }
    public static int ActiveSlotIndex { get; private set; } = -1;

    private GameObject rootCanvasObj;
    private CanvasGroup canvasGroup;
    private Text headerTitleText;
    private Text headerDeviceText;
    private Text legendText;

    // Vista Principal
    private GameObject mainViewObj;
    private List<Text> mainOptionTexts = new List<Text>();
    private int selectedMainIndex = 0;
    // Opciones del menú.
    private static readonly string[] GuestKbOptionIds = { "resume", "to_controller", "camera", "keyboard", "dmgnums", "statusbars", "controls", "reset", "exit" };
    private static readonly string[] GuestPadOptionIds = { "resume", "to_keyboard", "bind_pad", "camera", "keyboard", "dmgnums", "statusbars", "controls", "reset", "exit" };
    private static readonly string[] HostKbOptionIds = { "resume", "to_controller", "online", "copy", "camera", "keyboard", "dmgnums", "statusbars", "controls", "reset", "exit" };
    private static readonly string[] HostPadOptionIds = { "resume", "to_keyboard", "bind_pad", "online", "copy", "camera", "keyboard", "dmgnums", "statusbars", "controls", "reset", "exit" };
    // Online client (this PC joined someone else's room): its own name / color / skin can be changed in game.
    private static readonly string[] ClientOptionIds = { "resume", "name", "color", "skin", "camera", "keyboard", "dmgnums", "statusbars", "controls", "reset", "exit" };
    private const int MaxOptions = 12;

    private static bool IsClientMenu(int slot)
    {
        return slot == 0 && Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient
            && Blasphemous.CoopLocal.MultiPlayer.OnlineLocalPlayers.Count > 0;
    }

    private static Blasphemous.CoopLocal.MultiPlayer.OnlineLocalPlayer LocalMain
    {
        get { return Blasphemous.CoopLocal.MultiPlayer.OnlineLocalPlayers.All[0]; }
    }

    // In-game name editing (online client)
    private bool isEditingName = false;
    private string nameBuffer = "";

    private string[] CurrentOptionIds()
    {
        if (IsClientMenu(ActiveSlotIndex)) return ClientOptionIds;
        bool isKb = ActiveSlotIndex >= 0 && ActiveSlotIndex < CoopGameConfig.Slots.Length
            && CoopGameConfig.Slots[ActiveSlotIndex].Device == CoopDeviceType.Keyboard;
        if (ActiveSlotIndex == 0) return isKb ? HostKbOptionIds : HostPadOptionIds;
        return isKb ? GuestKbOptionIds : GuestPadOptionIds;
    }

    private string OptionLabel(string id)
    {
        switch (id)
        {
            case "resume": return CoopLoc.T("Reanudar Partida", "Resume Match");
            case "to_keyboard": return CoopLoc.T("Cambiar control a Teclado", "Switch Control to Keyboard");
            case "to_controller": return CoopLoc.T("Cambiar control a Mando", "Switch Control to Controller");
            case "bind_pad": return CoopLoc.T("Asignar / Cambiar Mando", "Bind / Change Controller");
            case "controls": return CoopLoc.T("Ver y Configurar Controles", "View & Configure Controls");
            case "reset": return CoopLoc.T("Restablecer Controles por Defecto", "Reset Controls to Default");
            case "exit": return CoopLoc.T("Salir al Menú Principal", "Exit to Main Menu");
            case "name":
                return isEditingName
                    ? CoopLoc.T($"Nombre: {nameBuffer}_", $"Name: {nameBuffer}_")
                    : CoopLoc.T($"Nombre: {LocalMain.Name}", $"Name: {LocalMain.Name}");
            case "color":
            {
                int c = Mathf.Clamp(LocalMain.ColorIndex, 0, CoopGameConfig.Palette.Length - 1);
                return CoopLoc.T($"Color:  ◄ {CoopGameConfig.Palette[c].Name} ►", $"Color:  ◄ {CoopGameConfig.Palette[c].Name} ►");
            }
            case "skin":
                return CoopLoc.T($"Aspecto:  ◄ {CoopGameConfig.GetSkinDisplayName(LocalMain.SkinId)} ►", $"Skin:  ◄ {CoopGameConfig.GetSkinDisplayName(LocalMain.SkinId)} ►");
            case "camera":
                return CoopLoc.T("Cámara (F10):  ◄ ", "Camera (F10):  ◄ ")
                    + CameraTargetModeIndicator.GetShortLabel(CameraTargetDebugToggle.Mode)
                    + " ►";
            case "keyboard":
                return CoopLoc.T("Teclado (F9):  ", "Keyboard (F9):  ") + KeyboardOwnerLabel();
            case "dmgnums":
                return CoopLoc.T("Números de Daño:  ◄ ", "Damage Numbers:  ◄ ")
                    + (CoopGameConfig.ShowDamageNumbers ? CoopLoc.T("SÍ", "ON") : CoopLoc.T("NO", "OFF"))
                    + " ►";
            case "statusbars":
                return CoopLoc.T("Barras de Estado:  ◄ ", "Status Bars:  ◄ ")
                    + (CoopGameConfig.ShowElementalStatusBars ? CoopLoc.T("SÍ", "ON") : CoopLoc.T("NO", "OFF"))
                    + " ►";
            case "online":
                return Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.IsHost
                    ? CoopLoc.T("Sala online: ABIERTA  (Enter para cerrarla)", "Online room: OPEN  (Enter to close)")
                    : CoopLoc.T("Sala online: CERRADA  (Enter para abrirla)", "Online room: CLOSED  (Enter to open)");
            case "copy":
                return string.IsNullOrEmpty(Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.ActiveRoomCode)
                    ? CoopLoc.T("Copiar código de sala  (abre la sala primero)", "Copy room code  (open room first)")
                    : CoopLoc.T("Copiar código de sala  [", "Copy room code  [") + Blasphemous.CoopLocal.MultiPlayer.CoopCodeFont.Mark(Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.ActiveRoomCode) + "]";
        }
        return id;
    }

    // Vista de Configuración de Controles
    private GameObject controlsViewObj;
    private List<GameObject> controlRows = new List<GameObject>();
    private List<Text> controlActionTexts = new List<Text>();
    private List<Text> controlValueTexts = new List<Text>();
    private int selectedControlIndex = 0;
    private bool isInControlsView = false;
    private bool isListeningForInput = false;
    private float listenCooldownTimer = 0f;

    private readonly CoopAction[] ConfigurableActions = new CoopAction[]
    {
        CoopAction.Attack,
        CoopAction.Jump,
        CoopAction.Dash,
        CoopAction.Parry,
        CoopAction.RangeAttack,
        CoopAction.Heal,
        CoopAction.Interact,
        CoopAction.Prayer,
        CoopAction.Pause,
        CoopAction.Menu,
        CoopAction.Up,
        CoopAction.Down,
        CoopAction.Left,
        CoopAction.Right
    };

    private GameObject padBindOverlay;
    private Text padBindTitleText;
    private Text padBindInfoText;
    private Text padBindErrorText;
    private Text padBindLegendText;
    private bool isBindingPad = false;
    private float padBindCooldown = 0f;
    private int padBindLastCount = -1;

    private bool isKeyboardSelectorMode = false;
    private List<int> keyboardSelectorSlots = new List<int>();
    private readonly Blasphemous.CoopLocal.MultiPlayer.CoopMenuNav kbSelectorNav = new Blasphemous.CoopLocal.MultiPlayer.CoopMenuNav();

    private Font gameFont;

    // Players list (online host / main client of a PC): one row per player of the session, rendered from the roster.
    private RectTransform mainPanelRt;
    private GameObject rosterPanelObj;
    private Text rosterEmptyText;
    private const int RosterRows = 4;
    private readonly Text[] rosterSlotTexts = new Text[RosterRows];
    private readonly Text[] rosterNameTexts = new Text[RosterRows];
    private readonly Outline[] rosterNameOutlines = new Outline[RosterRows];
    private readonly Text[] rosterInfoTexts = new Text[RosterRows];
    private readonly Text[] rosterPingTexts = new Text[RosterRows];
    private float nextRosterRefresh;

    public static void Initialize()
    {
        if (_instance == null)
        {
            var go = new GameObject("CoopPlayerPauseMenu");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<CoopPlayerPauseMenu>();
        }
    }

    public static void OpenMenu(int slotIndex)
    {
        // Lobby / pause menu of the mod: only inside a match (not main menu, slot select, loading or cinematics)
        if (!CoopGameplayState.IsInMatch()) return;
        Initialize();
        _instance.Show(slotIndex);
    }

    public static void OpenKeyboardSelector()
    {
        if (!CoopGameplayState.IsInMatch()) return;
        var local = Player2Input.GetActiveLocalSlots();
        if (local.Count == 0) return;
        Initialize();
        _instance.ShowKeyboardSelector(local);
    }

    public static void CloseMenu()
    {
        if (_instance != null && IsOpen)
        {
            _instance.Hide();
        }
    }

    private void Awake()
    {
        _instance = this;
        CreateUI();
    }

    private void CreateUI()
    {
        if (rootCanvasObj != null) return;

        gameFont = CoopGameSetupUI.GetGameFont();

        rootCanvasObj = new GameObject("CoopPauseCanvas");
        rootCanvasObj.transform.SetParent(transform, false);
        Canvas canvas = rootCanvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;

        CanvasScaler scaler = rootCanvasObj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        rootCanvasObj.AddComponent<GraphicRaycaster>();
        canvasGroup = rootCanvasObj.AddComponent<CanvasGroup>();

        // Fondo oscuro semitransparente total
        GameObject darkOverlay = new GameObject("DarkOverlay");
        darkOverlay.transform.SetParent(rootCanvasObj.transform, false);
        RectTransform doRt = darkOverlay.AddComponent<RectTransform>();
        doRt.anchorMin = Vector2.zero;
        doRt.anchorMax = Vector2.one;
        doRt.sizeDelta = Vector2.zero;
        Image doImg = darkOverlay.AddComponent<Image>();
        doImg.color = new Color(0f, 0f, 0f, 0.85f);

        // Marco central
        GameObject panelObj = new GameObject("Panel");
        panelObj.transform.SetParent(rootCanvasObj.transform, false);
        RectTransform panelRt = panelObj.AddComponent<RectTransform>();
        panelRt.anchorMin = new Vector2(0.5f, 0.5f);
        panelRt.anchorMax = new Vector2(0.5f, 0.5f);
        panelRt.pivot = new Vector2(0.5f, 0.5f);
        panelRt.sizeDelta = new Vector2(900f, 680f);
        mainPanelRt = panelRt;

        Image pnlImg = panelObj.AddComponent<Image>();
        pnlImg.color = new Color(0.08f, 0.08f, 0.09f, 0.98f);
        Outline pnlOutline = panelObj.AddComponent<Outline>();
        pnlOutline.effectColor = new Color(0.70f, 0.58f, 0.32f, 0.90f);
        pnlOutline.effectDistance = new Vector2(3f, -3f);
        CoopUiStyle.StylePanel(panelObj);
        CoopUiStyle.StyleOverlay(doImg);

        // Título del Jugador (Cabecera)
        GameObject hdrObj = new GameObject("HeaderTitle");
        hdrObj.transform.SetParent(panelObj.transform, false);
        RectTransform hdrRt = hdrObj.AddComponent<RectTransform>();
        hdrRt.anchoredPosition = new Vector2(0f, 290f);
        hdrRt.sizeDelta = new Vector2(860f, 45f);
        headerTitleText = hdrObj.AddComponent<Text>();
        headerTitleText.font = gameFont;
        headerTitleText.fontSize = 28;
        headerTitleText.alignment = TextAnchor.MiddleCenter;
        headerTitleText.color = new Color(1f, 0.92f, 0.65f, 1f);
        Outline hdrOutline = hdrObj.AddComponent<Outline>();
        hdrOutline.effectColor = Color.black;
        hdrOutline.effectDistance = new Vector2(2f, -2f);

        // Subtítulo con información del dispositivo
        GameObject devObj = new GameObject("HeaderDevice");
        devObj.transform.SetParent(panelObj.transform, false);
        RectTransform devRt = devObj.AddComponent<RectTransform>();
        devRt.anchoredPosition = new Vector2(0f, 248f);
        devRt.sizeDelta = new Vector2(860f, 30f);
        headerDeviceText = devObj.AddComponent<Text>();
        headerDeviceText.font = gameFont;
        headerDeviceText.fontSize = 18;
        headerDeviceText.alignment = TextAnchor.MiddleCenter;
        headerDeviceText.color = new Color(0.80f, 0.80f, 0.80f, 1f);

        // Línea divisoria dorada
        GameObject lineObj = new GameObject("Divider");
        lineObj.transform.SetParent(panelObj.transform, false);
        RectTransform lineRt = lineObj.AddComponent<RectTransform>();
        lineRt.anchoredPosition = new Vector2(0f, 224f);
        lineRt.sizeDelta = new Vector2(820f, 2f);
        Image lineImg = lineObj.AddComponent<Image>();
        lineImg.color = new Color(0.60f, 0.50f, 0.28f, 0.80f);

        // --- Vista 1: Opciones Principales ---
        mainViewObj = new GameObject("MainView");
        mainViewObj.transform.SetParent(panelObj.transform, false);
        RectTransform mvRt = mainViewObj.AddComponent<RectTransform>();
        mvRt.anchoredPosition = new Vector2(0f, -32f);
        mvRt.sizeDelta = new Vector2(820f, 460f);

        for (int i = 0; i < MaxOptions; i++)
        {
            GameObject optObj = new GameObject($"Option_{i}");
            optObj.transform.SetParent(mainViewObj.transform, false);
            RectTransform optRt = optObj.AddComponent<RectTransform>();
            optRt.anchoredPosition = new Vector2(0f, 204f - (i * 35f));
            optRt.sizeDelta = new Vector2(780f, 33f);

            Text optText = optObj.AddComponent<Text>();
            optText.font = gameFont;
            optText.fontSize = 19;
            optText.alignment = TextAnchor.MiddleCenter;
            optText.color = Color.white;
            Outline optOutline = optObj.AddComponent<Outline>();
            optOutline.effectColor = Color.black;
            optOutline.effectDistance = new Vector2(1.5f, -1.5f);

            mainOptionTexts.Add(optText);
        }

        // --- Vista 2: Configuración de Controles ---
        controlsViewObj = new GameObject("ControlsView");
        controlsViewObj.transform.SetParent(panelObj.transform, false);
        RectTransform cvRt = controlsViewObj.AddComponent<RectTransform>();
        cvRt.anchoredPosition = new Vector2(0f, -30f);
        cvRt.sizeDelta = new Vector2(840f, 410f);

        // 13 filas de controles
        float rowStartY = 175f;
        float rowSpacing = 28f;
        for (int i = 0; i < ConfigurableActions.Length; i++)
        {
            GameObject rowObj = new GameObject($"ControlRow_{i}");
            rowObj.transform.SetParent(controlsViewObj.transform, false);
            RectTransform rowRt = rowObj.AddComponent<RectTransform>();
            rowRt.anchoredPosition = new Vector2(0f, rowStartY - (i * rowSpacing));
            rowRt.sizeDelta = new Vector2(800f, 28f);

            // Nombre de la Acción
            GameObject actObj = new GameObject("ActionName");
            actObj.transform.SetParent(rowObj.transform, false);
            RectTransform actRt = actObj.AddComponent<RectTransform>();
            actRt.anchoredPosition = new Vector2(-180f, 0f);
            actRt.sizeDelta = new Vector2(400f, 28f);
            Text actText = actObj.AddComponent<Text>();
            actText.font = gameFont;
            actText.fontSize = 17;
            actText.alignment = TextAnchor.MiddleLeft;
            actText.color = Color.white;
            controlActionTexts.Add(actText);

            // Valor actual asignado
            GameObject valObj = new GameObject("BindingValue");
            valObj.transform.SetParent(rowObj.transform, false);
            RectTransform valRt = valObj.AddComponent<RectTransform>();
            valRt.anchoredPosition = new Vector2(200f, 0f);
            valRt.sizeDelta = new Vector2(360f, 28f);
            Text valText = valObj.AddComponent<Text>();
            valText.font = gameFont;
            valText.fontSize = 17;
            valText.alignment = TextAnchor.MiddleRight;
            valText.color = new Color(1f, 0.88f, 0.45f, 1f);
            controlValueTexts.Add(valText);

            controlRows.Add(rowObj);
        }

        // Barra inferior de leyenda / controles del menú
        GameObject lgdObj = new GameObject("LegendText");
        lgdObj.transform.SetParent(panelObj.transform, false);
        RectTransform lgdRt = lgdObj.AddComponent<RectTransform>();
        lgdRt.anchoredPosition = new Vector2(0f, -302f);
        lgdRt.sizeDelta = new Vector2(860f, 35f);
        legendText = lgdObj.AddComponent<Text>();
        legendText.font = gameFont;
        legendText.fontSize = 15;
        legendText.alignment = TextAnchor.MiddleCenter;
        legendText.color = new Color(0.70f, 0.70f, 0.70f, 1f);

        // Overlay para vincular un mando físico pulsando cualquier botón (último hijo = siempre encima)
        padBindOverlay = new GameObject("PadBindOverlay");
        padBindOverlay.transform.SetParent(panelObj.transform, false);
        RectTransform pboRt = padBindOverlay.AddComponent<RectTransform>();
        pboRt.anchorMin = new Vector2(0.5f, 0.5f);
        pboRt.anchorMax = new Vector2(0.5f, 0.5f);
        pboRt.pivot = new Vector2(0.5f, 0.5f);
        pboRt.sizeDelta = new Vector2(900f, 680f);
        Image pboImg = padBindOverlay.AddComponent<Image>();
        pboImg.color = new Color(0.03f, 0.03f, 0.04f, 0.96f);
        pboImg.raycastTarget = false;

        padBindTitleText = RosterText(padBindOverlay.transform, "PadBindTitle", new Vector2(0f, 90f), new Vector2(840f, 60f), 24, TextAnchor.MiddleCenter, new Color(1f, 0.92f, 0.45f, 1f));
        padBindInfoText = RosterText(padBindOverlay.transform, "PadBindInfo", new Vector2(0f, 20f), new Vector2(840f, 36f), 18, TextAnchor.MiddleCenter, Color.white);
        padBindErrorText = RosterText(padBindOverlay.transform, "PadBindError", new Vector2(0f, -45f), new Vector2(840f, 36f), 17, TextAnchor.MiddleCenter, new Color(1f, 0.55f, 0.45f, 1f));
        padBindLegendText = RosterText(padBindOverlay.transform, "PadBindLegend", new Vector2(0f, -240f), new Vector2(840f, 30f), 14, TextAnchor.MiddleCenter, new Color(0.65f, 0.65f, 0.65f, 1f));
        padBindOverlay.SetActive(false);

        BuildRosterPanel();

        rootCanvasObj.SetActive(false);
    }

    private Text RosterText(Transform parent, string name, Vector2 pos, Vector2 size, int fontSize, TextAnchor anchor, Color color)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        Text t = go.AddComponent<Text>();
        t.font = gameFont;
        t.fontSize = fontSize;
        t.alignment = anchor;
        t.color = color;
        t.supportRichText = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    /// <summary>Side panel with the session's players (built hidden; shown only for the online host / main client menu).</summary>
    private void BuildRosterPanel()
    {
        rosterPanelObj = new GameObject("PlayersPanel");
        rosterPanelObj.transform.SetParent(rootCanvasObj.transform, false);
        RectTransform rt = rosterPanelObj.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(455f, 0f);
        rt.sizeDelta = new Vector2(560f, 680f);
        Image bg = rosterPanelObj.AddComponent<Image>();
        bg.color = new Color(0.08f, 0.08f, 0.09f, 0.98f);
        CoopUiStyle.StylePanel(rosterPanelObj);

        Text title = RosterText(rosterPanelObj.transform, "Title", new Vector2(0f, 275f), new Vector2(520f, 45f), 24, TextAnchor.MiddleCenter, Color.white);
        title.text = CoopLoc.T("JUGADORES EN LA PARTIDA", "PLAYERS IN MATCH");
        CoopUiStyle.StyleTitle(title);
        CoopUiStyle.AddDivider(rosterPanelObj.transform, new Vector2(0f, 235f), 480f);

        for (int i = 0; i < RosterRows; i++)
        {
            float y = 170f - i * 110f;
            GameObject card = new GameObject("PlayerRow_" + i);
            card.transform.SetParent(rosterPanelObj.transform, false);
            RectTransform crt = card.AddComponent<RectTransform>();
            crt.anchoredPosition = new Vector2(0f, y);
            crt.sizeDelta = new Vector2(500f, 92f);
            Image cbg = card.AddComponent<Image>();
            cbg.color = new Color(0.14f, 0.12f, 0.10f, 0.9f);
            cbg.raycastTarget = false;
            CoopUiStyle.StyleCard(card);

            rosterSlotTexts[i] = RosterText(card.transform, "Slot", new Vector2(-212f, 12f), new Vector2(60f, 36f), 22, TextAnchor.MiddleCenter, CoopUiStyle.GoldBright);
            rosterNameTexts[i] = RosterText(card.transform, "Name", new Vector2(-20f, 12f), new Vector2(320f, 36f), 22, TextAnchor.MiddleLeft, Color.white);
            rosterNameOutlines[i] = rosterNameTexts[i].gameObject.AddComponent<Outline>();
            rosterNameOutlines[i].effectDistance = new Vector2(1.5f, -1.5f);
            rosterPingTexts[i] = RosterText(card.transform, "Ping", new Vector2(190f, 12f), new Vector2(110f, 36f), 18, TextAnchor.MiddleRight, new Color(0.80f, 0.80f, 0.80f, 1f));
            rosterInfoTexts[i] = RosterText(card.transform, "Info", new Vector2(30f, -22f), new Vector2(420f, 30f), 15, TextAnchor.MiddleLeft, new Color(0.72f, 0.72f, 0.72f, 1f));
        }

        rosterEmptyText = RosterText(rosterPanelObj.transform, "Empty", new Vector2(0f, 0f), new Vector2(500f, 40f), 17, TextAnchor.MiddleCenter, new Color(0.75f, 0.75f, 0.75f, 1f));
        rosterEmptyText.text = CoopLoc.T("Esperando datos del anfitrión...", "Waiting for host data...");
        rosterPanelObj.SetActive(false);
    }

    /// <summary>Online host (P1 menu) or the main client of a PC (its slot-0 menu): show the session's players list.</summary>
    private bool ShouldShowRoster()
    {
        if (ActiveSlotIndex < 0) return false;
        if (ActiveSlotIndex == 0 && Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineHost) return true;
        return IsClientMenu(ActiveSlotIndex);
    }

    private void LayoutRoster()
    {
        bool show = ShouldShowRoster();
        if (rosterPanelObj.activeSelf != show) rosterPanelObj.SetActive(show);
        mainPanelRt.anchoredPosition = show ? new Vector2(-290f, 0f) : Vector2.zero;
        if (show) RefreshRoster();
    }

    private void RefreshRoster()
    {
        nextRosterRefresh = Time.unscaledTime + 0.5f;
        bool host = Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineHost;
        IList<Blasphemous.CoopLocal.MultiPlayer.RosterEntry> entries = host
            ? Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.BuildRoster()
            : Blasphemous.CoopLocal.MultiPlayer.CoopSessionRosterState.Latest;

        rosterEmptyText.gameObject.SetActive(entries.Count == 0);
        for (int i = 0; i < RosterRows; i++)
        {
            GameObject card = rosterSlotTexts[i].transform.parent.gameObject;
            bool used = i < entries.Count;
            if (card.activeSelf != used) card.SetActive(used);
            if (!used) continue;

            var e = entries[i];
            int color = Mathf.Clamp(e.ColorIndex, 0, CoopGameConfig.Palette.Length - 1);
            rosterSlotTexts[i].text = "P" + (e.Slot + 1);
            rosterNameTexts[i].text = e.Name;
            rosterNameTexts[i].color = CoopGameConfig.Palette[color].Color;
            rosterNameOutlines[i].effectColor = CoopGameConfig.Palette[color].Outline;
            rosterPingTexts[i].text = Blasphemous.CoopLocal.MultiPlayer.CoopRosterCodec.PingLabel(e.PingMs);

            string role = e.IsHostPc
                ? (e.Slot == 0 ? CoopLoc.T("ANFITRIÓN", "HOST") : CoopLoc.T("LOCAL - PC ANFITRIÓN", "LOCAL - HOST PC"))
                : "ONLINE - PC " + (e.PcIndex + 1);
            bool mine = host ? e.IsHostPc : Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsLocalSlot(e.Slot);
            rosterInfoTexts[i].text = Blasphemous.CoopLocal.MultiPlayer.CoopRosterCodec.DeviceLabel(e.Device, e.PadNumber)
                + "   " + role + (mine ? CoopLoc.T("   (este PC)", "   (this PC)") : "");
        }
    }

    public void Show(int slotIndex)
    {
        CreateUI();
        ActiveSlotIndex = slotIndex;
        IsOpen = true;
        isKeyboardSelectorMode = false;
        isInControlsView = false;
        isListeningForInput = false;
        isBindingPad = false;
        if (padBindOverlay != null) padBindOverlay.SetActive(false);
        isEditingName = false;
        selectedMainIndex = 0;
        selectedControlIndex = 0;
        listenCooldownTimer = 0.25f;

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        // Pausar el juego
        if (Core.Logic != null)
        {
            Core.Logic.PauseGame();
        }

        if (Core.Audio != null)
        {
            Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
        }

        CoopGameSetupUI.ApplyGameFont(rootCanvasObj);
        rootCanvasObj.SetActive(true);
        CoopUiFontScaler.NotifyMenuShown();
        UpdateHeaderAndViews();
    }

    private void ShowKeyboardSelector(List<int> localSlots)
    {
        CreateUI();
        bool alreadyPaused = IsOpen;
        ActiveSlotIndex = 0;
        IsOpen = true;
        isKeyboardSelectorMode = true;
        keyboardSelectorSlots = localSlots ?? new List<int>();
        isInControlsView = false;
        isListeningForInput = false;
        isBindingPad = false;
        if (padBindOverlay != null) padBindOverlay.SetActive(false);
        isEditingName = false;
        selectedMainIndex = 0;
        listenCooldownTimer = 0.25f;
        kbSelectorNav.Reset();

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        if (!alreadyPaused && Core.Logic != null)
        {
            Core.Logic.PauseGame();
        }

        if (Core.Audio != null)
        {
            Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
        }

        CoopGameSetupUI.ApplyGameFont(rootCanvasObj);
        rootCanvasObj.SetActive(true);
        CoopUiFontScaler.NotifyMenuShown();
        UpdateHeaderAndViews();
    }

    public static int LastClosedFrame = -100;

    public void Hide()
    {
        LastClosedFrame = Time.frameCount;
        IsOpen = false;
        ActiveSlotIndex = -1;
        isKeyboardSelectorMode = false;
        isInControlsView = false;
        isListeningForInput = false;
        isBindingPad = false;
        if (padBindOverlay != null) padBindOverlay.SetActive(false);
        isEditingName = false;

        if (rootCanvasObj != null)
        {
            rootCanvasObj.SetActive(false);
        }

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            if (!Blasphemous.CoopLocal.MultiPlayer.CoopGameSetupPatches.IsAnyCoopModalOpen)
            {
                UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = true;
            }
        }

        // Reanudar el juego
        if (Core.Logic != null)
        {
            Core.Logic.ResumeGame();
        }
        Player2Input.RefreshDeviceAssignment();

        if (Core.Audio != null)
        {
            Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
        }
    }

    private void UpdateHeaderAndViews()
    {
        if (isKeyboardSelectorMode)
        {
            if (rosterPanelObj != null && rosterPanelObj.activeSelf) rosterPanelObj.SetActive(false);
            if (mainPanelRt != null) mainPanelRt.anchoredPosition = Vector2.zero;
            mainViewObj.SetActive(true);
            controlsViewObj.SetActive(false);

            headerTitleText.text = CoopLoc.T("SELECCIONAR JUGADOR PARA TECLADO [F9]", "SELECT PLAYER FOR KEYBOARD [F9]");
            headerTitleText.color = new Color(1f, 0.92f, 0.65f, 1f);
            Blasphemous.CoopLocal.MultiPlayer.CoopCodeLine.SetText(
                headerDeviceText,
                CoopLoc.T("Todos los jugadores usan mando. Elige quién tomará el teclado:", "All players use controllers. Choose who takes the keyboard:"));

            int totalRows = keyboardSelectorSlots.Count + 1;
            if (selectedMainIndex >= totalRows) selectedMainIndex = 0;
            for (int i = 0; i < mainOptionTexts.Count; i++)
            {
                bool used = i < totalRows;
                if (mainOptionTexts[i].gameObject.activeSelf != used) mainOptionTexts[i].gameObject.SetActive(used);
                if (!used) continue;

                string label;
                if (i < keyboardSelectorSlots.Count)
                {
                    int slot = keyboardSelectorSlots[i];
                    var cfg = CoopGameConfig.Slots[slot];
                    string name = CoopPlayerRegistry.GetDisplayName(slot);
                    string devLabel = (cfg.Device >= CoopDeviceType.Gamepad1 && cfg.Device <= CoopDeviceType.Gamepad4 && !string.IsNullOrEmpty(cfg.JoystickKey))
                        ? Blasphemous.CoopLocal.MultiPlayer.CoopPlayerListScreen.ControllerLabel(cfg.JoystickKey)
                        : CoopGameConfig.GetDeviceDisplayName(cfg.Device);
                    label = $"P{slot + 1} - {name}  ({devLabel})";
                }
                else
                {
                    label = CoopLoc.T("Cancelar (mantener solo mandos)", "Cancel (keep controllers only)");
                }

                bool isSel = (i == selectedMainIndex);
                Blasphemous.CoopLocal.MultiPlayer.CoopCodeLine.SetText(mainOptionTexts[i], isSel ? $"►  {label}  ◄" : label);
                mainOptionTexts[i].color = isSel ? new Color(1f, 0.90f, 0.40f, 1f) : new Color(0.75f, 0.75f, 0.75f, 1f);
            }
            legendText.text = CoopLoc.T(
                "[Arriba/Abajo] Elegir jugador   |   [Enter / A] Asignar Teclado   |   [Esc / B / F9] Cancelar",
                "[Up/Down] Choose player   |   [Enter / A] Assign Keyboard   |   [Esc / B / F9] Cancel");
            return;
        }

        if (ActiveSlotIndex < 0 || ActiveSlotIndex >= CoopGameConfig.Slots.Length) return;

        string playerName = CoopPlayerRegistry.GetDisplayName(ActiveSlotIndex);
        Color playerColor = CoopPlayerRegistry.GetLabelColor(ActiveSlotIndex);
        int shownSlot = ActiveSlotIndex;
        if (IsClientMenu(ActiveSlotIndex))
        {
            // The online client's own player lives in a host slot (P2-P4), not in local P1.
            shownSlot = Mathf.Max(LocalMain.Slot, 1);
            playerName = LocalMain.Name;
            playerColor = CoopGameConfig.Palette[Mathf.Clamp(LocalMain.ColorIndex, 0, CoopGameConfig.Palette.Length - 1)].Color;
        }
        headerTitleText.text = CoopLoc.T($"[P{shownSlot + 1} - {playerName}] MENÚ DE OPCIONES", $"[P{shownSlot + 1} - {playerName}] OPTIONS MENU");
        headerTitleText.color = playerColor;

        CoopDeviceType dev = CoopGameConfig.Slots[ActiveSlotIndex].Device;
        string savedJoyKey = CoopGameConfig.Slots[ActiveSlotIndex].JoystickKey;
        string devName = (dev >= CoopDeviceType.Gamepad1 && dev <= CoopDeviceType.Gamepad4 && !string.IsNullOrEmpty(savedJoyKey))
            ? Blasphemous.CoopLocal.MultiPlayer.CoopPlayerListScreen.ControllerLabel(savedJoyKey)
            : CoopGameConfig.GetDeviceDisplayName(dev);
        string lobbyInfo = !string.IsNullOrEmpty(Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.ActiveRoomCode)
            ? CoopLoc.T($"   |   🌐 Código de Sala: {Blasphemous.CoopLocal.MultiPlayer.CoopCodeFont.Mark(Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.ActiveRoomCode)}",
                        $"   |   🌐 Room Code: {Blasphemous.CoopLocal.MultiPlayer.CoopCodeFont.Mark(Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.ActiveRoomCode)}")
            : "";
        Blasphemous.CoopLocal.MultiPlayer.CoopCodeLine.SetText(headerDeviceText, CoopLoc.T($"Dispositivo Actual: {devName}{lobbyInfo}", $"Current Device: {devName}{lobbyInfo}"));
        LayoutRoster();

        mainViewObj.SetActive(!isInControlsView);
        controlsViewObj.SetActive(isInControlsView);

        if (!isInControlsView)
        {
            string[] ids = CurrentOptionIds();
            if (selectedMainIndex >= ids.Length) selectedMainIndex = 0;
            for (int i = 0; i < mainOptionTexts.Count; i++)
            {
                bool used = i < ids.Length;
                if (mainOptionTexts[i].gameObject.activeSelf != used) mainOptionTexts[i].gameObject.SetActive(used);
                if (!used) continue;
                bool isSel = (i == selectedMainIndex);
                string label = OptionLabel(ids[i]);
                Blasphemous.CoopLocal.MultiPlayer.CoopCodeLine.SetText(mainOptionTexts[i], isSel ? $"►  {label}  ◄" : label);
                mainOptionTexts[i].color = isSel ? new Color(1f, 0.90f, 0.40f, 1f) : new Color(0.75f, 0.75f, 0.75f, 1f);
            }
            if (isEditingName)
                legendText.text = CoopLoc.T("Escribe tu nombre   |   [Enter] Confirmar   |   [Esc] Cancelar", "Type your name   |   [Enter] Confirm   |   [Esc] Cancel");
            else
                legendText.text = CoopLoc.T("[Arriba/Abajo] Navegar   |   [Izq/Der] Cambiar opción   |   [A / Enter] Seleccionar   |   [B / Esc] Cerrar", "[Up/Down] Navigate   |   [Left/Right] Change option   |   [A / Enter] Select   |   [B / Esc] Close");
        }
        else
        {
            var bindings = CoopControlsConfig.GetBindings(ActiveSlotIndex);
            bool isKb = (dev == CoopDeviceType.Keyboard);

            for (int i = 0; i < ConfigurableActions.Length; i++)
            {
                CoopAction act = ConfigurableActions[i];
                bool isSel = (i == selectedControlIndex);
                controlActionTexts[i].text = isSel ? $"► {CoopControlsConfig.ActionDisplayName(act)}" : $"  {CoopControlsConfig.ActionDisplayName(act)}";
                controlActionTexts[i].color = isSel ? new Color(1f, 0.92f, 0.45f, 1f) : new Color(0.80f, 0.80f, 0.80f, 1f);

                if (isListeningForInput && isSel)
                {
                    controlValueTexts[i].text = CoopLoc.T("[PRESIONA UNA TECLA/BOTÓN...]", "[PRESS A KEY/BUTTON...]");
                    controlValueTexts[i].color = Color.green;
                }
                else
                {
                    if (isKb)
                    {
                        KeyCode k = bindings.GetKey(act);
                        controlValueTexts[i].text = $"[ {CoopControlsConfig.KeyDisplayName(k)} ]";
                    }
                    else
                    {
                        if (act == CoopAction.Up || act == CoopAction.Down || act == CoopAction.Left || act == CoopAction.Right)
                        {
                            controlValueTexts[i].text = "[ STICK IZQ / D-PAD ]";
                        }
                        else
                        {
                            string padBtn = bindings.GetPadButton(act);
                            controlValueTexts[i].text = $"[ {CoopControlsConfig.PadButtonDisplayName(padBtn)} ]";
                        }
                    }
                    controlValueTexts[i].color = isSel ? new Color(1f, 0.85f, 0.35f, 1f) : new Color(0.90f, 0.75f, 0.30f, 0.90f);
                }
            }

            if (isListeningForInput)
            {
                legendText.text = CoopLoc.T("Presiona la nueva tecla o botón deseado en tu dispositivo... [ESC / B para cancelar]", "Press the new key or button on your device... [ESC / B to cancel]");
            }
            else
            {
                legendText.text = CoopLoc.T("[Arriba/Abajo] Navegar   |   [A / Enter] Reasignar Tecla/Botón   |   [B / Esc] Volver", "[Up/Down] Navigate   |   [A / Enter] Rebind Key/Button   |   [B / Esc] Back");
            }
        }
    }

    private void Update()
    {
        if (!IsOpen || ActiveSlotIndex < 0) return;

        // Back on the main menu (match ended under the open menu): close it
        if (CoopGameplayState.IsOnMainMenu())
        {
            Hide();
            return;
        }

        if (rosterPanelObj != null && rosterPanelObj.activeSelf && Time.unscaledTime >= nextRosterRefresh) RefreshRoster();

        if (listenCooldownTimer > 0f)
        {
            listenCooldownTimer -= Time.unscaledDeltaTime;
            return;
        }

        if (isBindingPad)
        {
            ProcessPadBinding();
            return;
        }

        if (isKeyboardSelectorMode)
        {
            ProcessKeyboardSelectorInput();
            return;
        }

        if (isListeningForInput)
        {
            ProcessInputListening();
            return;
        }

        if (isEditingName)
        {
            ProcessNameEditing();
            return;
        }

        ProcessNavigationInput();
    }

    private void ProcessInputListening()
    {
        CoopDeviceType dev = CoopGameConfig.Slots[ActiveSlotIndex].Device;
        bool isKb = (dev == CoopDeviceType.Keyboard);
        var bindings = CoopControlsConfig.GetBindings(ActiveSlotIndex);
        CoopAction targetAction = ConfigurableActions[selectedControlIndex];

        if (isKb)
        {
            // Cancelar con Escape
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                isListeningForInput = false;
                listenCooldownTimer = 0.2f;
                UpdateHeaderAndViews();
                return;
            }

            // Escanear todas las teclas de KeyCode
            foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
            {
                if (Input.GetKeyDown(k))
                {
                    // Ignorar clics de ratón no deseados
                    if (k >= KeyCode.Mouse0 && k <= KeyCode.Mouse6) continue;

                    bindings.SetKey(targetAction, k);
                    CoopControlsConfig.Save();
                    isListeningForInput = false;
                    listenCooldownTimer = 0.2f;

                    if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
                    UpdateHeaderAndViews();
                    return;
                }
            }
        }
        else
        {
            var pad = Player2Pad.GetPadForSlot(ActiveSlotIndex);
            if (pad == null)
            {
                isListeningForInput = false;
                UpdateHeaderAndViews();
                return;
            }

            // Cancelar con B/Círculo si la acción a remapear no es Parry/Cancel
            if (Player2Pad.GetCancelDown(pad) && targetAction != CoopAction.Parry)
            {
                isListeningForInput = false;
                listenCooldownTimer = 0.2f;
                UpdateHeaderAndViews();
                return;
            }

            // Escanear botones del mando
            if (pad.ButtonElementIdentifiers != null)
            {
                foreach (var ident in pad.ButtonElementIdentifiers)
                {
                    if (pad.GetButtonDownById(ident.id))
                    {
                        bindings.SetPadButton(targetAction, ident.name);
                        CoopControlsConfig.Save();
                        isListeningForInput = false;
                        listenCooldownTimer = 0.2f;

                        if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
                        UpdateHeaderAndViews();
                        return;
                    }
                }
            }

            // Escanear ejes del mando (Gatillos LT / RT)
            if (pad.AxisElementIdentifiers != null)
            {
                foreach (var ident in pad.AxisElementIdentifiers)
                {
                    // No capturar stick izquierdo para acciones de combate
                    if (ident.name.IndexOf("stick", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    if (Mathf.Abs(pad.GetAxisById(ident.id)) >= 0.65f)
                    {
                        bindings.SetPadButton(targetAction, ident.name);
                        CoopControlsConfig.Save();
                        isListeningForInput = false;
                        listenCooldownTimer = 0.25f;

                        if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
                        UpdateHeaderAndViews();
                        return;
                    }
                }
            }
        }
    }

    private void ProcessNavigationInput()
    {
        CoopDeviceType dev = CoopGameConfig.Slots[ActiveSlotIndex].Device;
        bool isKb = (dev == CoopDeviceType.Keyboard);
        var pad = IsClientMenu(ActiveSlotIndex)
            ? (Player2Pad.ResolveOnlinePad(LocalMain) ?? Player2Pad.GetPadForSlot(ActiveSlotIndex) ?? Player2Pad.P1Pad)
            : (Player2Pad.GetPadForSlot(ActiveSlotIndex) ?? (ActiveSlotIndex == 0 ? Player2Pad.P1Pad : null));

        // El menú se maneja con teclado Y mando a la vez (por si uno falla), sea cual sea el dispositivo asignado al jugador.
        bool navUp = Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.UpArrow) || Player2Pad.GetUp(pad);
        bool navDown = Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.DownArrow) || Player2Pad.GetDown(pad);
        bool confirm = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.K) || Player2Pad.GetSelectDown(pad);
        bool cancel = Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Backspace) || Input.GetKeyDown(KeyCode.Tab) || Player2Pad.GetCancelDown(pad);

        if (!isInControlsView)
        {
            bool navLeft = Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.LeftArrow) || Player2Pad.GetLeft(pad);
            bool navRight = Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.RightArrow) || Player2Pad.GetRight(pad);
            if (navLeft || navRight)
            {
                string sel = CurrentOptionIds()[Mathf.Clamp(selectedMainIndex, 0, CurrentOptionIds().Length - 1)];
                if (sel == "camera")
                {
                    CameraTargetDebugToggle.CycleMode(navRight ? 1 : -1);
                    if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                    UpdateHeaderAndViews();
                    listenCooldownTimer = 0.18f;
                    return;
                }
                if (sel == "keyboard")
                {
                    CycleKeyboardOption();
                    UpdateHeaderAndViews();
                    listenCooldownTimer = 0.18f;
                    return;
                }
                if (sel == "dmgnums")
                {
                    CoopGameConfig.ShowDamageNumbers = !CoopGameConfig.ShowDamageNumbers;
                    CoopGameConfig.Save();
                    if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                    UpdateHeaderAndViews();
                    listenCooldownTimer = 0.18f;
                    return;
                }
                if (sel == "statusbars")
                {
                    CoopGameConfig.ShowElementalStatusBars = !CoopGameConfig.ShowElementalStatusBars;
                    CoopGameConfig.Save();
                    if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                    UpdateHeaderAndViews();
                    listenCooldownTimer = 0.18f;
                    return;
                }
                if (IsClientMenu(ActiveSlotIndex) && (sel == "color" || sel == "skin"))
                {
                    CycleCosmetic(sel, navRight ? 1 : -1);
                    listenCooldownTimer = 0.18f;
                    return;
                }
            }
        }

        if (navUp)
        {
            if (!isInControlsView)
            {
                selectedMainIndex = (selectedMainIndex - 1 + CurrentOptionIds().Length) % CurrentOptionIds().Length;
            }
            else
            {
                selectedControlIndex = (selectedControlIndex - 1 + ConfigurableActions.Length) % ConfigurableActions.Length;
            }
            listenCooldownTimer = 0.18f;
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            UpdateHeaderAndViews();
            return;
        }

        if (navDown)
        {
            if (!isInControlsView)
            {
                selectedMainIndex = (selectedMainIndex + 1) % CurrentOptionIds().Length;
            }
            else
            {
                selectedControlIndex = (selectedControlIndex + 1) % ConfigurableActions.Length;
            }
            listenCooldownTimer = 0.18f;
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            UpdateHeaderAndViews();
            return;
        }

        if (confirm)
        {
            listenCooldownTimer = 0.2f;
            if (!isInControlsView)
            {
                ExecuteMainOption(selectedMainIndex);
            }
            else
            {
                // Iniciar escucha de input para reasignar la acción seleccionada
                CoopAction act = ConfigurableActions[selectedControlIndex];
                if (!isKb && (act == CoopAction.Up || act == CoopAction.Down || act == CoopAction.Left || act == CoopAction.Right))
                {
                    // En mando, los ejes del stick izquierdo no se reasignan manualmente
                    if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ButtonPress");
                    return;
                }
                isListeningForInput = true;
                listenCooldownTimer = 0.2f;
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ButtonPress");
                UpdateHeaderAndViews();
            }
            return;
        }

        if (cancel)
        {
            listenCooldownTimer = 0.2f;
            if (isInControlsView)
            {
                isInControlsView = false;
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                UpdateHeaderAndViews();
            }
            else
            {
                Hide();
            }
        }
    }

    private void ExecuteMainOption(int index)
    {
        string[] ids = CurrentOptionIds();
        if (index < 0 || index >= ids.Length) return;
        switch (ids[index])
        {
            case "resume":
                Hide();
                break;

            case "to_keyboard":
                Player2Input.ApplyKeyboardPlayer(ActiveSlotIndex, announce: true);
                CoopGameConfig.Save();
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
                if (selectedMainIndex >= CurrentOptionIds().Length) selectedMainIndex = 0;
                UpdateHeaderAndViews();
                break;

            case "to_controller":
            case "bind_pad":
                StartPadBinding();
                break;

            case "online":
                ToggleOnlineRoom();
                UpdateHeaderAndViews();
                break;

            case "copy":
                string code = Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.ActiveRoomCode;
                if (!string.IsNullOrEmpty(code))
                {
                    GUIUtility.systemCopyBuffer = code;
                    if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
                    if (UIController.instance != null) UIController.instance.ShowPopUp(CoopLoc.T("Código copiado: ", "Code copied: ") + code, string.Empty, 2f, blockPlayer: false);
                }
                else if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                break;

            case "controls":
                isInControlsView = true;
                selectedControlIndex = 0;
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                UpdateHeaderAndViews();
                break;

            case "reset":
                CoopControlsConfig.ResetBindingsToDefault(ActiveSlotIndex);
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/UnequipItem");
                UpdateHeaderAndViews();
                break;

            case "exit":
                ExitToMainMenu();
                break;

            case "name":
                isEditingName = true;
                nameBuffer = LocalMain.Name ?? "";
                listenCooldownTimer = 0.15f;
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ButtonPress");
                UpdateHeaderAndViews();
                break;

            case "camera":
                CameraTargetDebugToggle.CycleMode(1);
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                UpdateHeaderAndViews();
                break;

            case "keyboard":
                CycleKeyboardOption();
                UpdateHeaderAndViews();
                break;

            case "dmgnums":
                CoopGameConfig.ShowDamageNumbers = !CoopGameConfig.ShowDamageNumbers;
                CoopGameConfig.Save();
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                UpdateHeaderAndViews();
                break;

            case "statusbars":
                CoopGameConfig.ShowElementalStatusBars = !CoopGameConfig.ShowElementalStatusBars;
                CoopGameConfig.Save();
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
                UpdateHeaderAndViews();
                break;

            case "color":
            case "skin":
                CycleCosmetic(ids[index], 1);
                break;
        }
    }

    private void StartPadBinding()
    {
        if (padBindOverlay == null || ActiveSlotIndex < 0) return;
        isBindingPad = true;
        padBindCooldown = 0.35f;
        padBindLastCount = -1;
        string pName = CoopPlayerRegistry.GetDisplayName(ActiveSlotIndex);
        padBindTitleText.text = CoopLoc.T(
            $"Pulsa cualquier botón del mando para P{ActiveSlotIndex + 1} ({pName})",
            $"Press any controller button for P{ActiveSlotIndex + 1} ({pName})");
        padBindLegendText.text = CoopLoc.T(
            "[Esc / Select (Back) del mando] Cancelar",
            "[Esc / Controller Back (Select)] Cancel");
        padBindErrorText.text = "";
        UpdatePadBindInfo();
        padBindOverlay.SetActive(true);
        padBindOverlay.transform.SetAsLastSibling();
        if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ButtonPress");
    }

    private void StopPadBinding()
    {
        isBindingPad = false;
        if (padBindOverlay != null) padBindOverlay.SetActive(false);
        listenCooldownTimer = 0.25f;
        UpdateHeaderAndViews();
    }

    private void UpdatePadBindInfo()
    {
        int count = Rewired.ReInput.isReady && Rewired.ReInput.controllers != null && Rewired.ReInput.controllers.Joysticks != null
            ? Rewired.ReInput.controllers.Joysticks.Count : 0;
        if (count == padBindLastCount) return;
        padBindLastCount = count;
        padBindInfoText.text = count == 0
            ? CoopLoc.T("No hay mandos conectados: conecta uno", "No controllers connected: plug one in")
            : CoopLoc.T($"Mandos conectados: {count}", $"Connected controllers: {count}");
    }

    private void ProcessPadBinding()
    {
        UpdatePadBindInfo();
        if (padBindCooldown > 0f)
        {
            padBindCooldown -= Time.unscaledDeltaTime;
            return;
        }

        if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Backspace))
        {
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            StopPadBinding();
            return;
        }

        bool cancelButton;
        Rewired.Joystick pad = Player2Pad.ScanButtonPress(out cancelButton);
        if (pad == null) return;
        if (cancelButton)
        {
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            StopPadBinding();
            return;
        }

        string err = Player2Input.TryAssignControllerToSlot(ActiveSlotIndex, pad);
        if (err != null)
        {
            padBindErrorText.text = err;
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            return;
        }

        if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
        StopPadBinding();
    }

    private void ProcessKeyboardSelectorInput()
    {
        kbSelectorNav.Read();
        int count = keyboardSelectorSlots.Count + 1;
        if (kbSelectorNav.Up)
        {
            selectedMainIndex = (selectedMainIndex - 1 + count) % count;
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            UpdateHeaderAndViews();
            return;
        }
        if (kbSelectorNav.Down)
        {
            selectedMainIndex = (selectedMainIndex + 1) % count;
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
            UpdateHeaderAndViews();
            return;
        }
        if (kbSelectorNav.Cancel || Input.GetKeyDown(KeyCode.F9) || Input.GetKeyDown(KeyCode.Backspace))
        {
            Hide();
            return;
        }
        if (kbSelectorNav.Confirm || Input.GetKeyDown(KeyCode.Space))
        {
            if (selectedMainIndex >= 0 && selectedMainIndex < keyboardSelectorSlots.Count)
            {
                int chosenSlot = keyboardSelectorSlots[selectedMainIndex];
                Player2Input.ApplyKeyboardPlayer(chosenSlot, announce: true);
                CoopGameConfig.Save();
                if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
            }
            Hide();
        }
    }

    private static string KeyboardOwnerLabel()
    {
        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient
            && Blasphemous.CoopLocal.MultiPlayer.OnlineLocalPlayers.Count > 0)
        {
            var locals = Blasphemous.CoopLocal.MultiPlayer.OnlineLocalPlayers.All;
            string found = null;
            for (int i = 0; i < locals.Count; i++)
            {
                var lp = locals[i];
                if (lp.Device == Blasphemous.CoopLocal.MultiPlayer.OnlineLocalDevice.Keyboard
                    || lp.Device == Blasphemous.CoopLocal.MultiPlayer.OnlineLocalDevice.Auto)
                {
                    int displaySlot = lp.Slot >= 0 ? lp.Slot + 1 : (i + 1);
                    found = $"P{displaySlot} ({lp.Name})";
                    break;
                }
            }
            if (found == null) found = CoopLoc.T("Solo mando", "Gamepad only");
            return locals.Count >= 2 ? $"◄ {found} ►" : found;
        }

        int activeCount = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;
        int localCount = 0;
        string holder = null;
        for (int i = 0; i < activeCount; i++)
        {
            if (CoopGameConfig.Slots[i].Device == CoopDeviceType.RemoteSteam) continue;
            localCount++;
            if (holder == null && CoopGameConfig.Slots[i].Device == CoopDeviceType.Keyboard)
            {
                holder = $"P{i + 1} ({CoopPlayerRegistry.GetDisplayName(i)})";
            }
        }
        if (holder == null) holder = CoopLoc.T("Ninguno", "None");
        return localCount >= 2 ? $"◄ {holder} ►" : holder;
    }

    private static void CycleKeyboardOption()
    {
        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient)
        {
            Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.CycleLocalOnlineDevices();
        }
        else
        {
            Player2Input.CycleKeyboardPlayer();
        }
    }

    /// <summary>Online client: cycles color or skin by <paramref name="dir"/> and sends it to the host.</summary>
    private void CycleCosmetic(string id, int dir)
    {
        var me = LocalMain;
        int color = me.ColorIndex;
        string skin = me.SkinId;
        if (id == "color")
        {
            int n = CoopGameConfig.Palette.Length;
            color = ((color + dir) % n + n) % n;
        }
        else
        {
            int n = CoopGameConfig.AvailableSkins.Length;
            int i = CoopGameConfig.GetSkinIndex(skin);
            skin = CoopGameConfig.AvailableSkins[((i + dir) % n + n) % n].Id;
        }
        Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.SetLocalCosmetics(me.Name, color, skin);
        if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/ChangeTab");
        UpdateHeaderAndViews();
    }

    /// <summary>Online client: typing the new name (Enter confirms and sends it, Esc cancels).</summary>
    private void ProcessNameEditing()
    {
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            isEditingName = false;
            listenCooldownTimer = 0.2f;
            UpdateHeaderAndViews();
            return;
        }

        bool confirm = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
        string typed = Input.inputString;
        if (!string.IsNullOrEmpty(typed))
        {
            foreach (char c in typed)
            {
                if (c == '\b') { if (nameBuffer.Length > 0) nameBuffer = nameBuffer.Substring(0, nameBuffer.Length - 1); }
                else if (c == '\n' || c == '\r') confirm = true;
                else if (c >= 32 && c != 127 && nameBuffer.Length < CoopGameConfig.MaxPlayerNameLength) nameBuffer += c;
            }
        }

        if (confirm)
        {
            isEditingName = false;
            listenCooldownTimer = 0.2f;
            var me = LocalMain;
            Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.SetLocalCosmetics(nameBuffer, me.ColorIndex, me.SkinId);
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/EquipItem");
        }
        UpdateHeaderAndViews();
    }

    /// <summary>Abre o cierra la sala online en plena partida (solo el anfitrión). Al abrirla se reserva un puesto online libre.</summary>
    private void ToggleOnlineRoom()
    {
        var lobby = Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.Instance;
        if (Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.IsHost)
        {
            lobby.LeaveLobby();
            if (Core.Audio != null) Core.Audio.PlayOneShot("event:/SFX/UI/UnequipItem");
            return;
        }

        // Garantiza al menos un puesto online libre (si no hay ninguno, usa el primer puesto sin asignar)
        bool hasRemote = false;
        for (int i = 1; i < 4; i++) if (CoopGameConfig.Slots[i].Device == CoopDeviceType.RemoteSteam) hasRemote = true;
        if (!hasRemote)
        {
            for (int i = 1; i < 4; i++)
            {
                if (CoopGameConfig.Slots[i].Device == CoopDeviceType.Unassigned || CoopPlayerRegistry.GetSlot(i)?.Instance == null)
                {
                    CoopGameConfig.AssignDevice(i, CoopDeviceType.RemoteSteam);
                    CoopGameConfig.IsCoopEnabled = true;
                    CoopGameConfig.PlayerCount = Mathf.Max(CoopGameConfig.PlayerCount, i + 1);
                    break;
                }
            }
        }

        lobby.CreateHostLobby((success, code) =>
        {
            if (Core.Audio != null) Core.Audio.PlayOneShot(success ? "event:/SFX/UI/EquipItem" : "event:/SFX/UI/ChangeTab");
            if (UIController.instance != null)
                UIController.instance.ShowPopUp(success ? (CoopLoc.T("Sala abierta. Código: ", "Room open. Code: ") + code) : CoopLoc.T("No se pudo abrir la sala", "Could not open room"), string.Empty, 3f, blockPlayer: false);
            if (IsOpen) UpdateHeaderAndViews();
        });
    }

    private void ExitToMainMenu()
    {
        if (Core.LevelManager != null && Core.LevelManager.InsideChangeLevel)
        {
            return;
        }

        Hide();
        CoopGameSetupUI.Hide();
        Blasphemous.CoopLocal.MultiPlayer.CoopMatchConfigUI.Hide();
        Blasphemous.CoopLocal.MultiPlayer.CoopPrematchChoiceUI.Hide();
        Blasphemous.CoopLocal.MultiPlayer.CoopJoinLobbyUI.Hide();
        Player2MenuView.SetActivePlayer(0);
        CoopMenuOwnerBanner.HideAll();

        try
        {
            // Guardado integral de persistencia vanilla y cooperativo (antes de cerrar la sesión del host)
            bool isClient = Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient;
            if (!isClient)
            {
                if (Core.Persistence != null)
                {
                    Core.Persistence.SaveGame(true);
                }
                CoopSaveManager.SaveCurrentSlot();
            }

            if (Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.State != Blasphemous.CoopLocal.MultiPlayer.LobbyConnectionState.Disconnected)
            {
                Blasphemous.CoopLocal.MultiPlayer.CoopLobbyManager.Instance.LeaveLobby();
            }

            if (Core.Logic != null)
            {
                Core.Logic.ResumeGame();
            }

            if (UIController.instance != null)
            {
                UIController.instance.HideInventory();
                UIController.instance.HidePauseMenu();
                UIController.instance.HideMiriamTimer();
                UIController.instance.HideBossHealth();
            }

            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
                UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = true;
            }

            if (Core.Logic != null)
            {
                Core.Logic.LoadMenuScene(true);
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.Log($"[CoopPlayerPauseMenu] Error saliendo al menú principal: {ex.Message}");
        }
    }
}

[HarmonyLib.HarmonyPatch(typeof(Gameplay.UI.UIController), "Update")]
internal static class UIController_Update_CoopPause_Patch
{
    private static int lastVanillaUiFrame = -100;
    private static System.Reflection.FieldInfo blockingWidgetsField;

    /// <summary>True while any vanilla menu/popup/widget is open or closing, so Esc must be left to vanilla.</summary>
    private static bool VanillaUiBusy(Gameplay.UI.UIController ui)
    {
        try
        {
            if (ui == null) return false;
            if (ui.IsShowingMenu || ui.IsShowingPopUp() || ui.IsTutorialActive()) return true;
            var dialog = ui.GetDialog();
            if (dialog != null && dialog.IsShowingDialog()) return true;
            if (Core.Input != null && Core.Input.HasBlocker("INVENTORY")) return true;
            if (PrieDieuCoopSync.IsKneeling) return true;
            if (blockingWidgetsField == null)
                blockingWidgetsField = HarmonyLib.AccessTools.Field(typeof(Gameplay.UI.UIController), "allUIBLockingWidgets");
            var list = blockingWidgetsField != null ? blockingWidgetsField.GetValue(ui) as System.Collections.IList : null;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var w = list[i] as Gameplay.UI.Others.MenuLogic.BasicUIBlockingWidget;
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

    private static bool Prefix(Gameplay.UI.UIController __instance)
    {
        if (CoopPlayerPauseMenu.IsOpen || CoopDebugMenu.IsOpen || Time.frameCount - CoopPlayerPauseMenu.LastClosedFrame <= 1)
        {
            return false;
        }

        // Cliente online: Esc / Start abre el menú de configuración del mod para SU jugador (local, sin pausar el juego)
        // en lugar del menú vanilla, y el anfitrión ya no lo abre en su pantalla.
        if (Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.IsOnlineClient)
        {
            if (VanillaUiBusy(__instance))
            {
                lastVanillaUiFrame = Time.frameCount;
                return true;
            }
            if (Time.frameCount - lastVanillaUiFrame <= 10 || Time.frameCount - CoopPlayerPauseMenu.LastClosedFrame <= 2)
                return true;
            int slot = CoopGameplayState.IsInMatch() ? ClientPausePressedSlot() : -1;
            if (slot >= 0)
            {
                CoopPlayerPauseMenu.OpenMenu(slot);
                return false;
            }
        }
        return true;
    }

    /// <summary>Puesto del jugador local de este cliente que acaba de pulsar su botón de pausa (Tab en teclado, R3 / Start en mando), o -1.</summary>
    private static int ClientPausePressedSlot()
    {
        if (Gameplay.UI.UIController.instance != null && Gameplay.UI.UIController.instance.IsShowingMenu) return -1;
        var locals = Blasphemous.CoopLocal.MultiPlayer.OnlineLocalPlayers.All;
        int[] mine = Blasphemous.CoopLocal.MultiPlayer.CoopNetworkManager.LocalAssignedSlots;
        if (locals.Count == 0)
        {
            Rewired.Joystick fallbackPad = Player2Pad.GetPadForSlot(0) ?? Player2Pad.Pad;
            bool pressed = Input.GetKeyDown(KeyCode.Tab) || Player2Pad.GetHostMenuDown(fallbackPad);
            return (pressed && mine.Length > 0) ? mine[0] : -1;
        }
        for (int k = 0; k < locals.Count; k++)
        {
            var p = locals[k];
            int slot = p.Slot >= 0 ? p.Slot : (k < mine.Length ? mine[k] : -1);
            if (slot < 0) continue;
            bool pressed = false;
            if (p.Device == Blasphemous.CoopLocal.MultiPlayer.OnlineLocalDevice.Auto || p.Device == Blasphemous.CoopLocal.MultiPlayer.OnlineLocalDevice.Keyboard)
                pressed = Input.GetKeyDown(KeyCode.Tab);
            Rewired.Joystick pad = Player2Pad.ResolveOnlinePad(p);
            if (!pressed && pad != null) pressed = Player2Pad.GetHostMenuDown(pad);
            if (pressed) return slot;
        }
        return -1;
    }
}
