using System.Text;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Interfaz gráfica para que un jugador invitado ingrese el Código de Sala y se una a la partida del Anfitrión a través
/// de Steam P2P. Solo pide el código y cuántos jugadores entran con este PC; tras entrar en la sala comprueba que haya
/// sitio para todos, muestra la pantalla de personalización (un jugador por página) y después envía el handshake.
/// </summary>
public class CoopJoinLobbyUI : MonoBehaviour
{
    private static CoopJoinLobbyUI _instance;
    public static CoopJoinLobbyUI Instance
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

    private enum Stage
    {
        /// <summary>Editing the room code / number of players.</summary>
        Form,
        /// <summary>Searching / entering the Steam lobby.</summary>
        Connecting,
        /// <summary>In the lobby, customizing the local players (handshake not sent yet).</summary>
        Customizing,
        /// <summary>Handshake sent: waiting for the host to accept / start the match.</summary>
        Waiting
    }

    private GameObject rootCanvasObj;
    private GameObject joinPanelObj;
    private Text headerTitleText;
    private Text headerSubtitleText;

    // Campos interactivos
    private Text roomCodeValueText;
    private Text playerCountValueText;
    private Text statusFeedbackText;
    private Text connectButtonText;
    private Image connectButtonBg;
    private Text legendText;

    private CoopPlayerCustomizeScreen customizeScreen;

    // Estado del modal
    private const int RowCode = 0, RowPlayers = 1, ConnectRow = 2, RowCount = 3;
    private int selectedRowIndex = 0;
    private int localCount = 1;        // jugadores locales que entran con este PC (1-3)
    private string currentRoomCode = "";
    private Stage stage = Stage.Form;

    private bool isEditingCode = false;   // el código de sala solo se edita tras pulsar Enter (las flechas/WASD no escriben)
    private float inputCooldown = 0f;
    private float cursorBlinkTimer = 0f;
    private bool cursorVisible = true;
    private readonly CoopMenuNav nav = new CoopMenuNav();

    private static string DefaultLegend => CoopLoc.T(
        "[Arriba/Abajo] Seleccionar   |   [Izq/Der] Cambiar   |   [Enter / A] Editar / Conectar   |   [Ctrl+V] Pegar   |   [Esc / B] Cancelar",
        "[Up/Down] Select   |   [Left/Right] Change   |   [Enter / A] Edit / Connect   |   [Ctrl+V] Paste   |   [Esc / B] Cancel");
    private static string WaitingLegend => CoopLoc.T("[Esc / B] Salir de la sala", "[Esc / B] Leave room");

    private static readonly Color ErrorColor = new Color(1f, 0.40f, 0.40f, 1f);
    private static readonly Color InfoColor = new Color(0.35f, 0.85f, 1f, 1f);
    private static readonly Color OkColor = new Color(0.35f, 1f, 0.45f, 1f);

    private Action onJoinedSuccessCallback;
    private Action onBackCallback;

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

