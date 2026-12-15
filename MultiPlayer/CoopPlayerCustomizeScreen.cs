using System;
using Framework.Managers;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>Which flow opened the per-player customization screen (changes texts only; the page itself is identical).</summary>
internal enum CoopCustomizeMode
{
    /// <summary>Online client: local players of this PC, after joining a room and before the handshake.</summary>
    OnlineJoin,
    /// <summary>New save slot setup (CoopGameSetupUI): local players of the new game.</summary>
    LocalSlotSetup,
    /// <summary>Existing save slot (CoopMatchConfigUI): the host edits one of its local players.</summary>
    HostMatchConfig
}

/// <summary>Device ("TIPO DE CONTROL") row of one page: label and exclusive cycling are provided by the flow.</summary>
internal interface ICoopCustomizeDevices
{
    string Label(int page);
    /// <summary>Moves the device of <paramref name="page"/> in <paramref name="dir"/>; false when nothing else is free.</summary>
    bool Cycle(int page, int dir);
}

/// <summary>
/// Local flows (new game setup, saved-match config): the control type of each page is fixed by the player list and a gamepad
/// player must bind a physical gamepad ("Pulsa cualquier botón del mando") before the page can be confirmed.
/// </summary>
internal interface ICoopCustomizeBinding : ICoopCustomizeDevices
{
    /// <summary>True when the player of <paramref name="page"/> plays with a gamepad.</summary>
    bool IsController(int page);
    /// <summary>True when that gamepad is chosen and currently connected.</summary>
    bool IsBound(int page);
    /// <summary>Binds the gamepad with this key (Player2Pad.JoystickKey) to the page's player. Null on success, otherwise the message to show (e.g. already used by another player).</summary>
    string TryBind(int page, string joystickKey);
}

/// <summary>Everything one run of the screen needs. <see cref="Players"/> are edited in place (name, color, skin).</summary>
internal sealed class CoopCustomizeRequest
{
    internal CoopCustomizeMode Mode = CoopCustomizeMode.OnlineJoin;
    internal OnlineLocalPlayer[] Players;
    /// <summary>Player number shown in the title for each page (1-based); null shows page + 1.</summary>
    internal int[] PlayerNumbers;
    internal int StartPage;
    internal string RoomCode = "";
    /// <summary>Null = online rules on <see cref="OnlineLocalPlayer.Device"/> (OnlineDeviceRules, no shared devices).</summary>
    internal ICoopCustomizeDevices Devices;
    /// <summary>Called each time a page is confirmed (before moving to the next page / finishing).</summary>
    internal Action<int> OnPageConfirmed;
    internal Action<OnlineLocalPlayer[]> OnAllDone;
    /// <summary>Back from the first page.</summary>
    internal Action OnBack;
}

/// <summary>
/// Reusable per-player customization page ("PERSONALIZANDO JUGADOR N"), shared by the online join flow, the new save
/// slot setup and the host's saved-match config. Left half: name, text color, skin, control type, next / confirm and back
/// rows. Right half: live preview (animated Penitent with the chosen skin palette, see <see cref="CoopPenitentPreview"/>,
/// falling back to the game's static skin preview sprite) on a procedural forest, name in the chosen color.
/// Built inside the host menu's canvas and driven by that menu's Update.
/// </summary>
internal sealed class CoopPlayerCustomizeScreen
{
    private const int RowName = 0, RowColor = 1, RowSkin = 2, RowDevice = 3, RowConfirm = 4, RowBack = 5, RowCount = 6;

    private static readonly Color LabelColor = new Color(0.80f, 0.80f, 0.80f, 1f);
    private static readonly Color ValueColor = Color.white;
    private static readonly Color SelectedColor = new Color(1f, 0.92f, 0.45f, 1f);

    private readonly Font font;
    private GameObject root;
    private Text titleText, subtitleText, legendText, previewNameText, previewSkinText;
    private Outline previewNameOutline;
    private Image previewSkinImage;
    private CoopPenitentPreview penitentPreview;
    private bool penitentPreviewFailed;
    private readonly Text[] labels = new Text[RowCount];
    private readonly Text[] values = new Text[RowCount];
    private readonly Image[] rowBgs = new Image[RowCount];

