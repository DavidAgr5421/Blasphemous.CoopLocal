using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Blasphemous.CoopLocal;

public enum CoopDeviceType
{
    Unassigned = 0,
    Keyboard = 1,
    Gamepad1 = 2,
    Gamepad2 = 3,
    Gamepad3 = 4,
    Gamepad4 = 5,
    RemoteSteam = 6,
}

[Serializable]
internal sealed class PlayerSlotConfig
{
    public int PlayerIndex;
    public string Name;
    public int ColorIndex;
    public CoopDeviceType Device;
    public string SkinId;
    public bool IsOnlineConnected = false;
    /// <summary>Gamepad bound in the match setup (see Player2Pad.JoystickKey); only meaningful while <see cref="Device"/> is a gamepad. Empty = automatic assignment.</summary>
    public string JoystickKey = "";

    public bool IsActiveInGame
    {
        get
        {
            if (PlayerIndex == 0) return true;
            if (Device == CoopDeviceType.RemoteSteam) return IsOnlineConnected;
            if (Device == CoopDeviceType.Unassigned) return false;
            return true;
        }
    }

    public PlayerSlotConfig(int index, string name, int colorIndex, CoopDeviceType device, string skinId = "")
    {
        PlayerIndex = index;
        Name = name;
        ColorIndex = colorIndex;
        Device = device;
        SkinId = skinId;
        IsOnlineConnected = false;
    }
}

/// <summary>
/// Configuración persistente del modo cooperativo (habilitado, cantidad de jugadores,
/// asignación de mandos/teclado, nombres, colores y skins cosméticas de cada jugador).
/// </summary>
internal static class CoopGameConfig
{
    public static bool IsCoopEnabled = true;
    public static int PlayerCount = 2; // 1 a 4
    public static bool EnableElementalUpgrades = true;
    public static bool ShowDamageNumbers = true;
    public static bool ShowElementalStatusBars = true;
    public static bool VerboseDebugLog = false;
    public static bool EnableRoomScaling = true; // debug, no persistido: desactiva el escalado por sala/zona (HP y daño enemigo)

    // Configuración visual del árbol elemental (posición y escala calibradas para 3 columnas: Veneno | Vanilla | Sangrado | Electricidad)
    public const float DefaultTreeOffsetX = -0.02349901f;
    public const float DefaultTreeOffsetY = -15.0f;
    public const float DefaultTreeScale = 0.9f;
    public const float DefaultSkillTextScale = 1.0f; // Escala del texto de descripciones ({ aumenta, } disminuye)
    public const float DefaultElementalBranchSpacing = 204.0f; // Distancia horizontal entre rama Veneno y Sangrado (calibrado)
    public const float DefaultElementalNodeVerticalSpacing = 84.0f; // Distancia vertical entre niveles I, II y III
    public const float DefaultElectricoColumnOffset = 32.0f; // Desplazamiento horizontal de la columna Electricidad a la derecha de Sangrado
    public const float DefaultMaldicionColumnOffset = 30.0f; // Desplazamiento horizontal de la columna Maldición a la izquierda de Veneno
    public const float DefaultDescPanelOffsetX = 6.0f; // Desplazamiento del panel de descripción del menú de habilidades (relativo a su posición base)
    public const float DefaultDescPanelOffsetY = 4.0f;
    public const float DefaultDescPanelScale = 0.96f;

    // Versión del layout del árbol. Si el cfg guardado tiene una versión menor, se restablecen los parámetros de árbol/descripción a los defaults actuales.
    public const int CurrentTreeLayoutVersion = 3;

    public static float TreeOffsetX = DefaultTreeOffsetX;
    public static float TreeOffsetY = DefaultTreeOffsetY;
    public static float TreeScale = DefaultTreeScale;
    public static float SkillTextScale = DefaultSkillTextScale;
    public static float ElementalBranchSpacing = DefaultElementalBranchSpacing;
    public static float ElementalNodeVerticalSpacing = DefaultElementalNodeVerticalSpacing;
    public static float ElectricoColumnOffset = DefaultElectricoColumnOffset;
    public static float MaldicionColumnOffset = DefaultMaldicionColumnOffset;
    public static float DescPanelOffsetX = DefaultDescPanelOffsetX;
    public static float DescPanelOffsetY = DefaultDescPanelOffsetY;
    public static float DescPanelScale = DefaultDescPanelScale;

