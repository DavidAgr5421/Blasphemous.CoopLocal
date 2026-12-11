using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using Blasphemous.CoopLocal.MultiPlayer;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using Version = System.Version;

namespace Blasphemous.CoopLocal;

/// <summary>
/// Comprobación de actualizaciones al abrir el juego. Consulta las Releases de GitHub y se queda con la versión estable
/// más alta (se ignoran borradores, pre-releases y etiquetas con sufijo como "v1.0.2-test"). Si es mayor que la
/// instalada, muestra un diálogo con el estilo de los menús del mod (Actualizar / Más tarde / No avisar de esta versión).
/// Al aceptar descarga el paquete y deja un script que lo instala cuando el juego se cierre (no se puede sustituir el
/// DLL mientras está en uso). Se desactiva con <c>AutoUpdate = false</c> en CoopLocal.cfg. Sin red: no hace nada.
/// </summary>
internal sealed class CoopUpdater : MonoBehaviour
{
    private const string ReleasesUrl = "https://api.github.com/repos/DavidAgr5421/Blasphemous.CoopLocal/releases?per_page=30";
    private const float StartDelay = 4f;

    private enum State { Idle, Checking, Available, Downloading, Notice }

    private static CoopUpdater _instance;
    private State state = State.Idle;
    private string newVersion = "";
    private string assetUrl = "";
    private string noticeText = "";

    /// <summary>The update dialog is on screen (blocks the vanilla menus like the other coop modals).</summary>
    internal static bool IsOpen { get { return _instance != null && _instance.root != null && _instance.root.activeSelf; } }

    internal static void EnsureCreated()
    {
        if (_instance != null) return;
        var go = new GameObject("CoopUpdater");
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<CoopUpdater>();
    }

    private void Start()
    {
        if (CoopSettings.AutoUpdate) StartCoroutine(CheckRoutine());
    }

    // ------------------------------------------------------------------ comprobación
    private IEnumerator CheckRoutine()
    {
        yield return new WaitForSeconds(StartDelay);
        state = State.Checking;
        UnityWebRequest req = UnityWebRequest.Get(ReleasesUrl);
        req.SetRequestHeader("Accept", "application/vnd.github+json");
        req.SetRequestHeader("User-Agent", "CoopLocal-Updater");
        req.timeout = 15;
        yield return req.SendWebRequest();

        if (req.isNetworkError || req.isHttpError)
        {
            Log("Sin comprobar actualización: " + req.error);
            state = State.Idle;
            req.Dispose();
            yield break;
        }

        try
        {
            Version local;
            if (!TryParseStableVersion(ModInfo.MOD_VERSION, out local))
            {
                Log("Versión instalada no reconocida: " + ModInfo.MOD_VERSION);
                state = State.Idle;
            }
            else
            {
                Version best = null;
                string bestAsset = "";
                foreach (JToken rel in JArray.Parse(req.downloadHandler.text))
                {
                    // Solo releases publicadas y estables: los tests / pre-releases nunca se ofrecen
                    if ((bool?)rel["draft"] == true || (bool?)rel["prerelease"] == true) continue;
                    Version v;
                    if (!TryParseStableVersion((string)rel["tag_name"], out v)) continue;
                    if (best != null && v <= best) continue;
                    string url = FindPackageAsset(rel["assets"] as JArray);
                    if (url.Length == 0) continue;
                    best = v;
                    bestAsset = url;
                }

                if (best != null && best > local)
                {
                    newVersion = best.ToString();
                    assetUrl = bestAsset;
                    state = ReadSkipped() != newVersion ? State.Available : State.Idle;
                }
                else state = State.Idle;
                Log("Versión instalada " + ModInfo.MOD_VERSION + ", última estable " + (best != null ? best.ToString() : "ninguna") + " -> " + state);
            }
        }
        catch (Exception e)
        {
            Log("Respuesta de actualización no válida: " + e.Message);
            state = State.Idle;
        }
        req.Dispose();
    }

