using System;

using System.Text;

using Framework.Managers;

using UnityEngine;

using UnityEngine.UI;



namespace Blasphemous.CoopLocal;



/// <summary>
/// Configuración de la partida antes de comenzar: lista vertical de jugadores (una fila por jugador, Teclado / Mando N, añadir y
/// quitar jugadores), después la página de personalización de cada jugador local (con el paso de asignar mando) y el modal de dificultad.

/// </summary>

internal sealed class CoopGameSetupUI : MonoBehaviour

{

    private static CoopGameSetupUI _instance;

    public static CoopGameSetupUI Instance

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



    private GameObject canvasObj;

    private Canvas canvas;

    // Modal de dificultad y configuración de enemigos (aparece tras personalizar a los jugadores locales)

    private GameObject enemyDifficultyModal;

    private Text enemyDiffTitleText;

    private Text enemyDiffSubtitleText;

    private readonly Text[] enemyDiffRowLabels = new Text[7];

    private readonly Text[] enemyDiffRowValues = new Text[7];

    private GameObject enemyDiffStartButton;

    private Outline enemyDiffStartOutline;

    private Text enemyDiffStartText;

    private GameObject enemyDiffBackButton;

    private Outline enemyDiffBackOutline;

    private Text enemyDiffBackText;

    private bool isConfiguringEnemyDifficulty = false;

    private int selectedEnemyDiffRow = 0; // 0 = Cantidad, 1 = Salud, 2 = Resistencia, 3 = Senda Elemental, 4 = Preajuste, 5 = Números de Daño, 6 = Barras de Estado

    private int enemyDiffBottomAction = 0; // 0 = Iniciar Partida, 1 = Volver

    private bool enemyDiffOnBottomActions = false;



    // Página de personalización por jugador (compartida con el flujo online y la partida guardada)

    private global::Blasphemous.CoopLocal.MultiPlayer.CoopPlayerCustomizeScreen customizeScreen;

    private GameObject centerPanelObj;



    private Action onConfirmedCallback;

    private Action onCancelledCallback;



    public static bool IsOpen { get; private set; }



    // Lista de jugadores (una fila por jugador: Teclado / Mando N) que sustituye a las 4 columnas de tarjetas
    private global::Blasphemous.CoopLocal.MultiPlayer.CoopPlayerListScreen listScreen;
    private global::Blasphemous.CoopLocal.MultiPlayer.CoopPlayerListRequest listRequest;
    private global::Blasphemous.CoopLocal.MultiPlayer.LocalPlayerListModel listModel;

    private float inputCooldown = 0f;



    public static void Show(Action onConfirm, Action onCancel)

    {

        Instance.Open(onConfirm, onCancel);

    }



    public static void Hide()

    {

        if (_instance != null)

        {

            _instance.Close();

        }

    }



    private static void CreateUI()

    {

        GameObject go = new GameObject("CoopGameSetupUI_Root");

        UnityEngine.Object.DontDestroyOnLoad(go);

        _instance = go.AddComponent<CoopGameSetupUI>();

        _instance.BuildInterface();

    }



    private void BuildInterface()