    // Versión del layout leída del cfg (0 si no existe la clave). Se compara en Load().
    public static int TreeLayoutVersion = 0;
    // true tras una migración de versión: el Save() se difiere al primer uso del árbol (ver SwordElementalUpgrades.EnsureSkillTreeNodesInjected)
    // porque Load() corre en el constructor estático y Save() toca CoopSaveManager.CurrentSlot.
    public static bool TreeLayoutMigrationPending = false;

    public static readonly PlayerSlotConfig[] Slots = new PlayerSlotConfig[4]
    {
        new PlayerSlotConfig(0, "Pan-chan", 0, CoopDeviceType.Gamepad1, "PENITENT_DEFAULT"),
        new PlayerSlotConfig(1, "Baby",     1, CoopDeviceType.Keyboard, "PENITENT_ENDING_B"),
        new PlayerSlotConfig(2, "P3",       2, CoopDeviceType.Gamepad2, "PENITENT_ENDING_A"),
        new PlayerSlotConfig(3, "P4",       3, CoopDeviceType.Gamepad3, "PENITENT_OSSUARY"),
    };

    public struct PaletteEntry
    {
        public string Name;
        public Color32 Color;
        public Color32 Outline;

        public PaletteEntry(string name, Color32 color, Color32 outline)
        {
            Name = name;
            Color = color;
            Outline = outline;
        }
    }

    // Paleta de colores predefinida vibrante y contrastada
    public static readonly PaletteEntry[] Palette = new PaletteEntry[]
    {
        new PaletteEntry("Carmesí",  new Color32(235, 36, 10, 255),   new Color32(140, 14, 0, 190)),
        new PaletteEntry("Verde",    new Color32(55, 247, 70, 255),   new Color32(39, 94, 73, 190)),
        new PaletteEntry("Azul",     new Color32(65, 185, 255, 255),  new Color32(20, 60, 120, 190)),
        new PaletteEntry("Amarillo", new Color32(255, 215, 60, 255),  new Color32(120, 85, 15, 190)),
        new PaletteEntry("Púrpura",  new Color32(184, 77, 255, 255),  new Color32(90, 25, 140, 190)),
        new PaletteEntry("Naranja",  new Color32(255, 133, 38, 255),  new Color32(130, 55, 10, 190)),
        new PaletteEntry("Cian",     new Color32(0, 240, 255, 255),    new Color32(10, 95, 110, 190)),
        new PaletteEntry("Blanco",   new Color32(245, 245, 245, 255),  new Color32(60, 60, 60, 190)),
        new PaletteEntry("Rosa",     new Color32(255, 102, 178, 255),  new Color32(130, 30, 80, 190)),
    };

    public struct SkinDefinition
    {
        public string Id;
        public string Name;

        public SkinDefinition(string id, string name)
        {
            Id = id;
            Name = name;
        }
    }

    // Catálogo completo de skins oficiales de Blasphemous para selección en P2, P3 y P4
    public static readonly SkinDefinition[] AvailableSkins = new SkinDefinition[]
    {
        new SkinDefinition("PENITENT_DEFAULT",    "Original (Por Defecto)"),
        new SkinDefinition("PENITENT_ENDING_B",    "Verdadera Apostasía"),
        new SkinDefinition("PENITENT_ENDING_A",    "Ruta Inmisericorde"),
        new SkinDefinition("PENITENT_ENDING_C",    "Hijo del Milagro"),
        new SkinDefinition("PENITENT_OSSUARY",     "El Osario"),
        new SkinDefinition("PENITENT_BACKER",      "Aleación del Pecado (Mecenas)"),
        new SkinDefinition("PENITENT_DELUXE",      "Carga Dorada (Deluxe)"),
        new SkinDefinition("PENITENT_ALMS",        "Limosnero de la Iglesia"),
        new SkinDefinition("PENITENT_PE01",        "Corazón Sangrante"),
        new SkinDefinition("PENITENT_PE02",        "Fe Inquebrantable"),
        new SkinDefinition("PENITENT_PE03",        "Verdadera Culpa"),
        new SkinDefinition("PENITENT_BOSSRUSH",    "Canto de Sirena (Boss Rush)"),
        new SkinDefinition("PENITENT_BOSSRUSH_S",  "Fervor de Acero (Rango S)"),
        new SkinDefinition("PENITENT_DEMAKE",      "8-Bits (Alcázar del Silencio)"),
        new SkinDefinition("PENITENT_SIERPES",     "Sierpes"),
        new SkinDefinition("PENITENT_ISIDORA",     "Isidora"),
        new SkinDefinition("PENITENT_GAMEBOY",     "Game Boy (Demake 2)"),
        new SkinDefinition("PENITENT_KONAMI",      "Konami / Anónimo"),
    };

