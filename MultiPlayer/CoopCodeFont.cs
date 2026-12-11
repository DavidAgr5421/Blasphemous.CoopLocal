using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Clean sans-serif font for room codes: the game's pixel font makes some letters hard to tell apart.
/// Uses Inter when installed, otherwise the closest system font (Segoe UI on Windows, then common Linux fonts).
/// </summary>
internal static class CoopCodeFont
{
    /// <summary>Marks the start / end of a code span inside a string shown through <see cref="CoopCodeLine"/>.</summary>
    internal const char Open = '\u0001', Close = '\u0002';

    private static readonly string[] Candidates = { "Inter", "Inter Display", "Segoe UI", "Arial", "Liberation Sans", "DejaVu Sans" };
    private static Font _font;

    internal static Font Font
    {
        get
        {
            if (_font == null)
            {
                try { _font = Font.CreateDynamicFontFromOSFont(Candidates, 32); }
                catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopCodeFont.Font"); }
                if (_font == null) _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            return _font;
        }
    }

    internal static bool IsCodeFont(Font f) { return f != null && _font != null && f == _font; }

    /// <summary>Wraps <paramref name="code"/> so <see cref="CoopCodeLine"/> draws it with the code font.</summary>
    internal static string Mark(string code) { return Open + (code ?? "") + Close; }
}

/// <summary>
/// Shows a line of menu text where only the marked spans (<see cref="CoopCodeFont.Mark"/>) use the code font. uGUI rich
/// text has no font tag, so the line is split into three child Texts (before / code / after) laid out over the host
/// Text's rect, honouring its alignment, colour and (already scaled) font size. Lines without a marker use the host as-is.
/// </summary>
internal sealed class CoopCodeLine : MonoBehaviour
{
    private static readonly HashSet<Text> parts = new HashSet<Text>();

    private Text host;
    private Text pre, code, post;
    private bool split;

    /// <summary>The menu font scaler must skip the parts: they copy the host's size, which is already scaled.</summary>
    internal static bool IsPart(Text t) { return t != null && parts.Contains(t); }

    /// <summary>Sets <paramref name="t"/>'s text; spans marked with <see cref="CoopCodeFont.Mark"/> use the code font.</summary>
    internal static void SetText(Text t, string s)
    {
        if (t == null) return;
        s = s ?? "";
        CoopCodeLine line = t.GetComponent<CoopCodeLine>();
        if (line == null)
        {
            if (s.IndexOf(CoopCodeFont.Open) < 0) { if (t.text != s) t.text = s; return; }
            line = t.gameObject.AddComponent<CoopCodeLine>();
            line.host = t;
        }
        line.Set(s);
    }

    private void Set(string s)
    {
        int a = s.IndexOf(CoopCodeFont.Open);
        if (a < 0)
        {
            split = false;
            if (host.text != s) host.text = s;
            ShowParts(false);
            return;
        }
        int b = s.IndexOf(CoopCodeFont.Close, a + 1);
        if (b < 0) b = s.Length;

        EnsureParts();
        split = true;
        if (host.text.Length > 0) host.text = "";
        pre.text = s.Substring(0, a);
        code.text = s.Substring(a + 1, b - a - 1);
        // Only the first span is drawn with the code font; strip any further markers
        post.text = b < s.Length ? s.Substring(b + 1).Replace(CoopCodeFont.Open.ToString(), "").Replace(CoopCodeFont.Close.ToString(), "") : "";
        ShowParts(true);
        Layout();
    }

    private void EnsureParts()
    {
        if (pre != null) return;
        pre = MakePart("CodeLine_Pre");
        code = MakePart("CodeLine_Code");
        post = MakePart("CodeLine_Post");
    }

    private Text MakePart(string name)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(host.transform, false);
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0f, 0.5f);
        Text t = go.AddComponent<Text>();
        t.alignment = TextAnchor.MiddleLeft;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        parts.Add(t);
        return t;
    }

    private void ShowParts(bool on)
    {
        if (pre == null) return;
        if (pre.gameObject.activeSelf != on) pre.gameObject.SetActive(on);
        if (code.gameObject.activeSelf != on) code.gameObject.SetActive(on);
        if (post.gameObject.activeSelf != on) post.gameObject.SetActive(on);
    }

    private void LateUpdate()
    {
        if (split) Layout();
    }

    private void Layout()
    {
        if (host == null || pre == null) return;
        Font codeFont = CoopCodeFont.Font;
        CopyStyle(pre, host.font);
        CopyStyle(code, codeFont);
        CopyStyle(post, host.font);

        float wPre = pre.text.Length > 0 ? pre.preferredWidth : 0f;
        float wCode = code.text.Length > 0 ? code.preferredWidth : 0f;
        float wPost = post.text.Length > 0 ? post.preferredWidth : 0f;
        float total = wPre + wCode + wPost;
        float hostW = host.rectTransform.rect.width;
        float hostH = host.rectTransform.rect.height;

        float x;
        switch (host.alignment)
        {
            case TextAnchor.UpperLeft: case TextAnchor.MiddleLeft: case TextAnchor.LowerLeft: x = -hostW * 0.5f; break;
            case TextAnchor.UpperRight: case TextAnchor.MiddleRight: case TextAnchor.LowerRight: x = hostW * 0.5f - total; break;
            default: x = -total * 0.5f; break;
        }
        // The parts are anchored to the centre of the host rect, so x is relative to that centre
        Place(pre, x, wPre, hostH);
        Place(code, x + wPre, wCode, hostH);
        Place(post, x + wPre + wCode, wPost, hostH);
    }

    private void CopyStyle(Text t, Font f)
    {
        if (t.font != f) t.font = f;
        if (t.fontSize != host.fontSize) t.fontSize = host.fontSize;
        if (t.color != host.color) t.color = host.color;
        if (t.fontStyle != host.fontStyle) t.fontStyle = host.fontStyle;
        if (t.supportRichText != host.supportRichText) t.supportRichText = host.supportRichText;
    }

    private static void Place(Text t, float x, float w, float h)
    {
        RectTransform rt = t.rectTransform;
        Vector2 pos = new Vector2(x, 0f);
        if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
        Vector2 size = new Vector2(w + 2f, h);
        if (rt.sizeDelta != size) rt.sizeDelta = size;
    }

    private void OnDestroy()
    {
        parts.Remove(pre);
        parts.Remove(code);
        parts.Remove(post);
    }
}