    {

        canvasObj = new GameObject("CoopGameSetupCanvas");

        canvasObj.transform.SetParent(transform, false);



        canvas = canvasObj.AddComponent<Canvas>();

        canvas.renderMode = RenderMode.ScreenSpaceOverlay;

        canvas.sortingOrder = 32500;



        CanvasScaler scaler = canvasObj.AddComponent<CanvasScaler>();

        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;

        scaler.referenceResolution = new Vector2(1920, 1080);

        scaler.matchWidthOrHeight = 0.5f;



        canvasObj.AddComponent<GraphicRaycaster>();



        Font gameFont = GetGameFont();



        // 1. Fondo oscurecido con viñeta

        GameObject bgObj = CreateUiElement("DarkBackdrop", canvasObj.transform);

        RectTransform bgRt = bgObj.GetComponent<RectTransform>();

        bgRt.anchorMin = Vector2.zero;

        bgRt.anchorMax = Vector2.one;

        bgRt.sizeDelta = Vector2.zero;

        Image bgImg = bgObj.AddComponent<Image>();

        bgImg.color = new Color(0.02f, 0.02f, 0.03f, 0.96f);
        CoopUiStyle.StyleOverlay(bgImg);



        // 2. Contenedor del panel central

        GameObject panelObj = CreateUiElement("CenterPanel", canvasObj.transform);

        RectTransform panelRt = panelObj.GetComponent<RectTransform>();

        panelRt.sizeDelta = new Vector2(1360f, 940f);

        panelRt.anchoredPosition = Vector2.zero;

        Image panelImg = panelObj.AddComponent<Image>();

        panelImg.color = new Color(0.07f, 0.07f, 0.09f, 0.98f);

        Outline panelOutline = panelObj.AddComponent<Outline>();

        panelOutline.effectColor = new Color(0.85f, 0.70f, 0.30f, 0.85f);

        panelOutline.effectDistance = new Vector2(2f, -2f);
        CoopUiStyle.StylePanel(panelObj);



        // 9. Página de personalización por jugador (la misma del flujo online y de la partida guardada)
        customizeScreen = new global::Blasphemous.CoopLocal.MultiPlayer.CoopPlayerCustomizeScreen(canvasObj.transform, gameFont);
        centerPanelObj = panelObj;

        // Lista de jugadores (primera pantalla del flujo)
        listScreen = new global::Blasphemous.CoopLocal.MultiPlayer.CoopPlayerListScreen(canvasObj.transform, gameFont);



        // 10. Modal de dificultad y configuración de enemigos

        enemyDifficultyModal = CreateUiElement("EnemyDifficultyModal", panelObj.transform);

        RectTransform edmRt = enemyDifficultyModal.GetComponent<RectTransform>();

        edmRt.anchorMin = Vector2.zero;

        edmRt.anchorMax = Vector2.one;

        edmRt.sizeDelta = Vector2.zero;

        Image edmBg = enemyDifficultyModal.AddComponent<Image>();

        edmBg.color = new Color(0.02f, 0.02f, 0.04f, 0.96f);



        GameObject edBox = CreateUiElement("ModalBox", enemyDifficultyModal.transform);

        RectTransform edbRt = edBox.GetComponent<RectTransform>();

        edbRt.sizeDelta = new Vector2(920f, 680f);

        edbRt.anchoredPosition = Vector2.zero;

        Image edbBg = edBox.AddComponent<Image>();

        edbBg.color = new Color(0.08f, 0.08f, 0.11f, 0.98f);

        Outline edbOut = edBox.AddComponent<Outline>();

        edbOut.effectColor = new Color(0.85f, 0.70f, 0.30f, 0.90f);

        edbOut.effectDistance = new Vector2(3f, -3f);



        GameObject edTitleObj = CreateUiElement("Title", edBox.transform);

        RectTransform edTitleRt = edTitleObj.GetComponent<RectTransform>();

        edTitleRt.anchoredPosition = new Vector2(0f, 295f);

        edTitleRt.sizeDelta = new Vector2(860f, 38f);

        enemyDiffTitleText = edTitleObj.AddComponent<Text>();

        enemyDiffTitleText.font = gameFont;

        enemyDiffTitleText.fontSize = 22;

        enemyDiffTitleText.alignment = TextAnchor.MiddleCenter;

        enemyDiffTitleText.color = new Color(1f, 0.88f, 0.40f, 1f);

        enemyDiffTitleText.text = CoopLoc.T("CONFIGURACIÓN DE ENEMIGOS Y DIFICULTAD COOPERATIVA", "CO-OP ENEMY & VISUAL CONFIGURATION");



        GameObject edSubObj = CreateUiElement("Subtitle", edBox.transform);

        RectTransform edSubRt = edSubObj.GetComponent<RectTransform>();

        edSubRt.anchoredPosition = new Vector2(0f, 258f);

        edSubRt.sizeDelta = new Vector2(860f, 30f);

        enemyDiffSubtitleText = edSubObj.AddComponent<Text>();

        enemyDiffSubtitleText.font = gameFont;

        enemyDiffSubtitleText.fontSize = 15;

        enemyDiffSubtitleText.alignment = TextAnchor.MiddleCenter;

        enemyDiffSubtitleText.color = new Color(0.80f, 0.80f, 0.80f, 1f);

        enemyDiffSubtitleText.text = CoopLoc.T("Escala enemigos, salud, senda elemental e indicadores en pantalla", "Scale enemies, health, elemental path, and on-screen indicators");



        // 7 Filas de ajustes de dificultad, senda elemental e indicadores visuales

        string[] diffRowNames = new string[]

        {

            CoopLoc.T("CANTIDAD DE ENEMIGOS POR SALA", "ENEMY COUNT PER ROOM"),

            CoopLoc.T("SALUD / VIDA DE ENEMIGOS Y JEFES", "ENEMY & BOSS HEALTH"),

            CoopLoc.T("RESISTENCIA DE JEFES A VENENO Y SANGRADO", "BOSS RESISTANCE TO POISON & BLEED"),

            CoopLoc.T("SENDA ELEMENTAL (VENENO / SANGRADO)", "ELEMENTAL PATH (POISON / BLEED)"),

            CoopLoc.T("PREAJUSTE DE DIFICULTAD", "DIFFICULTY PRESET"),

            CoopLoc.T("NÚMEROS DE DAÑO", "DAMAGE NUMBERS"),

            CoopLoc.T("BARRAS DE ESTADO ELEMENTAL", "ELEMENTAL STATUS BARS")

        };

        float[] diffRowY = new float[] { 202f, 144f, 86f, 28f, -30f, -88f, -146f };



        for (int r = 0; r < 7; r++)

        {

            GameObject rObj = CreateUiElement($"DiffRow_{r}", edBox.transform);

            RectTransform rRt = rObj.GetComponent<RectTransform>();

            rRt.anchoredPosition = new Vector2(0f, diffRowY[r]);

            rRt.sizeDelta = new Vector2(840f, 54f);



            GameObject lblObj = CreateUiElement("Label", rObj.transform);

            RectTransform lRt = lblObj.GetComponent<RectTransform>();

            lRt.anchoredPosition = new Vector2(0f, 13f);

            lRt.sizeDelta = new Vector2(820f, 24f);

            Text lTxt = lblObj.AddComponent<Text>();

            lTxt.font = gameFont;

            lTxt.fontSize = 15;

            lTxt.alignment = TextAnchor.MiddleCenter;

            lTxt.color = new Color(0.75f, 0.75f, 0.75f, 1f);

            lTxt.text = diffRowNames[r];



            GameObject valObj = CreateUiElement("Value", rObj.transform);

            RectTransform vRt = valObj.GetComponent<RectTransform>();

            vRt.anchoredPosition = new Vector2(0f, -13f);

            vRt.sizeDelta = new Vector2(820f, 30f);

            Text vTxt = valObj.AddComponent<Text>();

            vTxt.font = gameFont;

            vTxt.fontSize = 18;

            vTxt.alignment = TextAnchor.MiddleCenter;



            enemyDiffRowLabels[r] = lTxt;

            enemyDiffRowValues[r] = vTxt;

        }



        // Botones inferiores del modal

        GameObject edBottomBar = CreateUiElement("BottomBar", edBox.transform);

        RectTransform edbBarRt = edBottomBar.GetComponent<RectTransform>();

        edbBarRt.anchoredPosition = new Vector2(0f, -232f);

        edbBarRt.sizeDelta = new Vector2(840f, 50f);



        // Botón Iniciar Partida

        enemyDiffStartButton = CreateUiElement("StartButton", edBottomBar.transform);

        RectTransform edsbRt = enemyDiffStartButton.GetComponent<RectTransform>();

        edsbRt.anchoredPosition = new Vector2(-190f, 0f);

        edsbRt.sizeDelta = new Vector2(360f, 48f);

        Image edsbImg = enemyDiffStartButton.AddComponent<Image>();

        edsbImg.color = new Color(0.10f, 0.16f, 0.12f, 0.95f);

        enemyDiffStartOutline = enemyDiffStartButton.AddComponent<Outline>();

        enemyDiffStartOutline.effectColor = new Color(0.20f, 0.60f, 0.30f, 0.70f);

        enemyDiffStartOutline.effectDistance = new Vector2(2f, -2f);



        GameObject edsbTxtObj = CreateUiElement("Text", enemyDiffStartButton.transform);

        RectTransform edsbTxtRt = edsbTxtObj.GetComponent<RectTransform>();

        edsbTxtRt.sizeDelta = new Vector2(340f, 40f);

        edsbTxtRt.anchoredPosition = Vector2.zero;

        enemyDiffStartText = edsbTxtObj.AddComponent<Text>();

        enemyDiffStartText.font = gameFont;

        enemyDiffStartText.fontSize = 19;

        enemyDiffStartText.alignment = TextAnchor.MiddleCenter;

        enemyDiffStartText.color = new Color(0.40f, 1f, 0.50f, 1f);

        enemyDiffStartText.text = "► ¡INICIAR PARTIDA!";



        // Botón Volver a Mandos

        enemyDiffBackButton = CreateUiElement("BackButton", edBottomBar.transform);

        RectTransform edbbRt = enemyDiffBackButton.GetComponent<RectTransform>();

        edbbRt.anchoredPosition = new Vector2(190f, 0f);

        edbbRt.sizeDelta = new Vector2(360f, 48f);

        Image edbbImg = enemyDiffBackButton.AddComponent<Image>();

        edbbImg.color = new Color(0.16f, 0.10f, 0.10f, 0.95f);

        enemyDiffBackOutline = enemyDiffBackButton.AddComponent<Outline>();

        enemyDiffBackOutline.effectColor = new Color(0.60f, 0.20f, 0.20f, 0.70f);

        enemyDiffBackOutline.effectDistance = new Vector2(2f, -2f);



        GameObject edbbTxtObj = CreateUiElement("Text", enemyDiffBackButton.transform);

        RectTransform edbbTxtRt = edbbTxtObj.GetComponent<RectTransform>();

        edbbTxtRt.sizeDelta = new Vector2(340f, 40f);

        edbbTxtRt.anchoredPosition = Vector2.zero;

        enemyDiffBackText = edbbTxtObj.AddComponent<Text>();

        enemyDiffBackText.font = gameFont;

        enemyDiffBackText.fontSize = 19;

        enemyDiffBackText.alignment = TextAnchor.MiddleCenter;

        enemyDiffBackText.color = new Color(1f, 0.45f, 0.45f, 1f);

        enemyDiffBackText.text = "VOLVER A JUGADORES";



        GameObject edTipObj = CreateUiElement("Tip", edBox.transform);

        RectTransform edTipRt = edTipObj.GetComponent<RectTransform>();

        edTipRt.anchoredPosition = new Vector2(0f, -292f);

        edTipRt.sizeDelta = new Vector2(860f, 24f);

        Text edTipTxt = edTipObj.AddComponent<Text>();

        edTipTxt.font = gameFont;

        edTipTxt.fontSize = 13;

        edTipTxt.alignment = TextAnchor.MiddleCenter;

        edTipTxt.color = new Color(0.70f, 0.70f, 0.70f, 0.90f);

        edTipTxt.text = CoopLoc.T("[▲ / ▼] Seleccionar ajuste  |  [◄ / ► / ATAQUE] Cambiar valor  |  [ESC]: Volver", "[▲ / ▼] Select setting  |  [◄ / ► / ATTACK] Change value  |  [ESC]: Back");



        enemyDifficultyModal.SetActive(false);



        canvasObj.SetActive(false);

    }



