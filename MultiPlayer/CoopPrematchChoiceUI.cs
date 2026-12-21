using System;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Modal shown when the host starts an existing save slot. Offers two options:
/// continue straight away with the saved configuration (players, controls and saved gamepad bindings), or edit the players
/// first (the player list of <see cref="CoopMatchConfigUI"/>). Back/Esc closes the modal and returns to the save slot screen.
/// </summary>
public class CoopPrematchChoiceUI : MonoBehaviour
{
    private enum Option
    {
        Continue = 0,
        Edit = 1,
    }

    private static CoopPrematchChoiceUI _instance;

    /// <summary>True while the modal or its player editing pages are on screen.</summary>
    public static bool IsOpen { get; private set; }

    private readonly CoopMenuNav nav = new CoopMenuNav();
    private GameObject rootCanvasObj;
    private GameObject dialogObj;
    private Text titleText, descText, f9AdviceText, hintText;
    private Text[] optionTexts;
    private Outline[] optionOutlines;

    private int selected;
    private float inputCooldown;
    private Action onContinue;
    private Action onEdit;
    private Action onCancel;
    private Font gameFont;

    private static GameObject CreateUiElement(string name, Transform parent)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go;
    }

    /// <summary>
    /// Opens the choice for an existing save slot. <paramref name="onContinue"/> runs when the host keeps the saved
    /// configuration, <paramref name="onEdit"/> when it wants to edit the players first (the modal is already closed then);
    /// <paramref name="onCancel"/> when the modal is closed with Back/Esc.
    /// </summary>
    public static void Show(Action onContinue, Action onEdit, Action onCancel)
    {
        if (_instance == null)
        {
            GameObject go = new GameObject("CoopPrematchChoiceUI", typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<CoopPrematchChoiceUI>();
            _instance.BuildInterface();
        }
        _instance.Open(onContinue, onEdit, onCancel);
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

        rootCanvasObj = CreateUiElement("CoopPrematchChoiceCanvas", transform);
        Canvas canvas = rootCanvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32600;

        CanvasScaler scaler = rootCanvasObj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        rootCanvasObj.AddComponent<GraphicRaycaster>();

        GameObject overlay = CreateUiElement("Overlay", rootCanvasObj.transform);
        RectTransform oRt = overlay.GetComponent<RectTransform>();
        oRt.anchorMin = Vector2.zero;
        oRt.anchorMax = Vector2.one;
        oRt.sizeDelta = Vector2.zero;
        overlay.AddComponent<Image>().color = new Color(0.02f, 0.02f, 0.03f, 0.88f);

        dialogObj = CreateUiElement("Dialog", overlay.transform);
        RectTransform dRt = dialogObj.GetComponent<RectTransform>();
        dRt.anchorMin = new Vector2(0.5f, 0.5f);
        dRt.anchorMax = new Vector2(0.5f, 0.5f);
        dRt.pivot = new Vector2(0.5f, 0.5f);
        dRt.sizeDelta = new Vector2(680f, 380f);
        dialogObj.AddComponent<Image>().color = new Color(0.08f, 0.08f, 0.11f, 0.98f);
        Outline dOut = dialogObj.AddComponent<Outline>();
        dOut.effectColor = new Color(0.85f, 0.65f, 0.20f, 0.9f);
        dOut.effectDistance = new Vector2(2.5f, -2.5f);

        titleText = AddText(dialogObj.transform, "Title", new Vector2(0f, 145f), new Vector2(620f, 35f), 20, new Color(1f, 0.85f, 0.40f, 1f));
        descText = AddText(dialogObj.transform, "Description", new Vector2(0f, 88f), new Vector2(620f, 48f), 15, new Color(0.85f, 0.85f, 0.85f, 1f));

        optionTexts = new Text[2];
        optionOutlines = new Outline[2];
        for (int i = 0; i < 2; i++)
        {
            GameObject btn = CreateUiElement("OptionButton_" + i, dialogObj.transform);
            RectTransform bRt = btn.GetComponent<RectTransform>();
            bRt.anchoredPosition = new Vector2(0f, 18f - i * 62f);
            bRt.sizeDelta = new Vector2(560f, 50f);
            btn.AddComponent<Image>().color = new Color(0.12f, 0.20f, 0.26f, 0.95f);
            optionOutlines[i] = btn.AddComponent<Outline>();
            optionOutlines[i].effectColor = new Color(0.40f, 0.70f, 0.90f, 0.6f);

            Text label = AddText(btn.transform, "Text", Vector2.zero, new Vector2(540f, 40f), 16, Color.white);
            optionTexts[i] = label;
        }

        f9AdviceText = AddText(dialogObj.transform, "F9Advice", new Vector2(0f, -112f), new Vector2(620f, 36f), 13, new Color(0.95f, 0.85f, 0.50f, 1f));
        hintText = AddText(dialogObj.transform, "Hint", new Vector2(0f, -155f), new Vector2(620f, 25f), 13, new Color(0.65f, 0.65f, 0.70f, 1f));

        rootCanvasObj.SetActive(false);
    }

    private Text AddText(Transform parent, string name, Vector2 pos, Vector2 size, int fontSize, Color color)
    {
        GameObject obj = CreateUiElement(name, parent);
        RectTransform rt = obj.GetComponent<RectTransform>();
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        Text text = obj.AddComponent<Text>();
        text.font = gameFont;
        text.fontSize = fontSize;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = color;
        return text;
    }

    private void Open(Action continueCallback, Action editCallback, Action cancelCallback)
    {
        BuildInterface();
        onContinue = continueCallback;
        onEdit = editCallback;
        onCancel = cancelCallback;
        selected = 0;
        inputCooldown = 0.25f;
        IsOpen = true;

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        titleText.text = CoopLoc.T("PARTIDA GUARDADA", "SAVED MATCH", pt: "JOGO SALVO", fr: "PARTIE SAUVEGARDÉE", de: "GESPEICHERTES SPIEL", it: "PARTITA SALVATA");
        descText.text = CoopLoc.T(
            "¿Quieres continuar con los jugadores guardados o editarlos antes de jugar?",
            "Do you want to continue with the saved players or edit them before playing?",
            pt: "Deseja continuar com os jogadores salvos ou editá-los antes de jogar?",
            fr: "Voulez-vous continuer avec les joueurs enregistrés ou les modifier avant de jouer ?",
            de: "Möchtest du mit den gespeicherten Spielern fortfahren oder sie vor dem Spiel bearbeiten?",
            it: "Vuoi continuare con i giocatori salvati o modificarli prima di giocare?");
        optionTexts[0].text = CoopLoc.T("CONTINUAR CON LA CONFIGURACIÓN GUARDADA", "CONTINUE WITH SAVED SETUP", pt: "CONTINUAR COM A CONFIGURAÇÃO SALVA", fr: "CONTINUER AVEC LA CONFIGURATION", de: "MIT GESPEICHERTER KONFIGURATION FORTFAHREN", it: "CONTINUA CON LA CONFIGURAZIONE SALVATA");
        optionTexts[1].text = CoopLoc.T("EDITAR JUGADORES", "EDIT PLAYERS", pt: "EDITAR JOGADORES", fr: "MODIFIER LES JOUEURS", de: "SPIELER BEARBEITEN", it: "MODIFICA GIOCATORI");
        f9AdviceText.text = CoopLoc.T(
            "Consejo: en partida, pulsa [F9] para activar o rotar el teclado entre jugadores.",
            "Tip: in match, press [F9] to activate or rotate keyboard control between players.");
        hintText.text = CoopLoc.T("ENTER: elegir   ESC: volver a las ranuras", "ENTER: select   ESC: back to save slots", pt: "ENTER: escolher   ESC: voltar aos slots", fr: "ENTRÉE : choisir   ÉCHAP : retour", de: "ENTER: auswählen   ESC: zurück", it: "INVIO: scegli   ESC: torna agli slot");

        CoopGameSetupUI.ApplyGameFont(rootCanvasObj);
        rootCanvasObj.SetActive(true);
        CoopUiFontScaler.NotifyMenuShown();
        UpdateVisuals();
        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
    }

    private void Close()
    {
        IsOpen = false;
        if (rootCanvasObj != null) rootCanvasObj.SetActive(false);
        // Hand the vanilla menu navigation back (it is switched off while this modal is open)
        if (UnityEngine.EventSystems.EventSystem.current != null)
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = true;
    }

    private void Update()
    {
        if (!IsOpen) return;

        UnityEngine.EventSystems.EventSystem es = UnityEngine.EventSystems.EventSystem.current;
        if (es != null)
        {
            es.sendNavigationEvents = false;
            if (es.currentSelectedGameObject != null && rootCanvasObj != null &&
                !es.currentSelectedGameObject.transform.IsChildOf(rootCanvasObj.transform))
            {
                es.SetSelectedGameObject(null);
            }
        }

        if (inputCooldown > 0f)
        {
            inputCooldown -= Time.unscaledDeltaTime;
            return;
        }

        nav.Read();
        if (nav.Up || nav.Down || nav.Left || nav.Right)
        {
            selected = 1 - selected;
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
            UpdateVisuals();
        }

        if (nav.Cancel)
        {
            Close();
            onCancel?.Invoke();
            return;
        }

        if (nav.Confirm)
        {
            Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ButtonPress");
            if ((Option)selected == Option.Continue)
            {
                Close();
                onContinue?.Invoke();
            }
            else
            {
                Close();
                onEdit?.Invoke();
            }
        }
    }

    private void UpdateVisuals()
    {
        for (int i = 0; i < optionTexts.Length; i++)
        {
            bool isSel = i == selected;
            optionOutlines[i].effectColor = isSel ? Color.yellow : new Color(0.40f, 0.70f, 0.90f, 0.6f);
            optionTexts[i].color = isSel ? Color.yellow : Color.white;
        }
    }
}
