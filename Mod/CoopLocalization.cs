using System;
using System.Globalization;
using Framework.Managers;

namespace Blasphemous.CoopLocal;

internal enum CoopLang
{
    En,
    Es,
    Pt,
    Fr,
    De,
    It,
    Ru,
    Ja,
    Ko,
    Zh
}

/// <summary>
/// Automatic game-language detection (ES, EN, PT, FR, DE, IT, RU, JA, KO, ZH) for mod UI strings.
/// Falls back to English when a specific translation is omitted.
/// </summary>
internal static class CoopLoc
{
    internal static CoopLang CurrentLanguage
    {
        get
        {
            string code = null;
            try
            {
                if (Core.Localization != null)
                    code = Core.Localization.GetCurrentLanguageCode();
            }
            catch (Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopLocalization.cs:CurrentLanguage"); }

            if (string.IsNullOrEmpty(code))
            {
                try { code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName; }
                catch (Exception) { code = "en"; }
            }

            return ParseCode(code);
        }
    }

    internal static bool IsSpanish => CurrentLanguage == CoopLang.Es;

    internal static CoopLang ParseCode(string code)
    {
        if (string.IsNullOrEmpty(code)) return CoopLang.En;
        string c = code.Trim().ToLowerInvariant();
        if (c.StartsWith("es")) return CoopLang.Es;
        if (c.StartsWith("pt")) return CoopLang.Pt;
        if (c.StartsWith("fr")) return CoopLang.Fr;
        if (c.StartsWith("de")) return CoopLang.De;
        if (c.StartsWith("it")) return CoopLang.It;
        if (c.StartsWith("ru")) return CoopLang.Ru;
        if (c.StartsWith("ja") || c.StartsWith("jp")) return CoopLang.Ja;
        if (c.StartsWith("ko")) return CoopLang.Ko;
        if (c.StartsWith("zh") || c.StartsWith("cn") || c.StartsWith("tw")) return CoopLang.Zh;
        return CoopLang.En;
    }

    internal static string T(string es, string en) => CurrentLanguage == CoopLang.Es ? es : en;

    internal static string T(
        string es,
        string en,
        string pt = null,
        string fr = null,
        string de = null,
        string it = null)
    {
        switch (CurrentLanguage)
        {
            case CoopLang.Es: return es;
            case CoopLang.Pt: return pt ?? en;
            case CoopLang.Fr: return fr ?? en;
            case CoopLang.De: return de ?? en;
            case CoopLang.It: return it ?? en;
            default: return en;
        }
    }
}