    public static int GetSkinIndex(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return 0;
        for (int i = 0; i < AvailableSkins.Length; i++)
        {
            if (AvailableSkins[i].Id.Equals(skinId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return 0;
    }

    public static string GetSkinDisplayName(string skinId)
    {
        int idx = GetSkinIndex(skinId);
        return AvailableSkins[idx].Name;
    }

    // Nombres sugeridos por ranura para ciclar rápidamente
    public static readonly string[][] SuggestedNames = new string[][]
    {
        new string[] { "Pan-chan", "Penitent", "Penitente 1", "El Silencioso", "Guardián", "Solitario", "Alba" },
        new string[] { "Baby", "Dark Penitent", "Penitente 2", "Hermano Oscuro", "Sombra", "Compañero", "Ocaso" },
        new string[] { "P3", "Peregrino", "Penitente 3", "Escriba", "Custodio", "Ceniza" },
        new string[] { "P4", "Cruzado", "Penitente 4", "Heraldo", "Martirio", "Milagro" }
    };

    public static string PrimaryConfigPath
    {
        get
        {
            try
            {
                string p = Application.persistentDataPath;
                if (!string.IsNullOrEmpty(p))
                {
                    string dir = Path.Combine(p, "CoopLocalMod");
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    return Path.Combine(dir, "coop_game_settings.cfg");
                }
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameConfig.cs:210"); }
            return null;
        }
    }

    public static string SecondaryConfigPath
    {
        get
        {
            try
            {
                string asmLoc = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(asmLoc))
                {
                    string dir = Path.GetDirectoryName(asmLoc);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        return Path.Combine(dir, "coop_game_settings.cfg");
                    }
                }
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameConfig.cs:231"); }
            return null;
        }
    }

    public static string TertiaryConfigPath
    {
        get
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(baseDir))
                {
                    return Path.Combine(Path.Combine(Path.Combine(baseDir, "Modding"), "config"), "coop_game_settings.cfg");
                }
            }
            catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameConfig.cs:248"); }
            return null;
        }
    }

    private static string ConfigPath => PrimaryConfigPath ?? SecondaryConfigPath;

    static CoopGameConfig()
    {
        Load();
        ApplyToRegistry();
    }

    /// <summary>
    /// Asigna un dispositivo a un jugador garantizando que el Teclado solo lo posea uno solo.
    /// </summary>
    /// <summary>true si la ranura la controla un jugador online: él decide su nombre y skin (el host solo decide el color).</summary>
    public static bool IsRemoteSlot(int i) { return i > 0 && i < 4 && Slots[i].Device == CoopDeviceType.RemoteSteam; }

    /// <summary>True on the host while an online guest is connected to slot <paramref name="i"/> (it owns its cosmetics).</summary>
    public static bool IsConnectedRemoteSlot(int i) { return IsRemoteSlot(i) && Slots[i].IsOnlineConnected; }

    /// <summary>Default skin for guests that did not send a valid one (always present in <see cref="AvailableSkins"/>).</summary>
    public static string DefaultSkinId { get { return AvailableSkins[0].Id; } }

    public const int MaxPlayerNameLength = 24;