    private void Open(Action onConfirm, Action onCancel)
    {
        onConfirmedCallback = onConfirm;
        onCancelledCallback = onCancel;
        IsOpen = true;
        inputCooldown = 0.25f;
        if (customizeScreen != null) customizeScreen.Hide();
        isConfiguringEnemyDifficulty = false;
        // The center panel only hosts the difficulty modal; the player list is the first screen
        if (centerPanelObj != null) centerPanelObj.SetActive(false);
        if (enemyDifficultyModal != null) enemyDifficultyModal.SetActive(false);

        // Deshabilitar navegación vanilla de Unity UI
        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        ApplyGameFont(canvasObj);
        canvasObj.SetActive(true);
        CoopUiFontScaler.NotifyMenuShown();
        ShowPlayerList();
    }

    /// <summary>One row per player of the current configuration (solo = one row); Start walks the local players through their pages.</summary>
    private void ShowPlayerList()
    {
        if (listScreen == null) return;
        int count = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;
        listModel = global::Blasphemous.CoopLocal.MultiPlayer.CoopLocalPlayerSetup.BuildModel(count, 1, true);
        for (int i = 0; i < listModel.Count; i++) listModel[i].JoystickKey = "";
        listRequest = new global::Blasphemous.CoopLocal.MultiPlayer.CoopPlayerListRequest
        {
            Title = CoopLoc.T("CONFIGURACIÓN DE PARTIDA COOPERATIVA", "CO-OP MATCH CONFIGURATION"),
            Subtitle = CoopLoc.T("Nueva partida   |   Elige cuántos jugadores hay y cómo juega cada uno", "New game   |   Choose how many players and how each plays"),
            StartLabel = CoopLoc.T("¡COMENZAR PARTIDA!", "START MATCH!"),
            BackLabel = CoopLoc.T("VOLVER / CANCELAR", "BACK / CANCEL"),
            Model = listModel,
            StatusText = () => CoopLoc.T("Pulsa [ F2 ] para omitir la personalización y comenzar con los controles por defecto.", "Press [ F2 ] to skip customization and start with default controls."),
            OnStart = () => StartLocalPlayerCustomization(false),
            OnBack = CancelAndReturn
        };
        listScreen.Begin(listRequest);
    }