        GameObject go = new GameObject("CoopJoinLobbyUI", typeof(RectTransform));
        UnityEngine.Object.DontDestroyOnLoad(go);
        _instance = go.AddComponent<CoopJoinLobbyUI>();
        _instance.BuildInterface();
    }

    public static void Show(Action onJoined = null, Action onBack = null)
    {
        CreateUI();
        _instance.onJoinedSuccessCallback = onJoined;
        _instance.onBackCallback = onBack;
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

        rootCanvasObj = new GameObject("JoinLobbyCanvas");
        rootCanvasObj.transform.SetParent(transform, false);
        Canvas canvas = rootCanvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32500;

        CanvasScaler scaler = rootCanvasObj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        rootCanvasObj.AddComponent<GraphicRaycaster>();

        // Fondo oscuro total
        GameObject darkOverlay = CreateUiElement("DarkOverlay", rootCanvasObj.transform);

        RectTransform doRt = darkOverlay.GetComponent<RectTransform>();
        doRt.anchorMin = Vector2.zero;
        doRt.anchorMax = Vector2.one;
        doRt.sizeDelta = Vector2.zero;
        Image doImg = darkOverlay.AddComponent<Image>();
        doImg.color = new Color(0.03f, 0.03f, 0.04f, 0.90f);
        CoopUiStyle.StyleOverlay(doImg);

        // Panel Central
        GameObject panelObj = CreateUiElement("Panel", rootCanvasObj.transform);
        joinPanelObj = panelObj;

        RectTransform panelRt = panelObj.GetComponent<RectTransform>();
        panelRt.anchorMin = new Vector2(0.5f, 0.5f);
        panelRt.anchorMax = new Vector2(0.5f, 0.5f);
        panelRt.pivot = new Vector2(0.5f, 0.5f);
        panelRt.sizeDelta = new Vector2(850f, 500f);

        Image pnlImg = panelObj.AddComponent<Image>();
        pnlImg.color = new Color(0.08f, 0.08f, 0.10f, 0.98f);
        Outline pnlOut = panelObj.AddComponent<Outline>();
        pnlOut.effectColor = new Color(0.75f, 0.55f, 0.20f, 0.85f);
        pnlOut.effectDistance = new Vector2(2.5f, -2.5f);
        CoopUiStyle.StylePanel(panelObj);

        // Título Principal
        GameObject hdrObj = CreateUiElement("Title", panelObj.transform);

        RectTransform hdrRt = hdrObj.GetComponent<RectTransform>();
        hdrRt.anchoredPosition = new Vector2(0f, 200f);
        hdrRt.sizeDelta = new Vector2(800f, 40f);
        headerTitleText = hdrObj.AddComponent<Text>();
        headerTitleText.font = gameFont;
        headerTitleText.fontSize = 24;
        headerTitleText.alignment = TextAnchor.MiddleCenter;
        headerTitleText.color = new Color(1f, 0.88f, 0.45f, 1f);
        headerTitleText.text = "UNIRSE A SALA CO-OP (STEAM P2P)";
        CoopUiStyle.StyleTitle(headerTitleText);
        CoopUiStyle.AddDivider(panelObj.transform, new Vector2(0f, 143f), 700f);

        // Subtítulo
        GameObject subObj = CreateUiElement("Subtitle", panelObj.transform);

        RectTransform subRt = subObj.GetComponent<RectTransform>();
        subRt.anchoredPosition = new Vector2(0f, 165f);
        subRt.sizeDelta = new Vector2(800f, 30f);
        headerSubtitleText = subObj.AddComponent<Text>();
        headerSubtitleText.font = gameFont;
        headerSubtitleText.fontSize = 15;
        headerSubtitleText.alignment = TextAnchor.MiddleCenter;
        headerSubtitleText.color = new Color(0.75f, 0.75f, 0.75f, 1f);
        headerSubtitleText.text = "Introduce el Código de Sala proporcionado por el Anfitrión para entrar en su mundo";

        // Fila 0: Código de Sala
        roomCodeValueText = CreateConfigRow(panelObj.transform, RowCode, 95f, "CÓDIGO DE SALA:", "[ HAZ CLICK O ESCRIBE AQUÍ ]");

        // Fila 1: cuántos jugadores locales entran con este PC
        playerCountValueText = CreateConfigRow(panelObj.transform, RowPlayers, 35f, "JUGADORES EN ESTE PC:", "◄ 1 ►");

        // Estado / Feedback
        GameObject stObj = CreateUiElement("StatusFeedback", panelObj.transform);

        RectTransform stRt = stObj.GetComponent<RectTransform>();
        stRt.anchoredPosition = new Vector2(0f, -40f);
        stRt.sizeDelta = new Vector2(780f, 60f);
        statusFeedbackText = stObj.AddComponent<Text>();
        statusFeedbackText.font = gameFont;
        statusFeedbackText.fontSize = 16;
        statusFeedbackText.alignment = TextAnchor.MiddleCenter;
        statusFeedbackText.color = new Color(0.85f, 0.85f, 0.85f, 1f);
        statusFeedbackText.text = "[ Ingresa el código y presiona CONECTARSE ]";

        // Botón Conectarse
        GameObject connBtnObj = CreateUiElement("ConnectButton", panelObj.transform);

        RectTransform cbRt = connBtnObj.GetComponent<RectTransform>();
        cbRt.anchoredPosition = new Vector2(0f, -120f);
        cbRt.sizeDelta = new Vector2(520f, 48f);
        connectButtonBg = connBtnObj.AddComponent<Image>();
        connectButtonBg.color = new Color(0.12f, 0.28f, 0.16f, 0.95f);
        Outline cbOut = connBtnObj.AddComponent<Outline>();
        cbOut.effectColor = new Color(0.35f, 0.85f, 0.45f, 0.8f);
        CoopUiStyle.StyleCard(connBtnObj);

        GameObject cbTxtObj = CreateUiElement("Text", connBtnObj.transform);

        RectTransform cbtRt = cbTxtObj.GetComponent<RectTransform>();
        cbtRt.sizeDelta = new Vector2(500f, 45f);
        connectButtonText = cbTxtObj.AddComponent<Text>();
        connectButtonText.font = gameFont;
        connectButtonText.fontSize = 20;
        connectButtonText.alignment = TextAnchor.MiddleCenter;
        connectButtonText.color = Color.white;
        connectButtonText.text = "CONECTARSE (ENTER)";

        // Barra inferior de atajos
        GameObject lgdObj = CreateUiElement("Legend", panelObj.transform);

        RectTransform lgdRt = lgdObj.GetComponent<RectTransform>();
        lgdRt.anchoredPosition = new Vector2(0f, -210f);
        lgdRt.sizeDelta = new Vector2(800f, 30f);
        legendText = lgdObj.AddComponent<Text>();
        legendText.font = gameFont;
        legendText.fontSize = 14;
        legendText.alignment = TextAnchor.MiddleCenter;
        legendText.color = new Color(0.65f, 0.65f, 0.65f, 1f);
        legendText.text = DefaultLegend;

        // Pantalla de personalización (misma capa / estilo; oculta hasta entrar en la sala)
        customizeScreen = new CoopPlayerCustomizeScreen(rootCanvasObj.transform, gameFont);

        rootCanvasObj.SetActive(false);
    }

    private Text CreateConfigRow(Transform parent, int rowIndex, float posY, string label, string defaultValue)
    {
        GameObject rowObj = CreateUiElement($"Row_{rowIndex}", parent);

        RectTransform rRt = rowObj.GetComponent<RectTransform>();
        rRt.anchoredPosition = new Vector2(0f, posY);
        rRt.sizeDelta = new Vector2(760f, 50f);

        // Etiqueta
        GameObject lblObj = CreateUiElement("Label", rowObj.transform);

        RectTransform lRt = lblObj.GetComponent<RectTransform>();
        lRt.anchoredPosition = new Vector2(-180f, 0f);
        lRt.sizeDelta = new Vector2(360f, 40f);
        Text lTxt = lblObj.AddComponent<Text>();
        lTxt.font = gameFont;
        lTxt.fontSize = 18;
        lTxt.alignment = TextAnchor.MiddleRight;
        lTxt.color = new Color(0.80f, 0.80f, 0.80f, 1f);
        lTxt.text = label;

        // Valor / Entrada
        GameObject valObj = CreateUiElement("Value", rowObj.transform);

        RectTransform vRt = valObj.GetComponent<RectTransform>();
        vRt.anchoredPosition = new Vector2(160f, 0f);
        vRt.sizeDelta = new Vector2(340f, 40f);
        Text vTxt = valObj.AddComponent<Text>();
        vTxt.font = gameFont;
        vTxt.fontSize = 18;
        vTxt.alignment = TextAnchor.MiddleLeft;
        vTxt.color = new Color(1f, 0.90f, 0.45f, 1f);
        vTxt.text = defaultValue;

        return vTxt;
    }

    private void Open()
    {
        BuildInterface();
        IsOpen = true;
        selectedRowIndex = 0;
        isEditingCode = false;
        localCount = 1;
        stage = Stage.Form;
        inputCooldown = 0.25f;
        customizeScreen.Hide();
        joinPanelObj.SetActive(true);
        SetStatus(CoopLoc.T("[ Ingresa el código y presiona CONECTARSE ]", "[ Enter the code and press CONNECT ]"), new Color(0.85f, 0.85f, 0.85f, 1f));

        UpdateDisplay();
        rootCanvasObj.SetActive(true);
        CoopUiFontScaler.NotifyMenuShown();
        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
    }

    private void SetStatus(string text, Color color)
    {
        CoopCodeLine.SetText(statusFeedbackText, text);
        statusFeedbackText.color = color;
    }

    /// <summary>El anfitrión aceptó la conexión pero aún está configurando la partida: se muestra el estado de espera.</summary>
    internal static void ShowWaitingForHost()
    {
        if (_instance == null || !IsOpen || _instance.stage != Stage.Waiting) return;
        _instance.SetStatus(CoopLoc.T("✔ Conectado. Esperando a que el anfitrión inicie la partida...", "✔ Connected. Waiting for the host to start the match..."), OkColor);
        _instance.inputCooldown = 0.5f;
        _instance.UpdateDisplay();
    }

    /// <summary>The host rejected the handshake (full room, version mismatch...): back to the join form with the reason.</summary>
    internal static void NotifyRejected(string reason)
    {
        if (_instance == null || !IsOpen) return;
        _instance.ReturnToForm("❌ " + (string.IsNullOrEmpty(reason) ? CoopLoc.T("El anfitrión rechazó la conexión.", "The host rejected the connection.") : reason), ErrorColor);
    }

    /// <summary>Back to the join form (lobby already left by the caller) showing <paramref name="message"/>.</summary>
    private void ReturnToForm(string message, Color color)
    {
        stage = Stage.Form;
        isEditingCode = false;
        customizeScreen.Hide();
        joinPanelObj.SetActive(true);
        selectedRowIndex = ConnectRow;
        inputCooldown = 0.3f;
        SetStatus(message, color);
        UpdateDisplay();
    }

    private static void LeaveLobbyIfJoined()
    {
        if (CoopNetworkManager.IsOnlineClient || CoopLobbyManager.State == LobbyConnectionState.JoiningLobby
            || CoopLobbyManager.State == LobbyConnectionState.SearchingLobby)
        {
            CoopLobbyManager.Instance.LeaveLobby();
        }
    }

    private void Close()
    {
        // Closing the menu before the handshake was sent must not leave this PC sitting in the host's lobby.
        if (stage == Stage.Connecting || stage == Stage.Customizing) LeaveLobbyIfJoined();
        IsOpen = false;
        isEditingCode = false;
        stage = Stage.Form;
        customizeScreen?.Hide();
        if (rootCanvasObj != null)
        {
            rootCanvasObj.SetActive(false);
        }
        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
        onBackCallback?.Invoke();
    }

    private void Update()
    {
        if (!IsOpen) return;

        float dt = Time.unscaledDeltaTime;

        // Lost the room (host closed it, Steam timeout...) while customizing or waiting
        if ((stage == Stage.Customizing || stage == Stage.Waiting) && !CoopNetworkManager.IsOnlineClient)
        {
            ReturnToForm("❌ Se perdió la conexión con la sala.", ErrorColor);
            return;
        }

        if (stage == Stage.Customizing)
        {
            customizeScreen.Update();
            return;
        }

        // Parpadeo del cursor
        cursorBlinkTimer += dt;
        if (cursorBlinkTimer >= 0.45f)
        {
            cursorBlinkTimer = 0f;
            cursorVisible = !cursorVisible;
            if (isEditingCode) UpdateDisplay();
        }

        if (inputCooldown > 0f)
        {
            inputCooldown -= dt;
            return;
        }

        if (stage == Stage.Waiting || stage == Stage.Connecting)
        {
            nav.Read();
            if (nav.Cancel)
            {
                CoopLobbyManager.Instance.LeaveLobby();
                ReturnToForm("Has salido de la sala.", new Color(0.85f, 0.85f, 0.85f, 1f));
            }
            return;
        }

        // Atajo global Ctrl+V para pegar código
        if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.V))
        {
            PasteRoomCodeFromClipboard();
            return;
        }

        // Procesar edición de texto del código de sala
        if (isEditingCode)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                isEditingCode = false;
                UpdateDisplay();
                return;
            }
            HandleRoomCodeTyping();
            return;   // mientras se edita, ninguna tecla navega por el menú
        }

        HandleNavigation();
    }

    private void HandleRoomCodeTyping()
    {
        foreach (char c in Input.inputString)
        {
            if (c == '\b') // Backspace
            {
                if (currentRoomCode.Length > 0)
                {
                    currentRoomCode = currentRoomCode.Substring(0, currentRoomCode.Length - 1);
                    Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ButtonPress");
                    UpdateDisplay();
                }
            }
            else if (c == '\n' || c == '\r') // Enter: termina la edición (la conexión solo arranca con el botón Conectar)
            {
                isEditingCode = false;
                Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ButtonPress");
                UpdateDisplay();
                return;
            }
            else if (char.IsLetterOrDigit(c) && currentRoomCode.Length < 8)
            {
                currentRoomCode += char.ToUpperInvariant(c);
                Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ButtonPress");
                UpdateDisplay();
            }
        }
    }

    private void HandleNavigation()
    {
        nav.Read();

        if (nav.Cancel)
        {
            Close();
            return;
        }

        if (nav.Up || nav.Down)
        {
            selectedRowIndex = (selectedRowIndex + (nav.Up ? -1 : 1) + RowCount) % RowCount;
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
            UpdateDisplay();
            return;
        }

        if ((nav.Left || nav.Right) && selectedRowIndex == RowPlayers)
        {
            CyclePlayerCount(nav.Right ? 1 : -1);
            return;
        }

        if (nav.Confirm)
        {
            if (selectedRowIndex == RowCode)
            {
                if (!nav.ConfirmFromKeyboard)
                {
                    // Gamepad: nothing to type with; Ctrl+V pastes the code
                    SetStatus("Escribe el código con el teclado o pégalo con [Ctrl+V].", InfoColor);
                    return;
                }
                isEditingCode = true;
                cursorVisible = true;
                Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ButtonPress");
                UpdateDisplay();
            }
            else if (selectedRowIndex == RowPlayers) CyclePlayerCount(1, wrap: true);
            else if (selectedRowIndex == ConnectRow) StartConnectionProcess();
        }
    }

    private void CyclePlayerCount(int dir, bool wrap = false)
    {
        int n = localCount + dir;
        if (wrap) n = (n - 1 + OnlineLocalPlayers.Max) % OnlineLocalPlayers.Max + 1;
        localCount = Mathf.Clamp(n, 1, OnlineLocalPlayers.Max);
        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
        UpdateDisplay();
    }

    private void PasteRoomCodeFromClipboard()
    {
        string clip = GUIUtility.systemCopyBuffer;
        if (!string.IsNullOrEmpty(clip))
        {
            clip = clip.Trim().ToUpperInvariant();
            // Mantener solo letras y números
            StringBuilder clean = new StringBuilder();
            foreach (char c in clip)
            {
                if (char.IsLetterOrDigit(c) && clean.Length < 8) clean.Append(c);
            }
            currentRoomCode = clean.ToString();
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/EquipItem");
            SetStatus(CoopLoc.T("✔ ¡Código pegado desde el portapapeles!", "✔ Code pasted from clipboard!"), Color.green);
            UpdateDisplay();
        }
    }

    private void StartConnectionProcess()
    {
        if (string.IsNullOrEmpty(currentRoomCode) || currentRoomCode.Length < 4)
        {
            SetStatus(CoopLoc.T("⚠ El código de sala debe contener al menos 4 caracteres.", "⚠ Room code must be at least 4 characters."), ErrorColor);
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
            return;
        }

        SetStatus(CoopLoc.T($"⏳ Conectando con la sala '{CoopCodeFont.Mark(currentRoomCode)}' vía Steam P2P...", $"⏳ Connecting to room '{CoopCodeFont.Mark(currentRoomCode)}' via Steam P2P..."), InfoColor);
        inputCooldown = 0.5f;
        stage = Stage.Connecting;
        UpdateDisplay();

        // Iniciar búsqueda y conexión mediante CoopLobbyManager
        CoopLobbyManager.Instance.JoinLobbyByCode(currentRoomCode, (success, message) =>
        {
            // The player cancelled (or closed the menu) while the lobby search was running
            if (!IsOpen || stage != Stage.Connecting)
            {
                if (success) CoopLobbyManager.Instance.LeaveLobby();
                return;
            }

            if (!success)
            {
                ReturnToForm($"❌ {message}", ErrorColor);
                Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
                return;
            }

            OnLobbyJoined();
        });
    }

    /// <summary>In the host's Steam lobby: check version and capacity, then customize the local players.</summary>
    private void OnLobbyJoined()
    {
        int hostProtocol = CoopLobbyManager.GetLobbyProtocolVersion();
        if (hostProtocol >= 0 && hostProtocol != CoopNetworkProtocol.CURRENT_PROTOCOL_VERSION)
        {
            CoopLobbyManager.Instance.LeaveLobby();
            ReturnToForm(CoopLoc.T(
                $"❌ Versión de mod incompatible (anfitrión: v{hostProtocol}, tú: v{CoopNetworkProtocol.CURRENT_PROTOCOL_VERSION}).",
                $"❌ Incompatible mod version (host: v{hostProtocol}, you: v{CoopNetworkProtocol.CURRENT_PROTOCOL_VERSION})."), ErrorColor);
            return;
        }

        int free = CoopLobbyManager.GetLobbyFreeSlots();
        if (!CoopJoinCapacity.HasRoom(free, localCount))
        {
            CoopLobbyManager.Instance.LeaveLobby();
            ReturnToForm("❌ " + CoopJoinCapacity.NotEnoughRoomMessage(free), ErrorColor);
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
            if (Main.CoopLocal != null)
                Blasphemous.ModdingAPI.ModLog.Info($"[JoinUI] Sala sin sitio: {free} puesto(s) libre(s), {localCount} jugador(es) en este PC.", Main.CoopLocal);
            return;
        }

        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/EquipItem");
        stage = Stage.Customizing;
        isEditingCode = false;
        joinPanelObj.SetActive(false);
        customizeScreen.Begin(CoopOnlineProfiles.Defaults(localCount), CoopLobbyManager.ActiveRoomCode, OnCustomizationConfirmed, OnCustomizationCancelled);
    }

    private void OnCustomizationCancelled()
    {
        CoopLobbyManager.Instance.LeaveLobby();
        ReturnToForm(CoopLoc.T("Has salido de la sala.", "You left the room."), new Color(0.85f, 0.85f, 0.85f, 1f));
    }

    /// <summary>Every local player confirmed: store the choices and send the handshake with the final values.</summary>
    private void OnCustomizationConfirmed(OnlineLocalPlayer[] chosen)
    {
        if (!CoopNetworkManager.IsOnlineClient)
        {
            ReturnToForm(CoopLoc.T("❌ Se perdió la conexión con la sala.", "❌ Lost connection to the room."), ErrorColor);
            return;
        }

        CoopOnlineProfiles.Remember(chosen);
        OnlineLocalPlayers.SetPlayers(chosen);

        // Fallback values used when no local-player list exists (single classic player)
        CoopGameConfig.Slots[1].Name = chosen[0].Name;
        CoopGameConfig.Slots[1].ColorIndex = chosen[0].ColorIndex;
        CoopGameConfig.Slots[1].SkinId = chosen[0].SkinId;

        stage = Stage.Waiting;
        joinPanelObj.SetActive(true);
        selectedRowIndex = ConnectRow;
        inputCooldown = 0.4f;
        SetStatus(CoopLoc.T("⏳ Enviando tus jugadores al anfitrión...", "⏳ Sending your players to the host..."), InfoColor);
        UpdateDisplay();

        CoopNetworkManager.Instance.SendHandshakeRequest();
        onJoinedSuccessCallback?.Invoke();
    }

    private void UpdateDisplay()
    {
        headerTitleText.text = CoopLoc.T("UNIRSE A SALA CO-OP (STEAM P2P)", "JOIN CO-OP ROOM (STEAM P2P)");
        headerSubtitleText.text = CoopLoc.T(
            "Introduce el Código de Sala proporcionado por el Anfitrión para entrar en su mundo",
            "Enter the Room Code provided by the Host to join their world");

        bool locked = stage != Stage.Form;
        Color lockedColor = new Color(0.45f, 0.45f, 0.45f, 1f);

        // 0. Código de Sala
        bool isSel0 = !locked && selectedRowIndex == RowCode;
        string codeCursor = (isEditingCode && cursorVisible) ? "|" : "";
        string displayCode = string.IsNullOrEmpty(currentRoomCode)
            ? (isEditingCode
                ? CoopLoc.T($"[ Escribe el código...{codeCursor} ]", $"[ Type code...{codeCursor} ]")
                : (isSel0 ? CoopLoc.T("[ Pulsa Enter para escribir ]", "[ Press Enter to type ]") : CoopLoc.T("[ Sin código ]", "[ No code ]")))
            : (isEditingCode
                ? $"[  {CoopCodeFont.Mark(currentRoomCode + codeCursor)}  ] ({CoopLoc.T("Enter = listo", "Enter = done")})"
                : $"[  {CoopCodeFont.Mark(currentRoomCode)}  ]");
        CoopCodeLine.SetText(roomCodeValueText, displayCode);
        roomCodeValueText.color = locked ? lockedColor : (isSel0 ? new Color(1f, 0.95f, 0.35f, 1f) : new Color(0.85f, 0.85f, 0.85f, 1f));

        // 1. Jugadores locales
        bool isSelP = !locked && selectedRowIndex == RowPlayers;
        playerCountValueText.text = isSelP ? $"◄  {localCount}  ►" : localCount.ToString();
        playerCountValueText.color = locked ? lockedColor : (isSelP ? new Color(1f, 0.90f, 0.40f, 1f) : Color.white);

        // 2. Botón Conectar
        bool isSelC = selectedRowIndex == ConnectRow;
        connectButtonBg.color = isSelC ? new Color(0.20f, 0.55f, 0.28f, 1f) : new Color(0.12f, 0.28f, 0.16f, 0.95f);
        connectButtonText.color = isSelC ? Color.yellow : Color.white;
        switch (stage)
        {
            case Stage.Connecting: connectButtonText.text = CoopLoc.T("CONECTANDO...", "CONNECTING..."); break;
            case Stage.Waiting: connectButtonText.text = CoopLoc.T("EN LA SALA (ESPERANDO AL ANFITRIÓN)", "IN ROOM (WAITING FOR HOST)"); break;
            default: connectButtonText.text = CoopLoc.T("CONECTARSE (ENTER)", "CONNECT (ENTER)"); break;
        }
        legendText.text = locked ? WaitingLegend : DefaultLegend;
    }
}