    private static string FindPackageAsset(JArray assets)
    {
        if (assets == null) return "";
        foreach (JToken a in assets)
        {
            string name = (string)a["name"] ?? "";
            if (name.StartsWith("BlasphemousCoopLocal-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return (string)a["browser_download_url"] ?? "";
        }
        return "";
    }

    /// <summary>"v1.2.3" / "1.2.3" only: any suffix ("-test", "-diag.1", "+build") or a "test" tag is not a stable release.</summary>
    private static bool TryParseStableVersion(string text, out Version v)
    {
        v = null;
        if (string.IsNullOrEmpty(text)) return false;
        text = text.Trim();
        if (text.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0) return false;
        if (text.StartsWith("v") || text.StartsWith("V")) text = text.Substring(1);
        if (text.IndexOfAny(new[] { '-', '+' }) >= 0) return false;
        try { v = new Version(text); return true; }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ descarga e instalación diferida
    private IEnumerator DownloadRoutine()
    {
        state = State.Downloading;
        string dir = Path.Combine(GameDir(), Path.Combine("Modding", "CoopLocal_update"));
        string zip = Path.Combine(dir, "update.zip");
        UnityWebRequest req = UnityWebRequest.Get(assetUrl);
        req.SetRequestHeader("User-Agent", "CoopLocal-Updater");
        req.timeout = 120;
        yield return req.SendWebRequest();

        if (req.isNetworkError || req.isHttpError || req.downloadHandler.data == null || req.downloadHandler.data.Length < 1024)
        {
            Notice("No se pudo descargar la actualización.\n" + req.error);
            req.Dispose();
            yield break;
        }

        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(zip, req.downloadHandler.data);
            LaunchApplyScript(dir, zip);
            Notice("Versión " + newVersion + " descargada.\nSe instalará automáticamente al cerrar el juego.");
        }
        catch (Exception e)
        {
            Notice("No se pudo preparar la actualización.\n" + e.Message);
        }
        req.Dispose();
    }

    private static string GameDir()
    {
        string b = AppDomain.CurrentDomain.BaseDirectory;
        return string.IsNullOrEmpty(b) ? Directory.GetCurrentDirectory() : b;
    }

    /// <summary>Script que espera a que el juego termine y entonces copia el contenido de "payload" sobre Modding/.</summary>
    private static void LaunchApplyScript(string dir, string zip)
    {
        int pid = Process.GetCurrentProcess().Id;
        string modding = Path.Combine(GameDir(), "Modding");
        bool windows = Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor;
        ProcessStartInfo psi;
        if (windows)
        {
            string ps1 = Path.Combine(dir, "apply.ps1");
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("try { Wait-Process -Id " + pid + " -ErrorAction SilentlyContinue } catch {}");
            sb.AppendLine("Start-Sleep -Seconds 2");
            sb.AppendLine("$tmp = Join-Path '" + Esc(dir) + "' 'extract'");
            sb.AppendLine("if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }");
            sb.AppendLine("Expand-Archive -LiteralPath '" + Esc(zip) + "' -DestinationPath $tmp -Force");
            sb.AppendLine("Copy-Item (Join-Path $tmp 'payload\\*') '" + Esc(modding) + "' -Recurse -Force");
            sb.AppendLine("Remove-Item $tmp -Recurse -Force; Remove-Item '" + Esc(zip) + "' -Force");
            File.WriteAllText(ps1, sb.ToString(), new UTF8Encoding(true));
            psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps1 + "\"");
        }
        else
        {
            string sh = Path.Combine(dir, "apply.sh");
            var sb = new StringBuilder();
            sb.Append("#!/bin/sh\n");
            sb.Append("while kill -0 " + pid + " 2>/dev/null; do sleep 1; done\nsleep 2\n");
            sb.Append("rm -rf '" + dir + "/extract' && mkdir -p '" + dir + "/extract' && unzip -oq '" + zip + "' -d '" + dir + "/extract' && ");
            sb.Append("cp -rf '" + dir + "/extract/payload/.' '" + modding + "/' && rm -rf '" + dir + "/extract' '" + zip + "'\n");
            File.WriteAllText(sh, sb.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
            psi = new ProcessStartInfo("/bin/sh", "\"" + sh + "\"");
        }
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        Process.Start(psi);
    }

    private static string Esc(string s) { return s.Replace("'", "''"); }

    // ------------------------------------------------------------------ diálogo (mismo estilo que los menús del mod)
    private const int BtnUpdate = 0, BtnLater = 1, BtnSkip = 2;
    private static readonly Color BodyColor = new Color(0.85f, 0.85f, 0.85f, 1f);

    private GameObject root;
    private Text titleText, bodyText, legendText;
    private readonly GameObject[] btnObjs = new GameObject[3];
    private readonly Image[] btnBgs = new Image[3];
    private readonly Text[] btnTexts = new Text[3];
    private readonly Color[] btnBase =
    {
        new Color(0.12f, 0.28f, 0.16f, 0.95f),
        new Color(0.16f, 0.16f, 0.20f, 0.95f),
        new Color(0.25f, 0.12f, 0.10f, 0.95f)
    };
    private int selected;
    private float cooldown;
    private readonly CoopMenuNav nav = new CoopMenuNav();

    private bool InGameplay()
    {
        try { return Framework.Managers.Core.Logic != null && Framework.Managers.Core.Logic.Penitent != null; }
        catch (Exception) { return false; }
    }

    private static bool OtherModalOpen()
    {
        return CoopGameSetupUI.IsOpen || CoopJoinLobbyUI.IsOpen || CoopMatchConfigUI.IsOpen || CoopPrematchChoiceUI.IsOpen;
    }

    private void Update()
    {
        bool want = (state == State.Available || state == State.Downloading || state == State.Notice)
                    && !InGameplay() && !OtherModalOpen();
        if (!want)
        {
            if (root != null && root.activeSelf) SetVisible(false);
            return;
        }
        if (root == null) Build();
        if (!root.activeSelf) { SetVisible(true); selected = BtnUpdate; cooldown = 0.35f; nav.Reset(); }

        // Keep the vanilla menu from reacting to the same keys while the dialog is up
        var es = UnityEngine.EventSystems.EventSystem.current;
        if (es != null) { es.sendNavigationEvents = false; if (es.currentSelectedGameObject != null) es.SetSelectedGameObject(null); }

        Refresh();
        if (cooldown > 0f) { cooldown -= Time.unscaledDeltaTime; return; }
        if (state == State.Downloading) return;

        nav.Read();
        if (state == State.Notice)
        {
            if (nav.Confirm || nav.Cancel) { Sfx("event:/SFX/UI/ChangeTab"); state = State.Idle; }
            return;
        }

        // Available
        if (nav.Cancel) { Sfx("event:/SFX/UI/ChangeTab"); state = State.Idle; return; }
        if (nav.Up || nav.Down)
        {
            selected = (selected + (nav.Up ? -1 : 1) + 3) % 3;
            Sfx("event:/SFX/UI/ChangeTab");
            return;
        }
        if (nav.Confirm)
        {
            Sfx("event:/SFX/UI/ButtonPress");
            if (selected == BtnUpdate) StartCoroutine(DownloadRoutine());
            else if (selected == BtnSkip) { WriteSkipped(newVersion); state = State.Idle; }
            else state = State.Idle;
        }
    }

    private void SetVisible(bool on)
    {
        root.SetActive(on);
        var es = UnityEngine.EventSystems.EventSystem.current;
        if (!on && es != null && !OtherModalOpen()) es.sendNavigationEvents = true;
        if (on) Sfx("event:/SFX/UI/ChangeTab");
    }

    private void Refresh()
    {
        string local = ModInfo.MOD_VERSION;
        switch (state)
        {
            case State.Available:
                titleText.text = "NUEVA VERSIÓN DISPONIBLE";
                bodyText.text = "Hay una nueva versión de CoopLocal: " + newVersion + "  (tienes la " + local + ").\n" +
                                "Se descargará ahora y se instalará al cerrar el juego.";
                legendText.text = "[Arriba/Abajo] Seleccionar   |   [Enter / A] Aceptar   |   [Esc / B] Más tarde";
                SetButton(BtnUpdate, true, "ACTUALIZAR");
                SetButton(BtnLater, true, "MÁS TARDE");
                SetButton(BtnSkip, true, "NO AVISAR DE ESTA VERSIÓN");
                break;
            case State.Downloading:
                titleText.text = "ACTUALIZANDO";
                bodyText.text = "Descargando la versión " + newVersion + "...";
                legendText.text = "";
                for (int i = 0; i < 3; i++) btnObjs[i].SetActive(false);
                break;
            default:
                titleText.text = "ACTUALIZACIÓN";
                bodyText.text = noticeText;
                legendText.text = "[Enter / A] Aceptar";
                selected = BtnLater;
                SetButton(BtnUpdate, false, "");
                SetButton(BtnLater, true, "ACEPTAR");
                SetButton(BtnSkip, false, "");
                break;
        }
    }

    private void SetButton(int i, bool visible, string label)
    {
        if (btnObjs[i].activeSelf != visible) btnObjs[i].SetActive(visible);
        if (!visible) return;
        bool sel = selected == i;
        Color b = btnBase[i];
        btnTexts[i].text = label;
        btnTexts[i].color = sel ? Color.yellow : Color.white;
        btnBgs[i].color = sel ? new Color(Mathf.Min(1f, b.r + 0.12f), Mathf.Min(1f, b.g + 0.12f), Mathf.Min(1f, b.b + 0.12f), 1f) : b;
    }

    private void Notice(string text)
    {
        noticeText = text;
        state = State.Notice;
        Log(text.Replace("\n", " "));
    }

    private static GameObject Ui(string name, Transform parent, Vector2 pos, Vector2 size)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return go;
    }

    private static Text AddText(Transform parent, string name, Vector2 pos, Vector2 size, Font font, int fontSize, Color color)
    {
        Text t = Ui(name, parent, pos, size).AddComponent<Text>();
        t.font = font;
        t.fontSize = fontSize;
        t.alignment = TextAnchor.MiddleCenter;
        t.color = color;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    private void Build()
    {
        Font font = CoopGameSetupUI.GetGameFont();

        root = new GameObject("CoopUpdateCanvas", typeof(RectTransform));
        root.transform.SetParent(transform, false);
        Canvas canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32600;
        CanvasScaler scaler = root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        root.AddComponent<GraphicRaycaster>();

        GameObject overlay = Ui("DarkOverlay", root.transform, Vector2.zero, Vector2.zero);
        RectTransform ort = overlay.GetComponent<RectTransform>();
        ort.anchorMin = Vector2.zero;
        ort.anchorMax = Vector2.one;
        Image oimg = overlay.AddComponent<Image>();
        oimg.color = new Color(0.03f, 0.03f, 0.04f, 0.85f);
        CoopUiStyle.StyleOverlay(oimg);

        GameObject panel = Ui("Panel", root.transform, Vector2.zero, new Vector2(900f, 470f));
        Image pimg = panel.AddComponent<Image>();
        pimg.color = new Color(0.08f, 0.08f, 0.10f, 0.98f);
        Outline pout = panel.AddComponent<Outline>();
        pout.effectColor = new Color(0.75f, 0.55f, 0.20f, 0.85f);
        pout.effectDistance = new Vector2(2.5f, -2.5f);
        CoopUiStyle.StylePanel(panel);

        titleText = AddText(panel.transform, "Title", new Vector2(0f, 190f), new Vector2(820f, 44f), font, 26, Color.white);
        CoopUiStyle.StyleTitle(titleText);
        CoopUiStyle.AddDivider(panel.transform, new Vector2(0f, 155f), 740f);
        bodyText = AddText(panel.transform, "Body", new Vector2(0f, 90f), new Vector2(800f, 90f), font, 18, BodyColor);

        for (int i = 0; i < 3; i++)
        {
            GameObject btn = Ui("Button_" + i, panel.transform, new Vector2(0f, 5f - i * 64f), new Vector2(520f, 52f));
            btnObjs[i] = btn;
            btnBgs[i] = btn.AddComponent<Image>();
            btnBgs[i].raycastTarget = false;
            CoopUiStyle.StyleCard(btn);
            btnTexts[i] = AddText(btn.transform, "Text", Vector2.zero, new Vector2(500f, 48f), font, 20, Color.white);
        }

        legendText = AddText(panel.transform, "Legend", new Vector2(0f, -200f), new Vector2(840f, 30f), font, 14, new Color(0.65f, 0.65f, 0.65f, 1f));
        root.SetActive(false);
    }

    private static void Sfx(string ev)
    {
        try { Framework.Managers.Core.Audio?.PlayOneShot(ev); }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopUpdater.cs:Sfx"); }
    }

    // ------------------------------------------------------------------ versión omitida
    private static string SkipFile()
    {
        return Path.Combine(Path.Combine(Application.persistentDataPath, "CoopLocalMod"), "update_skip.txt");
    }

    private static string ReadSkipped()
    {
        try { string f = SkipFile(); return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; }
        catch (Exception) { return ""; }
    }

    private static void WriteSkipped(string version)
    {
        try
        {
            string f = SkipFile();
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllText(f, version);
        }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopUpdater.cs:WriteSkipped"); }
    }

    private static void Log(string msg)
    {
        try { if (Main.CoopLocal != null) Blasphemous.ModdingAPI.ModLog.Info("[CoopUpdater] " + msg, Main.CoopLocal); }
        catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopUpdater.cs:Log"); }
    }
}