    private CoopCustomizeRequest request;
    private OnlineLocalPlayer[] drafts;
    private int page;
    private int selected;
    private bool editingName;
    private string nameBuffer = "";
    private float blinkTimer;
    private bool cursorOn = true;
    private float cooldown;
    private readonly CoopMenuNav nav = new CoopMenuNav();

    // Gamepad binding prompt (local flows only)
    private GameObject bindingOverlay;
    private Text bindingTitleText, bindingInfoText, bindingMessageText, bindingLegendText;
    private bool binding;
    private float bindingCooldown;
    private int bindingPadCount = -1;

    private ICoopCustomizeBinding Binding { get { return request != null ? request.Devices as ICoopCustomizeBinding : null; } }

    internal bool IsVisible { get { return root != null && root.activeSelf; } }

    internal CoopPlayerCustomizeScreen(Transform canvas, Font font)
    {
        this.font = font;
        Build(canvas);
    }

    // ------------------------------------------------------------------ construction

    private static GameObject Ui(string name, Transform parent, Vector2 pos, Vector2 size)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return go;
    }

    private Text AddText(Transform parent, string name, Vector2 pos, Vector2 size, int fontSize, TextAnchor anchor, Color color)
    {
        Text t = Ui(name, parent, pos, size).AddComponent<Text>();
        t.font = font;
        t.fontSize = fontSize;
        t.alignment = anchor;
        t.color = color;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    private void Build(Transform canvas)
    {
        root = Ui("CustomizePanel", canvas, Vector2.zero, new Vector2(1320f, 720f));
        Image pnl = root.AddComponent<Image>();
        pnl.color = new Color(0.08f, 0.08f, 0.10f, 0.98f);
        Outline pnlOut = root.AddComponent<Outline>();
        pnlOut.effectColor = new Color(0.75f, 0.55f, 0.20f, 0.85f);
        pnlOut.effectDistance = new Vector2(2.5f, -2.5f);
        CoopUiStyle.StylePanel(root);

        titleText = AddText(root.transform, "Title", new Vector2(0f, 318f), new Vector2(1200f, 44f), 26, TextAnchor.MiddleCenter, Color.white);
        CoopUiStyle.StyleTitle(titleText);
        subtitleText = AddText(root.transform, "Subtitle", new Vector2(0f, 282f), new Vector2(1200f, 28f), 15, TextAnchor.MiddleCenter, new Color(0.75f, 0.75f, 0.75f, 1f));
        CoopUiStyle.AddDivider(root.transform, new Vector2(0f, 258f), 1180f);

        // Left half: options
        string[] rowLabels = { "NOMBRE:", "COLOR DE TEXTO:", "ASPECTO:", "TIPO DE CONTROL:", "", "" };
        float[] rowY = { 170f, 100f, 30f, -40f, -140f, -205f };
        for (int r = 0; r < RowCount; r++)
        {
            bool button = r == RowConfirm || r == RowBack;
            GameObject row = Ui("Row_" + r, root.transform, new Vector2(-325f, rowY[r]), new Vector2(button ? 440f : 600f, button ? 50f : 56f));
            Image bg = row.AddComponent<Image>();
            bg.color = button ? new Color(0.12f, 0.28f, 0.16f, 0.95f) : new Color(0f, 0f, 0f, 0f);
            bg.raycastTarget = false;
            if (button) CoopUiStyle.StyleCard(row);
            rowBgs[r] = bg;
            if (button)
            {
                values[r] = AddText(row.transform, "Text", Vector2.zero, new Vector2(420f, 46f), 20, TextAnchor.MiddleCenter, ValueColor);
            }
            else
            {
                labels[r] = AddText(row.transform, "Label", new Vector2(-150f, 0f), new Vector2(280f, 40f), 18, TextAnchor.MiddleRight, LabelColor);
                labels[r].text = rowLabels[r];
                values[r] = AddText(row.transform, "Value", new Vector2(150f, 0f), new Vector2(300f, 40f), 18, TextAnchor.MiddleLeft, ValueColor);
            }
        }

        // Vertical divider between the halves
        GameObject split = Ui("Split", root.transform, new Vector2(0f, -15f), new Vector2(2f, 470f));
        Image splitImg = split.AddComponent<Image>();
        splitImg.color = new Color(0.60f, 0.50f, 0.28f, 0.55f);
        splitImg.raycastTarget = false;

        // Right half: preview
        GameObject frame = Ui("PreviewFrame", root.transform, new Vector2(325f, -15f), new Vector2(560f, 470f));
        Image frameImg = frame.AddComponent<Image>();
        frameImg.color = new Color(0.04f, 0.04f, 0.05f, 1f);
        frameImg.raycastTarget = false;
        Outline frameOut = frame.AddComponent<Outline>();
        frameOut.effectColor = new Color(0.60f, 0.48f, 0.22f, 0.9f);
        frameOut.effectDistance = new Vector2(2f, -2f);

        GameObject forest = Ui("Forest", frame.transform, Vector2.zero, new Vector2(552f, 462f));
        Image forestImg = forest.AddComponent<Image>();
        forestImg.sprite = CoopForestBackdrop.Get();
        forestImg.color = Color.white;
        forestImg.raycastTarget = false;

        // Static fallback (the game's skin preview image)
        GameObject skin = Ui("SkinPreview", frame.transform, new Vector2(0f, 10f), new Vector2(300f, 300f));
        previewSkinImage = skin.AddComponent<Image>();
        previewSkinImage.preserveAspect = true;
        previewSkinImage.raycastTarget = false;
        previewSkinImage.enabled = false;

        // Animated Penitent: between the name label (top) and the skin name (bottom)
        penitentPreview = CoopPenitentPreview.TryCreate(frame.transform, new Vector2(0f, -15f), new Vector2(520f, 330f));
        penitentPreviewFailed = penitentPreview == null;

        previewNameText = AddText(frame.transform, "PreviewName", new Vector2(0f, 178f), new Vector2(520f, 40f), 24, TextAnchor.MiddleCenter, Color.white);
        previewNameOutline = previewNameText.gameObject.AddComponent<Outline>();
        previewNameOutline.effectDistance = new Vector2(2f, -2f);
        Shadow nameShadow = previewNameText.gameObject.AddComponent<Shadow>();
        nameShadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        nameShadow.effectDistance = new Vector2(0f, -3f);

        previewSkinText = AddText(frame.transform, "PreviewSkinName", new Vector2(0f, -205f), new Vector2(520f, 30f), 16, TextAnchor.MiddleCenter, new Color(0.85f, 0.80f, 0.65f, 1f));
        previewSkinText.gameObject.AddComponent<Outline>().effectColor = Color.black;

        legendText = AddText(root.transform, "Legend", new Vector2(0f, -318f), new Vector2(1240f, 30f), 14, TextAnchor.MiddleCenter, new Color(0.65f, 0.65f, 0.65f, 1f));

        // "Press any button on the controller" prompt over the whole page (last child = drawn on top)
        bindingOverlay = Ui("BindingOverlay", root.transform, Vector2.zero, new Vector2(1320f, 720f));
        Image bindingBg = bindingOverlay.AddComponent<Image>();
        bindingBg.color = new Color(0.03f, 0.03f, 0.04f, 0.96f);
        bindingBg.raycastTarget = false;
        bindingTitleText = AddText(bindingOverlay.transform, "BindingTitle", new Vector2(0f, 90f), new Vector2(1200f, 60f), 30, TextAnchor.MiddleCenter, SelectedColor);
        bindingInfoText = AddText(bindingOverlay.transform, "BindingInfo", new Vector2(0f, 20f), new Vector2(1200f, 36f), 18, TextAnchor.MiddleCenter, Color.white);
        bindingMessageText = AddText(bindingOverlay.transform, "BindingMessage", new Vector2(0f, -40f), new Vector2(1200f, 36f), 18, TextAnchor.MiddleCenter, new Color(1f, 0.55f, 0.45f, 1f));
        bindingLegendText = AddText(bindingOverlay.transform, "BindingLegend", new Vector2(0f, -260f), new Vector2(1200f, 30f), 14, TextAnchor.MiddleCenter, new Color(0.65f, 0.65f, 0.65f, 1f));
        bindingOverlay.SetActive(false);

        root.SetActive(false);
    }

    // ------------------------------------------------------------------ lifecycle

    /// <summary>Online join flow: starts at the first local player with <paramref name="defaults"/> (one entry per local player).</summary>
    internal void Begin(OnlineLocalPlayer[] defaults, string code, Action<OnlineLocalPlayer[]> confirm, Action cancel)
    {
        Begin(new CoopCustomizeRequest
        {
            Mode = CoopCustomizeMode.OnlineJoin,
            Players = defaults,
            RoomCode = code ?? "",
            OnAllDone = confirm,
            OnBack = cancel
        });
    }

    /// <summary>
    /// Online join flow: allows cycling devices on each page while requiring any controller player
    /// to bind a physical gamepad ("Press any gamepad button for Player N") before continuing.
    /// </summary>
    private sealed class OnlineJoinDevices : ICoopCustomizeBinding
    {
        private readonly OnlineLocalPlayer[] drafts;

        internal OnlineJoinDevices(OnlineLocalPlayer[] drafts)
        {
            this.drafts = drafts;
        }

        public string Label(int page)
        {
            if (page < 0 || page >= drafts.Length) return "";
            if (IsController(page)) return CoopPlayerListScreen.ControllerLabel(drafts[page].JoystickKey);
            return OnlineLocalPlayers.DeviceName(drafts[page].Device);
        }

        public bool Cycle(int page, int dir)
        {
            if (page < 0 || page >= drafts.Length) return false;
            OnlineLocalDevice[] devices = new OnlineLocalDevice[drafts.Length];
            for (int i = 0; i < drafts.Length; i++) devices[i] = drafts[i].Device;
            OnlineLocalDevice next = OnlineDeviceRules.Cycle(devices, page, dir);
            if (next == drafts[page].Device) return false;
            drafts[page].Device = next;
            drafts[page].JoystickKey = "";
            return true;
        }

        public bool IsController(int page)
        {
            return page >= 0 && page < drafts.Length && OnlineLocalPlayers.PadIndexOf(drafts[page].Device) >= 0;
        }

        public bool IsBound(int page)
        {
            return IsController(page)
                && !string.IsNullOrEmpty(drafts[page].JoystickKey)
                && Player2Pad.FindJoystickByKey(drafts[page].JoystickKey) != null;
        }

        public string TryBind(int page, string joystickKey)
        {
            if (page < 0 || page >= drafts.Length || string.IsNullOrEmpty(joystickKey))
                return CoopLoc.T("Mando no válido", "Invalid gamepad");
            for (int i = 0; i < drafts.Length; i++)
            {
                if (i != page && IsController(i) && drafts[i].JoystickKey == joystickKey)
                    return CoopLoc.T($"Ese mando ya está asignado al Jugador {i + 1}", $"That gamepad is already assigned to Player {i + 1}");
            }
            drafts[page].JoystickKey = joystickKey;
            return null;
        }
    }

    internal void Begin(CoopCustomizeRequest req)
    {
        if (req == null || req.Players == null || req.Players.Length == 0) return;
        request = req;
        drafts = req.Players;
        if (request.Mode == CoopCustomizeMode.OnlineJoin)
        {
            // Ask each controller player to assign their physical gamepad on every room join.
            for (int i = 0; i < drafts.Length; i++) drafts[i].JoystickKey = "";
            if (request.Devices == null) request.Devices = new OnlineJoinDevices(drafts);
        }
        page = Mathf.Clamp(req.StartPage, 0, drafts.Length - 1);
        selected = page == req.StartPage && req.StartPage > 0 ? RowConfirm : RowName;
        editingName = false;
        binding = false;
        if (bindingOverlay != null) bindingOverlay.SetActive(false);
        cooldown = 0.3f;
        nav.Reset();
        CoopGameSetupUI.ApplyGameFont(root);
        root.SetActive(true);
        root.transform.SetAsLastSibling();
        if (penitentPreview != null && !penitentPreview.SetVisible(true)) penitentPreviewFailed = true;
        CoopUiFontScaler.NotifyMenuShown();
        Refresh();
        MaybeStartBinding();
    }

    internal void Hide()
    {
        editingName = false;
        binding = false;
        if (bindingOverlay != null) bindingOverlay.SetActive(false);
        if (penitentPreview != null) penitentPreview.SetVisible(false);
        if (root != null) root.SetActive(false);
    }

    private OnlineLocalPlayer Current { get { return drafts[page]; } }
    private bool IsLastPage { get { return page >= drafts.Length - 1; } }

    internal void Update()
    {
        if (!IsVisible || drafts == null) return;
        float dt = Time.unscaledDeltaTime;

        blinkTimer += dt;
        if (blinkTimer >= 0.45f)
        {
            blinkTimer = 0f;
            cursorOn = !cursorOn;
            if (editingName) Refresh();
        }

        if (cooldown > 0f) { cooldown -= dt; return; }

        if (binding)
        {
            HandleBinding(dt);
            return;
        }

        if (editingName)
        {
            HandleNameTyping();
            return;
        }

        nav.Read();
        if (nav.Cancel) { GoBack(); return; }
        if (nav.Up) { Move(-1); return; }
        if (nav.Down) { Move(1); return; }
        if (nav.Left || nav.Right) { Change(nav.Right ? 1 : -1); return; }
        if (nav.Confirm) Activate(nav.ConfirmFromKeyboard);
    }

    private void Move(int dir)
    {
        selected = (selected + dir + RowCount) % RowCount;
        Sfx("event:/SFX/UI/ChangeTab");
        Refresh();
    }

    private void Change(int dir)
    {
        OnlineLocalPlayer p = Current;
        switch (selected)
        {
            case RowColor:
            {
                int n = CoopGameConfig.Palette.Length;
                p.ColorIndex = ((p.ColorIndex + dir) % n + n) % n;
                break;
            }
            case RowSkin:
            {
                int n = CoopGameConfig.AvailableSkins.Length;
                int i = CoopGameConfig.GetSkinIndex(p.SkinId);
                p.SkinId = CoopGameConfig.AvailableSkins[((i + dir) % n + n) % n].Id;
                break;
            }
            case RowDevice:
            {
                if (request.Devices != null)
                {
                    if (!request.Devices.Cycle(page, dir)) { Sfx("event:/SFX/UI/ChangeTab"); return; }
                    break;
                }
                OnlineLocalDevice[] devices = new OnlineLocalDevice[drafts.Length];
                for (int i = 0; i < drafts.Length; i++) devices[i] = drafts[i].Device;
                OnlineLocalDevice next = OnlineDeviceRules.Cycle(devices, page, dir);
                if (next == p.Device) { Sfx("event:/SFX/UI/ChangeTab"); return; }
                p.Device = next;
                break;
            }
            default:
                return;
        }
        Sfx("event:/SFX/UI/ChangeTab");
        Refresh();
    }

    private void Activate(bool fromKeyboard)
    {
        switch (selected)
        {
            case RowName:
                if (!fromKeyboard) { Sfx("event:/SFX/UI/ChangeTab"); return; } // typing needs a keyboard
                editingName = true;
                nameBuffer = Current.Name ?? "";
                cursorOn = true;
                Sfx("event:/SFX/UI/ButtonPress");
                Refresh();
                break;
            case RowColor:
            case RowSkin:
                Change(1);
                break;
            case RowDevice:
                if (Binding != null)
                {
                    if (Binding.IsController(page)) StartBinding();
                    else Sfx("event:/SFX/UI/ChangeTab");
                }
                else Change(1);
                break;
            case RowConfirm:
                Next();
                break;
            case RowBack:
                GoBack();
                break;
        }
    }

    private bool NeedsBinding { get { return Binding != null && Binding.IsController(page) && !Binding.IsBound(page); } }

    private void Next()
    {
        // A gamepad player cannot continue without a gamepad bound
        if (NeedsBinding) { StartBinding(); return; }

        Sfx("event:/SFX/UI/EquipItem");
        request.OnPageConfirmed?.Invoke(page);
        if (!IsLastPage)
        {
            page++;
            selected = RowName;
            cooldown = 0.2f;
            nav.Reset();
            Refresh();
            MaybeStartBinding();
            return;
        }
        Hide();
        request.OnAllDone?.Invoke(drafts);
    }

    private void GoBack()
    {
        Sfx("event:/SFX/UI/ChangeTab");
        if (page > 0)
        {
            page--;
            selected = RowConfirm;
            cooldown = 0.2f;
            nav.Reset();
            Refresh();
            return;
        }
        Hide();
        request.OnBack?.Invoke();
    }

    // ------------------------------------------------------------------ gamepad binding

    private void MaybeStartBinding()
    {
        if (NeedsBinding) StartBinding();
    }

    private void StartBinding()
    {
        binding = true;
        bindingCooldown = 0.35f; // the press that opened the prompt must not bind itself
        bindingPadCount = -1;
        selected = RowConfirm;
        bindingTitleText.text = CoopLoc.T("Pulsa cualquier botón del mando para el Jugador ", "Press any gamepad button for Player ") + PlayerNumber;
        bindingMessageText.text = "";
        bindingLegendText.text = CoopLoc.T("[Esc / Select (Back) del mando] Cancelar", "[Esc / Select (Back) on gamepad] Cancel");
        UpdateBindingInfo();
        bindingOverlay.SetActive(true);
        bindingOverlay.transform.SetAsLastSibling();
        Sfx("event:/SFX/UI/ButtonPress");
        Refresh();
    }

    private void EndBinding()
    {
        binding = false;
        bindingOverlay.SetActive(false);
        cooldown = 0.25f;
        nav.Reset();
        Refresh();
    }

    private void UpdateBindingInfo()
    {
        int count = Rewired.ReInput.isReady && Rewired.ReInput.controllers != null && Rewired.ReInput.controllers.Joysticks != null
            ? Rewired.ReInput.controllers.Joysticks.Count : 0;
        if (count == bindingPadCount) return;
        bindingPadCount = count;
        bindingInfoText.text = count == 0
            ? CoopLoc.T("No hay mandos conectados: conecta uno", "No gamepads connected: connect one")
            : CoopLoc.T("Mandos conectados: ", "Connected gamepads: ") + count;
    }

    private void HandleBinding(float dt)
    {
        UpdateBindingInfo();
        if (bindingCooldown > 0f) { bindingCooldown -= dt; return; }

        if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Backspace))
        {
            Sfx("event:/SFX/UI/ChangeTab");
            EndBinding();
            return;
        }

        bool cancelButton;
        Rewired.Joystick pad = Player2Pad.ScanButtonPress(out cancelButton);
        if (pad == null) return;
        if (cancelButton)
        {
            Sfx("event:/SFX/UI/ChangeTab");
            EndBinding();
            return;
        }

        string error = Binding != null ? Binding.TryBind(page, Player2Pad.JoystickKey(pad)) : CoopLoc.T("Mando no válido", "Invalid gamepad");
        if (error != null)
        {
            bindingMessageText.text = error;
            Sfx("event:/SFX/UI/ChangeTab");
            return;
        }
        Sfx("event:/SFX/UI/EquipItem");
        EndBinding();
    }

    private void HandleNameTyping()
    {
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            editingName = false;
            cooldown = 0.15f;
            Refresh();
            return;
        }
        foreach (char c in Input.inputString)
        {
            if (c == '\b')
            {
                if (nameBuffer.Length > 0) nameBuffer = nameBuffer.Substring(0, nameBuffer.Length - 1);
            }
            else if (c == '\n' || c == '\r')
            {
                editingName = false;
                Current.Name = CoopGameConfig.SanitizePlayerName(nameBuffer, Current.Name);
                cooldown = 0.15f;
                Sfx("event:/SFX/UI/EquipItem");
                Refresh();
                return;
            }
            else if (!char.IsControl(c) && nameBuffer.Length < CoopGameConfig.MaxPlayerNameLength)
            {
                nameBuffer += c;
            }
        }
        Refresh();
    }

    // ------------------------------------------------------------------ display

    private static string OnlineDeviceLabel(OnlineLocalDevice d)
    {
        string label = OnlineLocalPlayers.DeviceName(d);
        int pad = OnlineLocalPlayers.PadIndexOf(d);
        if (pad >= 0 && Player2Pad.GetJoystickByIndex(pad) == null) label += " (no conectado)";
        return label;
    }

    private string DeviceLabel()
    {
        return request.Devices != null ? request.Devices.Label(page) : OnlineDeviceLabel(Current.Device);
    }

    private int PlayerNumber
    {
        get
        {
            int[] numbers = request.PlayerNumbers;
            return numbers != null && page < numbers.Length ? numbers[page] : page + 1;
        }
    }

    private string Subtitle()
    {
        int n = drafts.Length;
        switch (request.Mode)
        {
            case CoopCustomizeMode.LocalSlotSetup:
                return n > 1
                    ? CoopLoc.T($"Jugador local {page + 1} de {n}   |   Nueva partida cooperativa", $"Local player {page + 1} of {n}   |   New co-op match")
                    : CoopLoc.T("Elige cómo se verá este jugador   |   Nueva partida cooperativa", "Choose how this player will look   |   New co-op match");
            case CoopCustomizeMode.HostMatchConfig:
                return CoopLoc.T("Elige cómo se verá este jugador   |   Partida guardada", "Choose how this player will look   |   Saved match");
            default:
                return n > 1
                    ? CoopLoc.T($"Jugador {page + 1} de {n} en este PC   |   Sala {CoopCodeFont.Mark(request.RoomCode)}", $"Player {page + 1} of {n} on this PC   |   Room {CoopCodeFont.Mark(request.RoomCode)}")
                    : CoopLoc.T($"Elige cómo te verán los demás jugadores   |   Sala {CoopCodeFont.Mark(request.RoomCode)}", $"Choose how other players will see you   |   Room {CoopCodeFont.Mark(request.RoomCode)}");
        }
    }

    private string ConfirmLabel()
    {
        if (!IsLastPage) return CoopLoc.T("SIGUIENTE", "NEXT");
        switch (request.Mode)
        {
            case CoopCustomizeMode.LocalSlotSetup: return CoopLoc.T("CONTINUAR", "CONTINUE");
            case CoopCustomizeMode.HostMatchConfig: return CoopLoc.T("COMENZAR PARTIDA", "START MATCH");
            default: return CoopLoc.T("UNIRSE A LA SALA", "JOIN ROOM");
        }
    }

    private string BackLabel()
    {
        if (page > 0) return CoopLoc.T("ATRÁS", "BACK");
        return request.Mode == CoopCustomizeMode.OnlineJoin
            ? CoopLoc.T("ATRÁS (SALIR DE LA SALA)", "BACK (LEAVE ROOM)")
            : CoopLoc.T("ATRÁS (SIN GUARDAR)", "BACK (DISCARD)");
    }

    private void Refresh()
    {
        if (drafts == null || request == null) return;
        OnlineLocalPlayer p = Current;
        int colorIdx = Mathf.Clamp(p.ColorIndex, 0, CoopGameConfig.Palette.Length - 1);
        CoopGameConfig.PaletteEntry pal = CoopGameConfig.Palette[colorIdx];

        titleText.text = CoopLoc.T("PERSONALIZANDO JUGADOR ", "CUSTOMIZING PLAYER ") + PlayerNumber;
        labels[RowName].text = CoopLoc.T("NOMBRE", "NAME");
        labels[RowColor].text = CoopLoc.T("COLOR", "COLOR");
        labels[RowSkin].text = CoopLoc.T("SKIN", "SKIN");
        labels[RowDevice].text = CoopLoc.T("TIPO DE CONTROL", "INPUT DEVICE");
        CoopCodeLine.SetText(subtitleText, Subtitle());

        string name = editingName ? nameBuffer + (cursorOn ? "|" : " ") : p.Name;
        string device = DeviceLabel();
        values[RowName].text = editingName ? $"[ {name} ]  (Enter)" : $"[ {name} ]";
        values[RowColor].text = selected == RowColor ? $"◄  {pal.Name}  ►" : pal.Name;
        values[RowSkin].text = selected == RowSkin ? $"◄  {CoopGameConfig.GetSkinDisplayName(p.SkinId)}  ►" : CoopGameConfig.GetSkinDisplayName(p.SkinId);
        if (request.Mode == CoopCustomizeMode.OnlineJoin)
        {
            if (selected == RowDevice && Binding != null && Binding.IsController(page))
            {
                string bindHint = Binding.IsBound(page)
                    ? CoopLoc.T("Enter: reasignar", "Enter: rebind")
                    : CoopLoc.T("Enter: asignar", "Enter: bind");
                values[RowDevice].text = $"◄  {device}  ►   [{bindHint}]";
            }
            else
            {
                values[RowDevice].text = selected == RowDevice ? $"◄  {device}  ►" : device;
            }
        }
        else if (Binding != null)
            values[RowDevice].text = selected == RowDevice && Binding.IsController(page)
                ? $"{device}   [{CoopLoc.T("Enter: reasignar", "Enter: rebind")}]"
                : device;
        else
            values[RowDevice].text = selected == RowDevice ? $"◄  {device}  ►" : device;
        values[RowConfirm].text = ConfirmLabel();
        values[RowBack].text = BackLabel();

        for (int r = 0; r < RowCount; r++)
        {
            bool sel = r == selected;
            if (r == RowConfirm || r == RowBack)
            {
                bool confirm = r == RowConfirm;
                rowBgs[r].color = confirm
                    ? (sel ? new Color(0.20f, 0.55f, 0.28f, 1f) : new Color(0.12f, 0.28f, 0.16f, 0.95f))
                    : (sel ? new Color(0.50f, 0.20f, 0.16f, 1f) : new Color(0.25f, 0.12f, 0.10f, 0.95f));
                values[r].color = sel ? Color.yellow : Color.white;
                continue;
            }
            rowBgs[r].color = sel ? new Color(1f, 0.85f, 0.4f, 0.08f) : new Color(0f, 0f, 0f, 0f);
            labels[r].color = sel ? SelectedColor : LabelColor;
            values[r].color = sel ? SelectedColor : ValueColor;
        }
        values[RowColor].color = pal.Color;

        // Preview
        previewNameText.text = string.IsNullOrEmpty(p.Name) ? "-" : p.Name;
        previewNameText.color = pal.Color;
        previewNameOutline.effectColor = pal.Outline;
        previewSkinText.text = CoopGameConfig.GetSkinDisplayName(p.SkinId);
        RefreshSkinPreview(p.SkinId);

        legendText.text = editingName
            ? CoopLoc.T("Escribe el nombre   |   [Enter] Confirmar   |   [Esc] Cancelar", "Type name   |   [Enter] Confirm   |   [Esc] Cancel")
            : CoopLoc.T("[Arriba/Abajo] Seleccionar   |   [Izq/Der] Cambiar   |   [Enter / A] Editar / Aceptar   |   [Esc / B] Atrás", "[Up/Down] Select   |   [Left/Right] Change   |   [Enter / A] Edit / Confirm   |   [Esc / B] Back");
    }

    private void RefreshSkinPreview(string skinId)
    {
        if (!penitentPreviewFailed && penitentPreview != null)
        {
            penitentPreview.SetSkin(skinId);
            previewSkinImage.enabled = false;
            return;
        }

        Sprite preview = null;
        try { preview = Core.ColorPaletteManager != null ? Core.ColorPaletteManager.GetPaletteSpritePreview(skinId) : null; }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopPlayerCustomizeScreen.Preview"); }
        previewSkinImage.sprite = preview;
        previewSkinImage.enabled = preview != null;
    }

    private static void Sfx(string ev)
    {
        Core.Audio?.PlayOneShot(ev);
    }
}
