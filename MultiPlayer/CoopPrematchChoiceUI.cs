using System;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Modal shown when the host starts an existing save slot. Offers two options:
/// continue with the saved configuration, or edit the local players first (every local player in use, online slots excluded)
/// and then continue. Back/Esc closes the modal and returns to the save slot screen.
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
    private Text[] optionTexts;
    private Outline[] optionOutlines;
    private CoopPlayerCustomizeScreen customizeScreen;

    private int slotIndex;
    private int selected;
    private float inputCooldown;
    private Action onContinue;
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
    /// configuration or finishes editing; <paramref name="onCancel"/> when the modal is closed with Back/Esc.
    /// </summary>
    public static void Show(int slotIndex, Action onContinue, Action onCancel)
    {
        if (_instance == null)
        {
            GameObject go = new GameObject("CoopPrematchChoiceUI", typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<CoopPrematchChoiceUI>();
            _instance.BuildInterface();
        }
        _instance.Open(slotIndex, onContinue, onCancel);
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
        dRt.sizeDelta = new Vector2(650f, 330f);
        dialogObj.AddComponent<Image>().color = new Color(0.08f, 0.08f, 0.11f, 0.98f);
        Outline dOut = dialogObj.AddComponent<Outline>();
        dOut.effectColor = new Color(0.85f, 0.65f, 0.20f, 0.9f);
        dOut.effectDistance = new Vector2(2.5f, -2.5f);

        Text title = AddText(dialogObj.transform, "Title", new Vector2(0f, 120f), new Vector2(600f, 35f), 20, new Color(1f, 0.85f, 0.40f, 1f));
        title.text = "PARTIDA GUARDADA";

        Text desc = AddText(dialogObj.transform, "Description", new Vector2(0f, 60f), new Vector2(580f, 50f), 15, new Color(0.85f, 0.85f, 0.85f, 1f));
        desc.text = "¿Quieres continuar con los jugadores guardados o editarlos antes de jugar?";

        optionTexts = new Text[2];
        optionOutlines = new Outline[2];
        string[] labels = { "CONTINUAR CON LA CONFIGURACIÓN GUARDADA", "EDITAR JUGADORES" };
        for (int i = 0; i < labels.Length; i++)
        {
            GameObject btn = CreateUiElement("OptionButton_" + i, dialogObj.transform);
            RectTransform bRt = btn.GetComponent<RectTransform>();
            bRt.anchoredPosition = new Vector2(0f, -10f - i * 62f);
            bRt.sizeDelta = new Vector2(540f, 50f);
            btn.AddComponent<Image>().color = new Color(0.12f, 0.20f, 0.26f, 0.95f);
            optionOutlines[i] = btn.AddComponent<Outline>();
            optionOutlines[i].effectColor = new Color(0.40f, 0.70f, 0.90f, 0.6f);

            Text label = AddText(btn.transform, "Text", Vector2.zero, new Vector2(520f, 40f), 16, Color.white);
            label.text = labels[i];
            optionTexts[i] = label;
        }

        Text hint = AddText(dialogObj.transform, "Hint", new Vector2(0f, -135f), new Vector2(580f, 25f), 13, new Color(0.65f, 0.65f, 0.70f, 1f));
        hint.text = "ENTER: elegir   ESC: volver a las ranuras";

        customizeScreen = new CoopPlayerCustomizeScreen(rootCanvasObj.transform, gameFont);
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

    private void Open(int slot, Action continueCallback, Action cancelCallback)
    {
        BuildInterface();
        slotIndex = slot;
        onContinue = continueCallback;
        onCancel = cancelCallback;
        selected = 0;
        inputCooldown = 0.25f;
        IsOpen = true;

        if (UnityEngine.EventSystems.EventSystem.current != null)
        {
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        CoopGameSetupUI.ApplyGameFont(rootCanvasObj);
        rootCanvasObj.SetActive(true);
        CoopUiFontScaler.NotifyMenuShown();
        UpdateVisuals();
        Framework.Managers.Core.Audio?.PlayOneShot("event:/SFX/UI/ChangeTab");
    }

    private void Close()
    {
        IsOpen = false;
        if (customizeScreen != null) customizeScreen.Hide();
        if (rootCanvasObj != null) rootCanvasObj.SetActive(false);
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

        // Editing pages receive all input while they are visible
        if (customizeScreen != null && customizeScreen.IsVisible)
        {
            customizeScreen.Update();
            return;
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
                StartEditing();
            }
        }
    }

    /// <summary>Opens the shared player pages over every local player in use; the values are saved before continuing.</summary>
    private void StartEditing()
    {
        int[] localSlots = CoopLocalSlotCustomizer.LocalSlots(CoopGameConfig.PlayerCount);
        if (localSlots.Length == 0)
        {
            Close();
            onContinue?.Invoke();
            return;
        }

        if (dialogObj != null) dialogObj.SetActive(false);
        bool opened = CoopLocalSlotCustomizer.Open(customizeScreen, CoopCustomizeMode.HostMatchConfig, localSlots,
            CoopGameConfig.PlayerCount, 0, OnEditingDone, OnEditingBack);
        if (!opened)
        {
            OnEditingBack();
            return;
        }
        nav.Reset();
    }

    private void OnEditingDone()
    {
        // Store the edited players in the save so the match config (which reloads the slot) keeps them
        var slotData = CoopSaveManager.GetSlotData(slotIndex);
        CoopSaveManager.SyncConfigFromGame(slotData);
        CoopSaveManager.SaveSlot(slotIndex);

        if (customizeScreen != null) customizeScreen.Hide();
        if (dialogObj != null) dialogObj.SetActive(true);
        Close();
        onContinue?.Invoke();
    }

    private void OnEditingBack()
    {
        if (customizeScreen != null) customizeScreen.Hide();
        if (dialogObj != null) dialogObj.SetActive(true);
        inputCooldown = 0.25f;
        nav.Reset();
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
