using System;
using Framework.Managers;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>Everything one run of the player list needs.</summary>
internal sealed class CoopPlayerListRequest
{
    internal string Title = "JUGADORES DE LA PARTIDA";
    internal string Subtitle = "";
    internal string StartLabel = "COMENZAR";
    internal string BackLabel = "VOLVER";
    internal LocalPlayerListModel Model;
    /// <summary>Optional live line under the actions (e.g. the room code); evaluated every frame.</summary>
    internal Func<string> StatusText;
    /// <summary>Optional per-frame hook while the list is active and accepting input (extra keys of the host menu).</summary>
    internal Action OnTick;
    /// <summary>Called after the model changed (row added/removed or a mode toggled).</summary>
    internal Action OnChanged;
    internal Action OnStart;
    internal Action OnBack;
}

/// <summary>
/// Vertical list of the local match players, one row per player ("Jugador N" + "Teclado" or "Mando N" with a gamepad icon).
/// Rows can be added/removed (<see cref="LocalPlayerListModel"/> owns the rules) and each row toggles Keyboard / Controller
/// (/ Online) with the same keyboard + gamepad navigation as the other coop menus (<see cref="CoopMenuNav"/>).
/// Built inside the host menu's canvas and driven by that menu's Update, like <see cref="CoopPlayerCustomizeScreen"/>.
/// </summary>
internal sealed class CoopPlayerListScreen
{
    private const int MaxRows = LocalPlayerListModel.MaxPlayers;
    private const int ItemAdd = 10, ItemRemove = 11, ItemDamageNums = 14, ItemStatusBars = 15, ItemStart = 12, ItemBack = 13;

    private static readonly Color LabelColor = new Color(0.80f, 0.80f, 0.80f, 1f);
    private static readonly Color SelectedColor = new Color(1f, 0.92f, 0.45f, 1f);

    private readonly Font font;
    private GameObject root;
    private Text titleText, subtitleText, statusText, f9TipText, legendText;
    private readonly Image[] rowBgs = new Image[MaxRows];
    private readonly Text[] rowNames = new Text[MaxRows];
    private readonly Text[] rowModes = new Text[MaxRows];
    private readonly Image[] rowIcons = new Image[MaxRows];
    private readonly GameObject[] rowObjs = new GameObject[MaxRows];
    private GameObject addObj, removeObj, dmgNumsObj, statusBarsObj, startObj, backObj;
    private Image addBg, removeBg, dmgNumsBg, statusBarsBg, startBg, backBg;
    private Text addText, removeText, dmgNumsText, statusBarsText, startText, backText;

    private CoopPlayerListRequest request;
    private readonly int[] items = new int[MaxRows + 6];
    private int itemCount;
    private int selected;
    private float cooldown;
    private readonly CoopMenuNav nav = new CoopMenuNav();

    internal bool IsVisible { get { return root != null && root.activeSelf; } }

    internal CoopPlayerListScreen(Transform canvas, Font font)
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
        root = Ui("PlayerListPanel", canvas, Vector2.zero, new Vector2(1320f, 760f));
        Image pnl = root.AddComponent<Image>();
        pnl.color = new Color(0.08f, 0.08f, 0.10f, 0.98f);
        Outline pnlOut = root.AddComponent<Outline>();
        pnlOut.effectColor = new Color(0.75f, 0.55f, 0.20f, 0.85f);
        pnlOut.effectDistance = new Vector2(2.5f, -2.5f);
        CoopUiStyle.StylePanel(root);

        titleText = AddText(root.transform, "Title", new Vector2(0f, 338f), new Vector2(1200f, 44f), 26, TextAnchor.MiddleCenter, Color.white);
        CoopUiStyle.StyleTitle(titleText);
        subtitleText = AddText(root.transform, "Subtitle", new Vector2(0f, 302f), new Vector2(1200f, 28f), 15, TextAnchor.MiddleCenter, new Color(0.75f, 0.75f, 0.75f, 1f));
        CoopUiStyle.AddDivider(root.transform, new Vector2(0f, 278f), 1180f);

        Sprite icon = ControllerIcon();
        for (int i = 0; i < MaxRows; i++)
        {
            GameObject row = Ui("PlayerRow_" + i, root.transform, new Vector2(0f, 222f - i * 66f), new Vector2(1000f, 56f));
            rowObjs[i] = row;
            Image bg = row.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0f);
            bg.raycastTarget = false;
            rowBgs[i] = bg;