    /// <summary>True if <paramref name="skinId"/> is one of <see cref="AvailableSkins"/> (case-insensitive).</summary>
    public static bool IsKnownSkin(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return false;
        for (int i = 0; i < AvailableSkins.Length; i++)
            if (AvailableSkins[i].Id.Equals(skinId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Trims a player-provided name and caps it at <see cref="MaxPlayerNameLength"/>; empty input yields <paramref name="fallback"/>.</summary>
    public static string SanitizePlayerName(string name, string fallback)
    {
        string n = (name ?? "").Trim();
        if (n.Length > MaxPlayerNameLength) n = n.Substring(0, MaxPlayerNameLength);
        return n.Length == 0 ? fallback : n;
    }

    public static void AssignDevice(int playerIndex, CoopDeviceType device)
    {
        if (playerIndex < 0 || playerIndex >= Slots.Length) return;

        // Regla: "Teclado solo puede tenerlo uno solo"
        if (device == CoopDeviceType.Keyboard)
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                if (i != playerIndex && Slots[i].Device == CoopDeviceType.Keyboard)
                {
                    Slots[i].Device = CoopDeviceType.Unassigned;
                    Slots[i].JoystickKey = "";
                }
            }
        }
        else if (device != CoopDeviceType.Unassigned)
        {
            // Si es un mando específico (ej. Gamepad 1), desasignarlo si otro lo tenía
            for (int i = 0; i < Slots.Length; i++)
            {
                if (i != playerIndex && Slots[i].Device == device)
                {
                    Slots[i].Device = CoopDeviceType.Unassigned;
                    Slots[i].JoystickKey = "";
                }
            }
        }

        Slots[playerIndex].Device = device;
        Slots[playerIndex].JoystickKey = ""; // an explicit device choice drops any gamepad bound in the match setup
        ApplyToRegistry();
        Save();
    }

    /// <summary>
    /// Aplica los nombres, colores y skins configurados a CoopPlayerRegistry y sincroniza los modos de input.
    /// </summary>
    public static void ApplyToRegistry()
    {
        for (int i = 0; i < Slots.Length; i++)
        {
            CoopPlayerSlot regSlot = CoopPlayerRegistry.GetSlot(i);
            if (regSlot != null)
            {
                if (!string.IsNullOrEmpty(Slots[i].Name))
                {
                    regSlot.DisplayName = Slots[i].Name;
                }
                int cIdx = Mathf.Clamp(Slots[i].ColorIndex, 0, Palette.Length - 1);
                regSlot.LabelColor = Palette[cIdx].Color;
                regSlot.OutlineColor = Palette[cIdx].Outline;

                if (!string.IsNullOrEmpty(Slots[i].SkinId))
                {
                    regSlot.SkinPaletteId = Slots[i].SkinId;
                    if (regSlot.Instance != null)
                    {
                        var swapper = regSlot.Instance.GetComponentInChildren<Gameplay.GameControllers.Effects.Player.Recolor.ColorPaletteSwapper>();
                        if (swapper != null)
                        {
                            ColorPaletteSwapper_ForcePlayer2TrueApostasy_Patch.ApplySkinToSwapper(swapper, Slots[i].SkinId);
                        }
                    }
                }
            }
        }

        // Sincronizar el modo de Player2Input (Keyboard vs Gamepad)
        if (Slots[1].Device == CoopDeviceType.Keyboard)
        {
            Player2Input.Mode = Player2InputMode.Keyboard;
        }
        else
        {
            Player2Input.Mode = Player2InputMode.Gamepad;
        }
    }

    public static void Save()
    {
        try
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"IsCoopEnabled={IsCoopEnabled}");
            sb.AppendLine($"EnableElementalUpgrades={EnableElementalUpgrades}");
            sb.AppendLine($"ShowDamageNumbers={ShowDamageNumbers}");
            sb.AppendLine($"ShowElementalStatusBars={ShowElementalStatusBars}");
            sb.AppendLine($"VerboseDebugLog={VerboseDebugLog}");
            sb.AppendLine($"PlayerCount={PlayerCount}");
            sb.AppendLine($"TreeOffsetX={TreeOffsetX.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"TreeOffsetY={TreeOffsetY.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"TreeScale={TreeScale.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"SkillTextScale={SkillTextScale.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"ElementalBranchSpacing={ElementalBranchSpacing.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"ElementalNodeVerticalSpacing={ElementalNodeVerticalSpacing.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"ElectricoColumnOffset={ElectricoColumnOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"MaldicionColumnOffset={MaldicionColumnOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"DescPanelOffsetX={DescPanelOffsetX.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"DescPanelOffsetY={DescPanelOffsetY.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"DescPanelScale={DescPanelScale.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"TreeLayoutVersion={CurrentTreeLayoutVersion}");
            sb.AppendLine($"EnemyMultiplier={Combat.CoopEnemyScaling.ActiveEnemyMultiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"EnemyHealthMultiplier={Combat.CoopEnemyScaling.ActiveHealthMultiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sb.AppendLine($"BossResistanceFactor={Combat.CoopEnemyScaling.ActiveBossResistanceFactor.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            for (int i = 0; i < Slots.Length; i++)
            {
                sb.AppendLine($"P{i}_Name={Slots[i].Name}");
                sb.AppendLine($"P{i}_Color={Slots[i].ColorIndex}");
                sb.AppendLine($"P{i}_Device={(int)Slots[i].Device}");
                sb.AppendLine($"P{i}_Skin={Slots[i].SkinId}");
                sb.AppendLine($"P{i}_Joystick={Slots[i].JoystickKey}");
            }
            string content = sb.ToString();
            TreeLayoutMigrationPending = false;

            string primary = PrimaryConfigPath;
            if (!string.IsNullOrEmpty(primary))
            {
                try { File.WriteAllText(primary, content); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameConfig.cs:377"); }
            }

            string secondary = SecondaryConfigPath;
            if (!string.IsNullOrEmpty(secondary) && !string.Equals(secondary, primary, StringComparison.OrdinalIgnoreCase))
            {
                try { File.WriteAllText(secondary, content); } catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameConfig.cs:383"); }
            }

            string tertiary = TertiaryConfigPath;
            if (!string.IsNullOrEmpty(tertiary))
            {
                try
                {
                    string tDir = Path.GetDirectoryName(tertiary);
                    if (Directory.Exists(tDir))
                    {
                        File.WriteAllText(tertiary, content);
                    }
                }
                catch (System.Exception __swallowed) { SwallowedExceptions.Report(__swallowed, "CoopGameConfig.cs:397"); }
            }

            int currentSlot = CoopSaveManager.CurrentSlot;
            if (currentSlot >= 0)
            {
                var slotData = CoopSaveManager.GetSlotData(currentSlot);
                CoopSaveManager.SyncConfigFromGame(slotData);
                CoopSaveManager.SaveSlot(currentSlot);
            }
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("CoopGameConfig.SaveOrLoad", $"[CoopGameConfig] Error en Save/Load: {ex.Message}", isWarning: true);
        }
    }

    public static void Load()
    {
        try
        {
            string targetPath = null;
            string primary = PrimaryConfigPath;
            string secondary = SecondaryConfigPath;
            string tertiary = TertiaryConfigPath;

            if (!string.IsNullOrEmpty(primary) && File.Exists(primary))
            {
                targetPath = primary;
            }
            else if (!string.IsNullOrEmpty(secondary) && File.Exists(secondary))
            {
                targetPath = secondary;
            }
            else if (!string.IsNullOrEmpty(tertiary) && File.Exists(tertiary))
            {
                targetPath = tertiary;
            }

            if (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath)) return;
            string[] lines = File.ReadAllLines(targetPath);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                string[] parts = line.Split('=');
                if (parts.Length != 2) continue;
                string key = parts[0].Trim();
                string val = parts[1].Trim();

                if (key.Equals("IsCoopEnabled", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(val, out bool b)) IsCoopEnabled = b;
                }
                else if (key.Equals("EnableElementalUpgrades", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(val, out bool b)) EnableElementalUpgrades = b;
                }
                else if (key.Equals("ShowDamageNumbers", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(val, out bool b)) ShowDamageNumbers = b;
                }
                else if (key.Equals("ShowElementalStatusBars", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(val, out bool b)) ShowElementalStatusBars = b;
                }
                else if (key.Equals("VerboseDebugLog", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(val, out bool b)) VerboseDebugLog = b;
                }
                else if (key.Equals("PlayerCount", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(val, out int pc)) PlayerCount = Mathf.Clamp(pc, 1, 4);
                }
                else if (key.Equals("TreeOffsetX", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ox)) TreeOffsetX = ox;
                }
                else if (key.Equals("TreeOffsetY", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float oy)) TreeOffsetY = oy;
                }
                else if (key.Equals("TreeScale", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sc)) TreeScale = Mathf.Clamp(sc, 0.3f, 3.0f);
                }
                else if (key.Equals("SkillTextScale", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ts)) SkillTextScale = Mathf.Clamp(ts, 0.5f, 3.5f);
                }
                else if (key.Equals("ElementalBranchSpacing", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float bs)) ElementalBranchSpacing = Mathf.Clamp(bs, 10f, 1500f);
                }
                else if (key.Equals("ElementalNodeVerticalSpacing", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vs)) ElementalNodeVerticalSpacing = Mathf.Clamp(vs, 15f, 100f);
                }
                else if (key.Equals("ElectricoColumnOffset", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float eco)) ElectricoColumnOffset = eco;
                }
                else if (key.Equals("MaldicionColumnOffset", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float mco)) MaldicionColumnOffset = mco;
                }
                else if (key.Equals("DescPanelOffsetX", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float dox)) DescPanelOffsetX = dox;
                }
                else if (key.Equals("DescPanelOffsetY", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float doy)) DescPanelOffsetY = doy;
                }
                else if (key.Equals("DescPanelScale", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float dsc)) DescPanelScale = Mathf.Clamp(dsc, 0.3f, 3.0f);
                }
                else if (key.Equals("TreeLayoutVersion", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(val, out int tlv)) TreeLayoutVersion = tlv;
                }
                else if (key.Equals("EnemyMultiplier", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float em)) Combat.CoopEnemyScaling.ActiveEnemyMultiplier = em;
                }
                else if (key.Equals("EnemyHealthMultiplier", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ehm)) Combat.CoopEnemyScaling.ActiveHealthMultiplier = ehm;
                }
                else if (key.Equals("BossResistanceFactor", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float brf)) Combat.CoopEnemyScaling.ActiveBossResistanceFactor = brf;
                }
                else if (key.StartsWith("P") && key.Length >= 4)
                {
                    int pIdx = key[1] - '0';
                    if (pIdx >= 0 && pIdx < 4)
                    {
                        if (key.EndsWith("_Name"))
                        {
                            Slots[pIdx].Name = val;
                        }
                        else if (key.EndsWith("_Color"))
                        {
                            if (int.TryParse(val, out int c)) Slots[pIdx].ColorIndex = Mathf.Clamp(c, 0, Palette.Length - 1);
                        }
                        else if (key.EndsWith("_Device"))
                        {
                            if (int.TryParse(val, out int d)) Slots[pIdx].Device = (CoopDeviceType)Mathf.Clamp(d, 0, 6);
                        }
                        else if (key.EndsWith("_Skin"))
                        {
                            Slots[pIdx].SkinId = val;
                        }
                        else if (key.EndsWith("_Joystick"))
                        {
                            Slots[pIdx].JoystickKey = val;
                        }
                    }
                }
            }

            MigrateTreeLayoutIfOutdated();
        }
        catch (Exception ex)
        {
            DashParryDebugLog.LogOnce("CoopGameConfig.SaveOrLoad", $"[CoopGameConfig] Error en Save/Load: {ex.Message}", isWarning: true);
        }
    }

    /// <summary>
    /// Si la versión del layout guardada es menor que la del código, restablece los parámetros del árbol
    /// y de la descripción a los defaults actuales (el cfg de usuario con valores antiguos los pisaría).
    /// El guardado en disco se difiere (TreeLayoutMigrationPending).
    /// </summary>
    private static void MigrateTreeLayoutIfOutdated()
    {
        if (TreeLayoutVersion >= CurrentTreeLayoutVersion) return;

        TreeOffsetX = DefaultTreeOffsetX;
        TreeOffsetY = DefaultTreeOffsetY;
        TreeScale = DefaultTreeScale;
        ElementalBranchSpacing = DefaultElementalBranchSpacing;
        ElementalNodeVerticalSpacing = DefaultElementalNodeVerticalSpacing;
        ElectricoColumnOffset = DefaultElectricoColumnOffset;
        MaldicionColumnOffset = DefaultMaldicionColumnOffset;
        DescPanelOffsetX = DefaultDescPanelOffsetX;
        DescPanelOffsetY = DefaultDescPanelOffsetY;
        DescPanelScale = DefaultDescPanelScale;

        TreeLayoutVersion = CurrentTreeLayoutVersion;
        TreeLayoutMigrationPending = true;
    }

    public static bool IsHudLayout3Plus => GetActiveConnectedPlayerCount() >= 3;

    public static int GetActiveConnectedPlayerCount()
    {
        if (!IsCoopEnabled) return 1;
        int maxConfigured = Mathf.Clamp(PlayerCount, 1, 4);
        int count = 1; // P1
        for (int i = 1; i < maxConfigured; i++)
        {
            if (Slots[i].IsActiveInGame) count++;
        }
        return count;
    }

    public static string GetDeviceDisplayName(CoopDeviceType dev)
    {
        return dev switch
        {
            CoopDeviceType.Keyboard => "TECLADO",
            CoopDeviceType.Gamepad1 => "MANDO 1",
            CoopDeviceType.Gamepad2 => "MANDO 2",
            CoopDeviceType.Gamepad3 => "MANDO 3",
            CoopDeviceType.Gamepad4 => "MANDO 4",
            CoopDeviceType.RemoteSteam => "🌐 STEAM EN LÍNEA",
            _ => "[ Presiona Botón / Tecla ]"
        };
    }
}
