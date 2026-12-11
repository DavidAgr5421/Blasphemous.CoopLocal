using Framework.Managers;

namespace Blasphemous.CoopLocal;

/// <summary>
/// "Is a match being played right now" check for the mod's in-match menus (Tab / Esc lobby menu): false on the main
/// menu, the save-slot screen, while a level is loading and during cinematics. Public game API only.
/// </summary>
internal static class CoopGameplayState
{
    internal static bool IsInMatch()
    {
        try
        {
            if (Core.Logic == null || Core.Logic.Penitent == null) return false;
            if (Core.Logic.IsMenuScene() || Core.Logic.IsAttrackScene()) return false;
            if (Core.GameModeManager != null && Core.GameModeManager.IsCurrentMode(GameModeManager.GAME_MODES.MENU)) return false;
            if (Core.LevelManager == null || Core.LevelManager.InsideChangeLevel) return false;
            var level = Core.LevelManager.currentLevel;
            if (level == null) return false;
            string name = level.LevelName ?? "";
            if (name.Length == 0 || name.StartsWith("MainMenu", System.StringComparison.OrdinalIgnoreCase)) return false;
            if (Core.UI != null && Core.UI.Cinematic != null && Core.UI.Cinematic.InCinematicMode) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when the main menu / save-slot scene is loaded (the in-match menus must close).</summary>
    internal static bool IsOnMainMenu()
    {
        try { return Core.Logic != null && Core.Logic.IsMenuScene(); }
        catch { return false; }
    }
}