    /// <summary>Back to the player list (from the first player page, or when no page could be opened).</summary>
    private void ReturnToPlayerList()
    {
        if (centerPanelObj != null) centerPanelObj.SetActive(false);
        inputCooldown = 0.25f;
        if (listScreen != null && listRequest != null) listScreen.Begin(listRequest);
    }

    private void Close()
    {
        IsOpen = false;
        if (customizeScreen != null) customizeScreen.Hide();
        if (listScreen != null) listScreen.Hide();
        isConfiguringEnemyDifficulty = false;
        if (enemyDifficultyModal != null) enemyDifficultyModal.SetActive(false);
        if (canvasObj != null)
        {
            canvasObj.SetActive(false);
        }
        if (UnityEngine.EventSystems.EventSystem.current != null && !global::Blasphemous.CoopLocal.MultiPlayer.CoopGameSetupPatches.IsAnyCoopModalOpen)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = true;
        }
    }

    private void Update()
    {
        if (!IsOpen) return;

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        // Página de personalización por jugador abierta: recibe toda la entrada
        if (customizeScreen != null && customizeScreen.IsVisible)
        {
            customizeScreen.Update();
            return;
        }

        // Atajo global F2: pasar directamente la asignación o iniciar
        if (Input.GetKeyDown(KeyCode.F2))
        {
            if (isConfiguringEnemyDifficulty)
            {
                FinishDifficultyAndStartGame();
            }
            else
            {
                if (listModel != null) global::Blasphemous.CoopLocal.MultiPlayer.CoopLocalPlayerSetup.Apply(listModel, true);
                BypassDeviceAssignment();
            }
            return;
        }

        if (isConfiguringEnemyDifficulty)
        {
            UpdateEnemyDifficultyInput();
            return;
        }

        if (listScreen != null && listScreen.IsVisible) listScreen.Update();
    }

    /// <summary>
    /// Comprueba si se ha pulsado el botón de ataque o salto/confirmación (modal de dificultad)
    /// ('X' o 'A' en mando, K/J/X/Z o Espacio/Enter en teclado).
    /// </summary>
    private bool IsAttackOrJumpButtonPressed()

    {

        // 1. Teclas de ataque en teclado (K, J, X, Z)

        if (Input.GetKeyDown(KeyCode.K) || Input.GetKeyDown(KeyCode.J) ||

            Input.GetKeyDown(KeyCode.X) || Input.GetKeyDown(KeyCode.Z))

        {

            return true;

        }



        // 2. Teclas de salto / confirmación en teclado (Espacio, Enter, KeypadEnter)

        if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) ||

            Input.GetKeyDown(KeyCode.KeypadEnter))

        {

            return true;

        }



        // 3. Botones de ataque ('X') y salto / selección ('A') en mando P2/General

        // NOTA CRÍTICA: Solo ButtonDown (edge), NUNCA ButtonHeld

        if (Player2Pad.AttackDown || Player2Pad.SelectDown)

        {

            return true;

        }



        // 4. Ataque o Salto de P1 en Rewired (si está listo)

        try

        {

            if (Rewired.ReInput.isReady && Rewired.ReInput.players != null && Rewired.ReInput.players.playerCount > 0)

            {

                var p0 = Rewired.ReInput.players.GetPlayer(0);

                if (p0 != null)

                {

                    if (p0.GetButtonDown(5) || p0.GetButtonDown(6) ||

                        p0.GetButtonDown("Attack") || p0.GetButtonDown("Jump"))

                    {

                        return true;

                    }

                }

            }

        }

        catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameSetupUI.cs:2092"); }



        // 5. Detección directa en mandos de Unity (Botón 2 = X, Botón 0 = A)

        for (int j = 1; j <= 4; j++)

        {

            try

            {

                if (Input.GetKeyDown((KeyCode)Enum.Parse(typeof(KeyCode), $"Joystick{j}Button2"))) return true;

                if (Input.GetKeyDown((KeyCode)Enum.Parse(typeof(KeyCode), $"Joystick{j}Button0"))) return true;

            }

            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameSetupUI.cs:2112"); }

        }



        return false;

    }



    private bool IsAttackButtonPressed() => IsAttackOrJumpButtonPressed();

    private static int ActivePlayerCount => CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;

    /// <summary>
    /// "¡COMENZAR PARTIDA!": applies the player list, then every LOCAL player goes through the shared per-player page (name,
    /// text color, skin and, for gamepad players, the "press any button" binding step), then the enemy difficulty modal.
    /// Online players customize themselves when joining.
    /// </summary>
    private void StartLocalPlayerCustomization(bool fromLastPage)
    {
        if (!fromLastPage && listModel != null) global::Blasphemous.CoopLocal.MultiPlayer.CoopLocalPlayerSetup.Apply(listModel, true);

        int active = ActivePlayerCount;
        int[] slots = global::Blasphemous.CoopLocal.MultiPlayer.CoopLocalSlotCustomizer.LocalSlots(active);
        if (slots.Length == 0)
        {
            OpenEnemyDifficultyModal();
            return;
        }
        ShowCustomizeScreen(slots, active, fromLastPage ? slots.Length - 1 : 0, OpenEnemyDifficultyModal);
    }

    private void ShowCustomizeScreen(int[] slots, int active, int startPage, Action afterDone)
    {
        if (listScreen != null) listScreen.Hide();
        if (centerPanelObj != null) centerPanelObj.SetActive(false);
        bool opened = global::Blasphemous.CoopLocal.MultiPlayer.CoopLocalSlotCustomizer.Open(
            customizeScreen, global::Blasphemous.CoopLocal.MultiPlayer.CoopCustomizeMode.LocalSlotSetup, slots, active, startPage,
            onDone: () => { inputCooldown = 0.25f; afterDone?.Invoke(); },
            onBack: ReturnToPlayerList);
        if (!opened)
        {
            ReturnToPlayerList();
            afterDone?.Invoke();
        }
    }

    private void BypassDeviceAssignment()

    {

        int activePlayers = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;

        for (int i = 0; i < activePlayers; i++)

        {

            if (CoopGameConfig.Slots[i].Device == CoopDeviceType.RemoteSteam)

            {

                continue;

            }

            if (i == 0)

                CoopGameConfig.AssignDevice(i, CoopDeviceType.Keyboard);

            else

                CoopGameConfig.AssignDevice(i, (CoopDeviceType)(i + 1));

        }






        Core.Audio?.PlayOneShot("event:/SFX/UI/EquipItem");

        if (Main.CoopLocal != null)

        {

            Blasphemous.ModdingAPI.ModLog.Info("[CoopSetupUI] F2 presionado -> Personalización omitida, controles por defecto (P1=Teclado, P2..P4=Mandos).", Main.CoopLocal);

        }



        OpenEnemyDifficultyModal();

    }






    private void OpenEnemyDifficultyModal()

    {

        if (listScreen != null) listScreen.Hide();
        if (centerPanelObj != null) centerPanelObj.SetActive(true); // hosts the modal

        isConfiguringEnemyDifficulty = true;

        selectedEnemyDiffRow = 0;

        enemyDiffOnBottomActions = false;

        enemyDiffBottomAction = 0;

        inputCooldown = 0.25f;



        // Establecer valores recomendados por defecto según la cantidad de jugadores si no se han personalizado

        int activePlayers = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;

        Combat.CoopEnemyScaling.SetDefaultsForPlayerCount(activePlayers);



        if (enemyDifficultyModal != null)

        {

            enemyDifficultyModal.SetActive(true);

        }

        UpdateEnemyDifficultyDisplay();

    }



    private void UpdateEnemyDifficultyDisplay()

    {

        if (enemyDifficultyModal == null || !enemyDifficultyModal.activeSelf) return;



        int activePlayers = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;



        // Fila 0: Multiplicador de Enemigos

        float curEm = Combat.CoopEnemyScaling.ActiveEnemyMultiplier;

        string emLabel = "1.0x (Normal)";

        for (int i = 0; i < Combat.CoopEnemyScaling.EnemyCountMultipliers.Length; i++)

        {

            if (Mathf.Approximately(curEm, Combat.CoopEnemyScaling.EnemyCountMultipliers[i]))

            {

                emLabel = Combat.CoopEnemyScaling.EnemyCountLabels[i];

                break;

            }

        }



        // Fila 1: Multiplicador de Salud

        float curHm = Combat.CoopEnemyScaling.ActiveHealthMultiplier;

        string hmLabel = "1.0x (Normal)";

        for (int i = 0; i < Combat.CoopEnemyScaling.HealthMultipliers.Length; i++)

        {

            if (Mathf.Approximately(curHm, Combat.CoopEnemyScaling.HealthMultipliers[i]))

            {

                hmLabel = Combat.CoopEnemyScaling.HealthLabels[i];

                break;

            }

        }



        // Fila 2: Resistencia de Jefes

        float curBr = Combat.CoopEnemyScaling.ActiveBossResistanceFactor;

        string brLabel = "Media (Recomendada)";

        for (int i = 0; i < Combat.CoopEnemyScaling.BossResistanceLevels.Length; i++)

        {

            if (Mathf.Approximately(curBr, Combat.CoopEnemyScaling.BossResistanceLevels[i]))

            {

                brLabel = Combat.CoopEnemyScaling.BossResistanceLabels[i];

                break;

            }

        }



        // Fila 3: Senda Elemental (Veneno / Sangrado)

        bool elemOn = CoopGameConfig.EnableElementalUpgrades;

        string elemLabel = elemOn ? CoopLoc.T("ACTIVADO", "ENABLED") : CoopLoc.T("DESACTIVADO", "DISABLED");

        // Fila 4: Preajuste
        string presetLabel = CoopLoc.T($"Recomendado ({activePlayers} Jugadores)", $"Recommended ({activePlayers} Players)");
        if (Mathf.Approximately(curEm, 1.0f) && Mathf.Approximately(curHm, 1.0f) && Mathf.Approximately(curBr, 1.0f))
        {
            presetLabel = CoopLoc.T("Modo Clásico Vanilla (1.0x / 1.0x / Sin Resistencia)", "Classic Vanilla Mode (1.0x / 1.0x / No Resistance)");
        }
        else if (Mathf.Approximately(curEm, 2.5f) && Mathf.Approximately(curHm, 2.5f) && Mathf.Approximately(curBr, 3.5f))
        {
            presetLabel = CoopLoc.T("Modo Pesadilla (x2.5 Enemigos / x2.5 Vida / x3.5 Jefes)", "Nightmare Mode (x2.5 Enemies / x2.5 HP / x3.5 Bosses)");
        }
        else if (Mathf.Approximately(curEm, 3.0f) && Mathf.Approximately(curHm, 2.0f))
        {
            presetLabel = CoopLoc.T("Caos Total (x3.0 Enemigos / x2.0 Vida)", "Total Chaos (x3.0 Enemies / x2.0 HP)");
        }



        bool dmgNumsOn = CoopGameConfig.ShowDamageNumbers;
        string dmgNumsLabel = dmgNumsOn ? CoopLoc.T("ACTIVADO", "ENABLED") : CoopLoc.T("DESACTIVADO", "DISABLED");
        bool statusBarsOn = CoopGameConfig.ShowElementalStatusBars;
        string statusBarsLabel = statusBarsOn ? CoopLoc.T("ACTIVADO", "ENABLED") : CoopLoc.T("DESACTIVADO", "DISABLED");

        string[] labels = new string[]
        {
            CoopLoc.T("CANTIDAD DE ENEMIGOS POR SALA", "ENEMY COUNT PER ROOM"),
            CoopLoc.T("SALUD / VIDA DE ENEMIGOS Y JEFES", "ENEMY & BOSS HEALTH"),
            CoopLoc.T("RESISTENCIA DE JEFES A VENENO Y SANGRADO", "BOSS RESISTANCE TO POISON & BLEED"),
            CoopLoc.T("SENDA ELEMENTAL (VENENO / SANGRADO)", "ELEMENTAL PATH (POISON / BLEED)"),
            CoopLoc.T("PREAJUSTE DE DIFICULTAD", "DIFFICULTY PRESET"),
            CoopLoc.T("NÚMEROS DE DAÑO", "DAMAGE NUMBERS"),
            CoopLoc.T("BARRAS DE ESTADO ELEMENTAL", "ELEMENTAL STATUS BARS")
        };

        string[] values = new string[] { emLabel, hmLabel, brLabel, elemLabel, presetLabel, dmgNumsLabel, statusBarsLabel };



        for (int r = 0; r < 7; r++)

        {

            bool isSelected = (!enemyDiffOnBottomActions && selectedEnemyDiffRow == r);

            string prefix = isSelected ? "► " : "";

            enemyDiffRowLabels[r].text = labels[r];
            enemyDiffRowLabels[r].color = isSelected ? new Color(1f, 0.95f, 0.40f, 1f) : new Color(0.75f, 0.75f, 0.75f, 1f);



            if (r == 3 || r == 5 || r == 6)

            {

                bool flagOn = r == 3 ? elemOn : (r == 5 ? dmgNumsOn : statusBarsOn);

                if (isSelected)

                {

                    enemyDiffRowValues[r].color = flagOn ? new Color(0.40f, 1f, 0.50f, 1f) : new Color(1f, 0.45f, 0.45f, 1f);

                }

                else

                {

                    enemyDiffRowValues[r].color = flagOn ? new Color(0.35f, 0.85f, 0.45f, 1f) : new Color(0.70f, 0.35f, 0.35f, 1f);

                }

            }

            else

            {

                enemyDiffRowValues[r].color = isSelected ? Color.white : new Color(0.85f, 0.85f, 0.85f, 1f);

            }



            enemyDiffRowValues[r].text = prefix + $"[ ◄  {values[r]}  ► ]";

        }



        // Botones inferiores

        bool isStart = enemyDiffOnBottomActions && (enemyDiffBottomAction == 0);

        bool isBack = enemyDiffOnBottomActions && (enemyDiffBottomAction == 1);



        enemyDiffStartOutline.effectColor = isStart ? new Color(0.40f, 1f, 0.50f, 1f) : new Color(0.20f, 0.50f, 0.30f, 0.60f);

        enemyDiffStartOutline.effectDistance = isStart ? new Vector2(3f, -3f) : new Vector2(2f, -2f);

        enemyDiffStartText.text = (isStart ? "► " : "") + CoopLoc.T("¡INICIAR PARTIDA!", "START MATCH!");



        enemyDiffBackOutline.effectColor = isBack ? new Color(1f, 0.45f, 0.45f, 1f) : new Color(0.50f, 0.20f, 0.20f, 0.60f);

        enemyDiffBackOutline.effectDistance = isBack ? new Vector2(3f, -3f) : new Vector2(2f, -2f);

        enemyDiffBackText.text = (isBack ? "► " : "") + CoopLoc.T("VOLVER A JUGADORES", "BACK TO PLAYERS");

    }



    private void UpdateEnemyDifficultyInput()

    {

        if (Input.GetKeyDown(KeyCode.F2))

        {

            FinishDifficultyAndStartGame();

            return;

        }



        float dt = Time.unscaledDeltaTime;

        if (inputCooldown > 0f)

        {

            inputCooldown -= dt;

            return;

        }



        bool left = Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.LeftArrow) || Player2Pad.Left;

        bool right = Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.RightArrow) || Player2Pad.Right;

        bool up = Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.UpArrow) || Player2Pad.Up;

        bool down = Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.DownArrow) || Player2Pad.Down;



        if (up)

        {

            if (enemyDiffOnBottomActions)

            {

                enemyDiffOnBottomActions = false;

                selectedEnemyDiffRow = 6;

            }

            else if (selectedEnemyDiffRow > 0)

            {

                selectedEnemyDiffRow--;

            }

            PlayNavSound();

            inputCooldown = 0.16f;

            UpdateEnemyDifficultyDisplay();

            return;

        }

        else if (down)

        {

            if (!enemyDiffOnBottomActions)

            {

                if (selectedEnemyDiffRow < 6)

                {

                    selectedEnemyDiffRow++;

                }

                else

                {

                    enemyDiffOnBottomActions = true;

                }

            }

            PlayNavSound();

            inputCooldown = 0.16f;

            UpdateEnemyDifficultyDisplay();

            return;

        }



        if (left)

        {

            if (enemyDiffOnBottomActions)

            {

                enemyDiffBottomAction = (enemyDiffBottomAction == 0) ? 1 : 0;

                PlayNavSound();

            }

            else

            {

                CycleEnemyDifficultyValue(-1);

                PlayToggleSound();

            }

            inputCooldown = 0.18f;

            UpdateEnemyDifficultyDisplay();

            return;

        }

        else if (right)

        {

            if (enemyDiffOnBottomActions)

            {

                enemyDiffBottomAction = (enemyDiffBottomAction == 0) ? 1 : 0;

                PlayNavSound();

            }

            else

            {

                CycleEnemyDifficultyValue(1);

                PlayToggleSound();

            }

            inputCooldown = 0.18f;

            UpdateEnemyDifficultyDisplay();

            return;

        }



        if (IsAttackButtonPressed())

        {

            if (enemyDiffOnBottomActions)

            {

                if (enemyDiffBottomAction == 0)

                {

                    FinishDifficultyAndStartGame();

                }

                else

                {

                    ReturnToPlayerCustomization();

                }

            }

            else

            {

                CycleEnemyDifficultyValue(1);

                PlayToggleSound();

                inputCooldown = 0.18f;

                UpdateEnemyDifficultyDisplay();

            }

            return;

        }



        if (Input.GetKeyDown(KeyCode.Escape) || Player2Pad.CancelDown)

        {

            ReturnToPlayerCustomization();

        }

    }



    private void CycleEnemyDifficultyValue(int dir)

    {

        switch (selectedEnemyDiffRow)

        {

            case 0: // Cantidad de Enemigos

                int curEmIdx = 0;

                for (int i = 0; i < Combat.CoopEnemyScaling.EnemyCountMultipliers.Length; i++)

                {

                    if (Mathf.Approximately(Combat.CoopEnemyScaling.ActiveEnemyMultiplier, Combat.CoopEnemyScaling.EnemyCountMultipliers[i]))

                    {

                        curEmIdx = i;

                        break;

                    }

                }

                int nextEm = (curEmIdx + dir + Combat.CoopEnemyScaling.EnemyCountMultipliers.Length) % Combat.CoopEnemyScaling.EnemyCountMultipliers.Length;

                Combat.CoopEnemyScaling.ActiveEnemyMultiplier = Combat.CoopEnemyScaling.EnemyCountMultipliers[nextEm];

                break;



            case 1: // Salud de Enemigos

                int curHmIdx = 0;

                for (int i = 0; i < Combat.CoopEnemyScaling.HealthMultipliers.Length; i++)

                {

                    if (Mathf.Approximately(Combat.CoopEnemyScaling.ActiveHealthMultiplier, Combat.CoopEnemyScaling.HealthMultipliers[i]))

                    {

                        curHmIdx = i;

                        break;

                    }

                }

                int nextHm = (curHmIdx + dir + Combat.CoopEnemyScaling.HealthMultipliers.Length) % Combat.CoopEnemyScaling.HealthMultipliers.Length;

                Combat.CoopEnemyScaling.ActiveHealthMultiplier = Combat.CoopEnemyScaling.HealthMultipliers[nextHm];

                break;



            case 2: // Resistencia de Jefes

                int curBrIdx = 0;

                for (int i = 0; i < Combat.CoopEnemyScaling.BossResistanceLevels.Length; i++)

                {

                    if (Mathf.Approximately(Combat.CoopEnemyScaling.ActiveBossResistanceFactor, Combat.CoopEnemyScaling.BossResistanceLevels[i]))

                    {

                        curBrIdx = i;

                        break;

                    }

                }

                int nextBr = (curBrIdx + dir + Combat.CoopEnemyScaling.BossResistanceLevels.Length) % Combat.CoopEnemyScaling.BossResistanceLevels.Length;

                Combat.CoopEnemyScaling.ActiveBossResistanceFactor = Combat.CoopEnemyScaling.BossResistanceLevels[nextBr];

                break;



            case 3: // Senda Elemental (Veneno / Sangrado)

                CoopGameConfig.EnableElementalUpgrades = !CoopGameConfig.EnableElementalUpgrades;

                CoopGameConfig.Save();

                break;



            case 4: // Preajuste

                int activePlayers = CoopGameConfig.IsCoopEnabled ? Mathf.Clamp(CoopGameConfig.PlayerCount, 2, 4) : 1;

                if (dir > 0)

                {

                    if (Mathf.Approximately(Combat.CoopEnemyScaling.ActiveEnemyMultiplier, 1.0f))

                    {

                        // Pasar a recomendado

                        Combat.CoopEnemyScaling.SetDefaultsForPlayerCount(activePlayers);

                    }

                    else if (Mathf.Approximately(Combat.CoopEnemyScaling.ActiveEnemyMultiplier, 2.5f))

                    {

                        // Caos total

                        Combat.CoopEnemyScaling.ActiveEnemyMultiplier = 3.0f;

                        Combat.CoopEnemyScaling.ActiveHealthMultiplier = 2.0f;

                        Combat.CoopEnemyScaling.ActiveBossResistanceFactor = 2.75f;

                    }

                    else

                    {

                        // Pesadilla

                        Combat.CoopEnemyScaling.ActiveEnemyMultiplier = 2.5f;

                        Combat.CoopEnemyScaling.ActiveHealthMultiplier = 2.5f;

                        Combat.CoopEnemyScaling.ActiveBossResistanceFactor = 3.5f;

                    }

                }

                else

                {

                    Combat.CoopEnemyScaling.ActiveEnemyMultiplier = 1.0f;

                    Combat.CoopEnemyScaling.ActiveHealthMultiplier = 1.0f;

                    Combat.CoopEnemyScaling.ActiveBossResistanceFactor = 1.0f;

                }

                break;

            case 5: // Números de Daño
                CoopGameConfig.ShowDamageNumbers = !CoopGameConfig.ShowDamageNumbers;
                CoopGameConfig.Save();
                break;

            case 6: // Barras de Estado Elemental
                CoopGameConfig.ShowElementalStatusBars = !CoopGameConfig.ShowElementalStatusBars;
                CoopGameConfig.Save();
                break;

        }

    }



    private void ReturnToPlayerCustomization()

    {

        isConfiguringEnemyDifficulty = false;

        if (enemyDifficultyModal != null)

        {

            enemyDifficultyModal.SetActive(false);

        }

        Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");

        StartLocalPlayerCustomization(true);

    }



    private void FinishDifficultyAndStartGame()

    {

        isConfiguringEnemyDifficulty = false;

        if (enemyDifficultyModal != null)

        {

            enemyDifficultyModal.SetActive(false);

        }

        ConfirmAndStart();

    }






    private void ConfirmAndStart()

    {

        CoopGameConfig.ApplyToRegistry();

        CoopGameConfig.Save();

        Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");

        Close();

        onConfirmedCallback?.Invoke();

    }



    private void CancelAndReturn()

    {

        Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");

        Close();

        onCancelledCallback?.Invoke();

    }



    private static void PlayNavSound()

    {

        Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");

    }



    private static void PlayToggleSound()

    {

        Core.Audio?.PlayOneShot("event:/SFX/UI/EquipItem");

    }



    private static GameObject CreateUiElement(string name, Transform parent)

    {

        GameObject go = new GameObject(name, typeof(RectTransform));

        go.transform.SetParent(parent, false);

        return go;

    }



    private static Font _cachedGameFont = null;



    public static Font GetGameFont()

    {

        if (_cachedGameFont != null && !_cachedGameFont.name.Equals("Arial", StringComparison.OrdinalIgnoreCase))

        {

            return _cachedGameFont;

        }



        // 1. Probar textos existentes de SaveSlot en pantalla (fuente pixel auténtica del juego)

        var saveSlot = UnityEngine.Object.FindObjectOfType<Gameplay.UI.Widgets.SaveSlot>();

        if (saveSlot != null)

        {

            try

            {

                var slotTexts = saveSlot.GetComponentsInChildren<UnityEngine.UI.Text>(true);

                if (slotTexts != null)

                {

                    foreach (var txt in slotTexts)

                    {

                        if (txt != null && txt.font != null && !txt.font.name.Equals("Arial", StringComparison.OrdinalIgnoreCase))

                        {

                            return _cachedGameFont = txt.font;

                        }

                    }

                }

            }

            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameSetupUI.cs:4142"); }

        }



        // 2. Probar fuentes de UIController

        if (Gameplay.UI.UIController.instance != null && Gameplay.UI.UIController.instance.fontsByLanguage != null)

        {

            foreach (var fbl in Gameplay.UI.UIController.instance.fontsByLanguage)

            {

                if (fbl.font != null && !fbl.font.name.Equals("Arial", StringComparison.OrdinalIgnoreCase))

                    return _cachedGameFont = fbl.font;

            }

        }



        // 3. Probar fuentes cargadas en Resources (Majestic, FullLatin, Blasphemous, Trajan, Pixel)

        foreach (Font f in Resources.FindObjectsOfTypeAll<Font>())

        {

            if (f != null && !f.name.Equals("Arial", StringComparison.OrdinalIgnoreCase))

            {

                if (f.name.Contains("Majestic") || f.name.Contains("FullLatin") || f.name.Contains("Blasphemous") || f.name.Contains("Trajan") || f.name.Contains("Pixel"))

                {

                    return _cachedGameFont = f;

                }

            }

        }





        // 5. Probar cualquier componente Text en escena que no sea Arial

        UnityEngine.UI.Text[] texts = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Text>();

        if (texts != null)

        {

            for (int i = 0; i < texts.Length; i++)

            {

                if (texts[i] != null && texts[i].font != null && !texts[i].font.name.Equals("Arial", StringComparison.OrdinalIgnoreCase))

                {

                    return _cachedGameFont = texts[i].font;

                }

            }

        }



        return Resources.GetBuiltinResource<Font>("Arial.ttf");

    }



    public static void ApplyGameFont(GameObject root)

    {

        if (root == null) return;

        Font font = GetGameFont();

        if (font == null || font.name.Equals("Arial", StringComparison.OrdinalIgnoreCase)) return;



        var allTexts = root.GetComponentsInChildren<UnityEngine.UI.Text>(true);

        if (allTexts != null)

        {

            for (int i = 0; i < allTexts.Length; i++)

            {

                if (allTexts[i] != null && !global::Blasphemous.CoopLocal.MultiPlayer.CoopCodeFont.IsCodeFont(allTexts[i].font))

                {

                    allTexts[i].font = font;

                }

            }

        }

    }

}