            rowNames[i] = AddText(row.transform, "Name", new Vector2(-330f, 0f), new Vector2(300f, 44f), 22, TextAnchor.MiddleLeft, Color.white);
            // The mode text is left-aligned inside a wide box; the icon is placed after its measured width in Refresh
            rowModes[i] = AddText(row.transform, "Mode", new Vector2(190f, 0f), new Vector2(560f, 44f), 22, TextAnchor.MiddleLeft, Color.white);

            GameObject iconObj = Ui("Icon", row.transform, Vector2.zero, new Vector2(36f, 24f));
            Image iconImg = iconObj.AddComponent<Image>();
            iconImg.sprite = icon;
            iconImg.raycastTarget = false;
            rowIcons[i] = iconImg;
        }

        addObj = MakeButton("AddButton", new Vector2(-230f, -62f), new Vector2(420f, 46f), out addBg, out addText);
        removeObj = MakeButton("RemoveButton", new Vector2(230f, -62f), new Vector2(420f, 46f), out removeBg, out removeText);
        dmgNumsObj = MakeButton("DamageNumbersButton", new Vector2(-230f, -124f), new Vector2(420f, 46f), out dmgNumsBg, out dmgNumsText);
        statusBarsObj = MakeButton("StatusBarsButton", new Vector2(230f, -124f), new Vector2(420f, 46f), out statusBarsBg, out statusBarsText);
        startObj = MakeButton("StartButton", new Vector2(-230f, -192f), new Vector2(420f, 52f), out startBg, out startText);
        backObj = MakeButton("BackButton", new Vector2(230f, -192f), new Vector2(420f, 52f), out backBg, out backText);

        statusText = AddText(root.transform, "Status", new Vector2(0f, -250f), new Vector2(1200f, 28f), 16, TextAnchor.MiddleCenter, new Color(0.45f, 0.85f, 0.95f, 1f));
        f9TipText = AddText(root.transform, "F9Tip", new Vector2(0f, -288f), new Vector2(1240f, 28f), 14, TextAnchor.MiddleCenter, new Color(0.95f, 0.85f, 0.50f, 1f));
        legendText = AddText(root.transform, "Legend", new Vector2(0f, -328f), new Vector2(1240f, 28f), 14, TextAnchor.MiddleCenter, new Color(0.65f, 0.65f, 0.65f, 1f));
        legendText.text = "[Arriba/Abajo] Seleccionar   |   [Izq/Der / Enter / A] Cambiar control   |   [Esc / B] Atrás";

        root.SetActive(false);
    }

    private GameObject MakeButton(string name, Vector2 pos, Vector2 size, out Image bg, out Text text)
    {
        GameObject btn = Ui(name, root.transform, pos, size);
        bg = btn.AddComponent<Image>();
        bg.raycastTarget = false;
        CoopUiStyle.StyleCard(btn);
        text = AddText(btn.transform, "Text", Vector2.zero, new Vector2(size.x - 20f, size.y - 4f), 20, TextAnchor.MiddleCenter, Color.white);
        return btn;
    }

    // ------------------------------------------------------------------ gamepad icon

    private static Sprite controllerIcon;

    /// <summary>
    /// Small procedural gamepad silhouette (the game's pixel font has no reliable controller glyph and the base game ships no
    /// such sprite): body, two grips, a D-pad and two buttons carved out. White, tinted by the Image color.
    /// </summary>
    internal static Sprite ControllerIcon()
    {
        if (controllerIcon != null) return controllerIcon;

        const int w = 24, h = 14;
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Point;
        tex.wrapMode = TextureWrapMode.Clamp;
        Color32 clear = new Color32(255, 255, 255, 0);
        Color32 solid = new Color32(255, 255, 255, 255);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool body = x >= 3 && x <= 20 && y >= 5 && y <= 11;
                bool gripL = (x - 5) * (x - 5) + (y - 5) * (y - 5) <= 16;
                bool gripR = (x - 18) * (x - 18) + (y - 5) * (y - 5) <= 16;
                bool inside = body || gripL || gripR;
                bool dpad = (Math.Abs(x - 7) <= 1 && Math.Abs(y - 8) <= 2) || (Math.Abs(x - 7) <= 2 && Math.Abs(y - 8) <= 1);
                bool button = (x == 16 && y == 9) || (x == 18 && y == 8) || (x == 16 && y == 7) || (x == 14 && y == 8);
                tex.SetPixel(x, y, inside && !dpad && !button ? solid : clear);
            }
        }
        tex.Apply();
        controllerIcon = Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
        return controllerIcon;
    }

    // ------------------------------------------------------------------ lifecycle

    internal void Begin(CoopPlayerListRequest req)
    {
        if (req == null || req.Model == null) return;
        request = req;
        selected = 0;
        cooldown = 0.3f;
        nav.Reset();
        CoopGameSetupUI.ApplyGameFont(root);
        root.SetActive(true);
        root.transform.SetAsLastSibling();
        CoopUiFontScaler.NotifyMenuShown();
        Refresh();
    }

    internal void Hide()
    {
        if (root != null) root.SetActive(false);
    }

    internal void Update()
    {
        if (!IsVisible || request == null) return;

        RefreshStatus();

        if (cooldown > 0f) { cooldown -= Time.unscaledDeltaTime; return; }

        request.OnTick?.Invoke();
        if (!IsVisible) return; // the hook may have closed the menu

        nav.Read();
        if (nav.Cancel) { GoBack(); return; }
        if (nav.Up) { Move(-1); return; }
        if (nav.Down) { Move(1); return; }
        if (nav.Left || nav.Right) { Horizontal(nav.Right ? 1 : -1); return; }
        if (nav.Confirm) Activate();
    }

    private LocalPlayerListModel Model { get { return request.Model; } }

    private void BuildItems()
    {
        itemCount = 0;
        for (int i = 0; i < Model.Count; i++) items[itemCount++] = i;
        if (Model.CanAdd) items[itemCount++] = ItemAdd;
        if (Model.CanRemove) items[itemCount++] = ItemRemove;
        items[itemCount++] = ItemDamageNums;
        items[itemCount++] = ItemStatusBars;
        items[itemCount++] = ItemStart;
        items[itemCount++] = ItemBack;
        if (selected >= itemCount) selected = itemCount - 1;
        if (selected < 0) selected = 0;
    }

    private int SelectedItem { get { return items[Mathf.Clamp(selected, 0, itemCount - 1)]; } }

    private void Move(int dir)
    {
        selected = (selected + dir + itemCount) % itemCount;
        Sfx("event:/SFX/UI/ChangeTab");
        Refresh();
    }

    private void Horizontal(int dir)
    {
        int item = SelectedItem;
        if (item < MaxRows)
        {
            CycleRow(item, dir);
            return;
        }
        // Add / Remove sit side by side; Start / Back too
        int target = -1;
        if (item == ItemAdd && Model.CanRemove) target = ItemRemove;
        else if (item == ItemRemove && Model.CanAdd) target = ItemAdd;
        else if (item == ItemDamageNums) target = ItemStatusBars;
        else if (item == ItemStatusBars) target = ItemDamageNums;
        else if (item == ItemStart) target = ItemBack;
        else if (item == ItemBack) target = ItemStart;
        if (target < 0) return;
        for (int i = 0; i < itemCount; i++) if (items[i] == target) { selected = i; break; }
        Sfx("event:/SFX/UI/ChangeTab");
        Refresh();
    }

    private void Activate()
    {
        int item = SelectedItem;
        if (item < MaxRows) { CycleRow(item, 1); return; }
        switch (item)
        {
            case ItemAdd:
                if (Model.Add()) { Sfx("event:/SFX/UI/EquipItem"); Changed(); }
                break;
            case ItemRemove:
                if (Model.RemoveLast()) { Sfx("event:/SFX/UI/ButtonPress"); Changed(); }
                break;
            case ItemDamageNums:
                CoopGameConfig.ShowDamageNumbers = !CoopGameConfig.ShowDamageNumbers;
                CoopGameConfig.Save();
                Sfx("event:/SFX/UI/EquipItem");
                Refresh();
                break;
            case ItemStatusBars:
                CoopGameConfig.ShowElementalStatusBars = !CoopGameConfig.ShowElementalStatusBars;
                CoopGameConfig.Save();
                Sfx("event:/SFX/UI/EquipItem");
                Refresh();
                break;
            case ItemStart:
                Sfx("event:/SFX/UI/ButtonPress");
                request.OnStart?.Invoke();
                break;
            case ItemBack:
                GoBack();
                break;
        }
    }

    private void CycleRow(int index, int dir)
    {
        if (index >= Model.Count) return;
        if (Model.CycleMode(index, dir)) { Sfx("event:/SFX/UI/ChangeTab"); Changed(); }
        else Sfx("event:/SFX/UI/ChangeTab");
    }

    private void GoBack()
    {
        Sfx("event:/SFX/UI/ChangeTab");
        request.OnBack?.Invoke();
    }

    private void Changed()
    {
        request.OnChanged?.Invoke();
        Refresh();
    }

    // ------------------------------------------------------------------ display

    /// <summary>"Mando 2" for a bound connected gamepad (its position among connected ones), or why it has no number.</summary>
    internal static string ControllerLabel(string joystickKey)
    {
        if (string.IsNullOrEmpty(joystickKey)) return CoopLoc.T("Mando (sin asignar)", "Gamepad (unassigned)", pt: "Controle (não atribuído)", fr: "Manette (non assignée)", de: "Controller (nicht zugewiesen)", it: "Controller (non assegnato)");
        Rewired.Joystick joy = Player2Pad.FindJoystickByKey(joystickKey);
        if (joy == null) return CoopLoc.T("Mando (no conectado)", "Gamepad (disconnected)", pt: "Controle (desconectado)", fr: "Manette (déconnectée)", de: "Controller (getrennt)", it: "Controller (disconnesso)");
        return CoopLoc.T("Mando ", "Gamepad ", pt: "Controle ", fr: "Manette ", de: "Controller ", it: "Controller ") + (Player2Pad.JoystickIndexOf(joy) + 1);
    }

    private static string ModeLabel(LocalPlayerEntry e)
    {
        switch (e.Mode)
        {
            case LocalPlayerMode.Keyboard: return CoopLoc.T("Teclado", "Keyboard", pt: "Teclado", fr: "Clavier", de: "Tastatur", it: "Tastiera");
            case LocalPlayerMode.Online: return CoopLoc.T("En línea (Steam)", "Online (Steam)", pt: "Online (Steam)", fr: "En ligne (Steam)", de: "Online (Steam)", it: "Online (Steam)");
            case LocalPlayerMode.Skip: return CoopLoc.T("Saltar (no juega)", "Skip (not playing)", pt: "Pular (não joga)", fr: "Passer (absent)", de: "Überspringen (spielt nicht)", it: "Salta (non gioca)");
            default: return ControllerLabel(e.JoystickKey);
        }
    }

    private void RefreshStatus()
    {
        string s = request.StatusText != null ? request.StatusText() : "";
        CoopCodeLine.SetText(statusText, s);
    }

    internal void Refresh()
    {
        if (request == null) return;
        BuildItems();
        int item = SelectedItem;

        titleText.text = request.Title;
        subtitleText.text = request.Subtitle ?? "";

        for (int i = 0; i < MaxRows; i++)
        {
            bool active = i < Model.Count;
            rowObjs[i].SetActive(active);
            if (!active) continue;

            LocalPlayerEntry e = Model[i];
            bool sel = item == i;
            int colorIdx = Mathf.Clamp(CoopGameConfig.Slots[i].ColorIndex, 0, CoopGameConfig.Palette.Length - 1);
            Color32 pal = CoopGameConfig.Palette[colorIdx].Color;

            rowBgs[i].color = sel ? new Color(1f, 0.85f, 0.4f, 0.10f) : new Color(0f, 0f, 0f, 0f);
            rowNames[i].text = CoopLoc.T("Jugador ", "Player ", pt: "Jogador ", fr: "Joueur ", de: "Spieler ", it: "Giocatore ") + (i + 1);
            rowNames[i].color = pal;

            string mode = ModeLabel(e);
            rowModes[i].text = sel ? "◄  " + mode + "  ►" : mode;
            rowModes[i].color = sel ? SelectedColor : (e.Mode == LocalPlayerMode.Skip ? new Color(0.55f, 0.55f, 0.55f, 1f) : Color.white);

            bool controller = e.Mode == LocalPlayerMode.Controller;
            rowIcons[i].gameObject.SetActive(controller);
            if (controller)
            {
                // Right after the (measured) mode text; the text box starts at x = 190 - 280
                float textLeft = rowModes[i].rectTransform.anchoredPosition.x - rowModes[i].rectTransform.sizeDelta.x * 0.5f;
                rowIcons[i].rectTransform.anchoredPosition = new Vector2(textLeft + rowModes[i].preferredWidth + 34f, 0f);
                rowIcons[i].color = sel ? SelectedColor : (string.IsNullOrEmpty(e.JoystickKey) ? new Color(0.7f, 0.7f, 0.7f, 1f) : Color.white);
            }
        }

        SetButton(addObj, addBg, addText, Model.CanAdd, item == ItemAdd, CoopLoc.T("+ AÑADIR JUGADOR", "+ ADD PLAYER", pt: "+ ADICIONAR JOGADOR", fr: "+ AJOUTER JOUEUR", de: "+ SPIELER HINZUFÜGEN", it: "+ AGGIUNGI GIOCATORE"), new Color(0.12f, 0.25f, 0.16f, 0.95f));
        SetButton(removeObj, removeBg, removeText, Model.CanRemove, item == ItemRemove, CoopLoc.T("- QUITAR ÚLTIMO JUGADOR", "- REMOVE LAST PLAYER", pt: "- REMOVER ÚLTIMO JOGADOR", fr: "- RETIRER DERNIER JOUEUR", de: "- LETZTEN SPIELER ENTFERNEN", it: "- RIMUOVI ULTIMO GIOCATORE"), new Color(0.30f, 0.12f, 0.10f, 0.95f));
        string dmgLabel = CoopLoc.T("Números de daño: ", "Damage numbers: ") + (CoopGameConfig.ShowDamageNumbers ? CoopLoc.T("SÍ", "ON") : CoopLoc.T("NO", "OFF"));
        Color dmgBgColor = CoopGameConfig.ShowDamageNumbers ? new Color(0.12f, 0.22f, 0.16f, 0.95f) : new Color(0.24f, 0.13f, 0.12f, 0.95f);
        SetButton(dmgNumsObj, dmgNumsBg, dmgNumsText, true, item == ItemDamageNums, dmgLabel, dmgBgColor);
        string barLabel = CoopLoc.T("Barras de estado: ", "Status bars: ") + (CoopGameConfig.ShowElementalStatusBars ? CoopLoc.T("SÍ", "ON") : CoopLoc.T("NO", "OFF"));
        Color barBgColor = CoopGameConfig.ShowElementalStatusBars ? new Color(0.12f, 0.22f, 0.16f, 0.95f) : new Color(0.24f, 0.13f, 0.12f, 0.95f);
        SetButton(statusBarsObj, statusBarsBg, statusBarsText, true, item == ItemStatusBars, barLabel, barBgColor);
        SetButton(startObj, startBg, startText, true, item == ItemStart, request.StartLabel, new Color(0.12f, 0.28f, 0.16f, 0.95f));
        SetButton(backObj, backBg, backText, true, item == ItemBack, request.BackLabel, new Color(0.25f, 0.12f, 0.10f, 0.95f));
        f9TipText.text = CoopLoc.T(
            "En partida: pulsa [F9] para activar o rotar el teclado entre jugadores (o cambia el control en el menú de pausa).",
            "In match: press [F9] to activate or rotate keyboard control (or switch device in the pause menu).");
        legendText.text = CoopLoc.T(
            "[Arriba/Abajo] Seleccionar   |   [Izq/Der / Enter / A] Cambiar control   |   [Esc / B] Atrás",
            "[Up/Down] Select   |   [Left/Right / Enter / A] Change input   |   [Esc / B] Back",
            pt: "[Cima/Baixo] Selecionar   |   [Esq/Dir / Enter / A] Alterar controle   |   [Esc / B] Voltar",
            fr: "[Haut/Bas] Sélectionner   |   [Gauche/Droite / Entrée / A] Changer   |   [Échap / B] Retour",
            de: "[Hoch/Runter] Auswählen   |   [Links/Rechts / Enter / A] Ändern   |   [Esc / B] Zurück",
            it: "[Su/Giù] Seleziona   |   [Sinistra/Destra / Invio / A] Cambia   |   [Esc / B] Indietro");
        RefreshStatus();
    }

    private static void SetButton(GameObject obj, Image bg, Text text, bool visible, bool selected, string label, Color baseColor)
    {
        obj.SetActive(visible);
        if (!visible) return;
        text.text = label;
        text.color = selected ? Color.yellow : Color.white;
        bg.color = selected ? new Color(Mathf.Min(1f, baseColor.r + 0.12f), Mathf.Min(1f, baseColor.g + 0.12f), Mathf.Min(1f, baseColor.b + 0.12f), 1f) : baseColor;
    }

    private static void Sfx(string ev)
    {
        Core.Audio?.PlayOneShot(ev);
    }
}
