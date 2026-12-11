using System;
using System.IO;
using System.Text;
using Steamworks;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Last name / color / skin / device chosen by each local player of this PC on the online customization screen.
/// Stored in its own small file next to the mod config (it never touches the save-slot data) and used as defaults.
/// </summary>
internal static class CoopOnlineProfiles
{
    private static readonly OnlineLocalPlayer[] profiles = new OnlineLocalPlayer[OnlineLocalPlayers.Max];
    private static bool loaded;

    private static string FilePath
    {
        get
        {
            string cfg = CoopGameConfig.PrimaryConfigPath ?? CoopGameConfig.SecondaryConfigPath;
            if (string.IsNullOrEmpty(cfg)) return null;
            return Path.Combine(Path.GetDirectoryName(cfg), "coop_online_profiles.cfg");
        }
    }

    /// <summary>Defaults for <paramref name="localCount"/> players: saved values, else derived from the Steam name.</summary>
    internal static OnlineLocalPlayer[] Defaults(int localCount)
    {
        EnsureLoaded();
        localCount = Math.Max(1, Math.Min(localCount, OnlineLocalPlayers.Max));
        int paletteSize = CoopGameConfig.Palette.Length;
        string baseName = SteamName();

        OnlineLocalDevice[] savedDevices = new OnlineLocalDevice[localCount];
        bool allDevicesSaved = true;
        OnlineLocalPlayer[] result = new OnlineLocalPlayer[localCount];
        for (int i = 0; i < localCount; i++)
        {
            OnlineLocalPlayer saved = profiles[i];
            OnlineLocalPlayer p = new OnlineLocalPlayer();
            p.Name = CoopGameConfig.SanitizePlayerName(saved != null ? saved.Name : null, i == 0 ? baseName : baseName + " " + (i + 1));
            p.ColorIndex = saved != null ? Clamp(saved.ColorIndex, 0, paletteSize - 1) : (1 + i) % paletteSize;
            p.SkinId = saved != null && CoopGameConfig.IsKnownSkin(saved.SkinId) ? saved.SkinId : CoopGameConfig.DefaultSkinId;
            if (saved != null) savedDevices[i] = saved.Device; else allDevicesSaved = false;
            result[i] = p;
        }

        OnlineLocalDevice[] devices = OnlineDeviceRules.Resolve(localCount, allDevicesSaved ? savedDevices : null);
        for (int i = 0; i < localCount; i++) result[i].Device = devices[i];
        return result;
    }

    /// <summary>Remembers the confirmed values (in memory and on disk).</summary>
    internal static void Remember(OnlineLocalPlayer[] chosen)
    {
        EnsureLoaded();
        if (chosen == null) return;
        for (int i = 0; i < chosen.Length && i < profiles.Length; i++)
        {
            OnlineLocalPlayer c = chosen[i];
            profiles[i] = new OnlineLocalPlayer { Name = c.Name, ColorIndex = c.ColorIndex, SkinId = c.SkinId, Device = c.Device };
        }
        Save();
    }

    private static string SteamName()
    {
        try
        {
            if (SteamManager.Initialized)
            {
                string n = SteamFriends.GetPersonaName();
                if (!string.IsNullOrEmpty(n)) return CoopGameConfig.SanitizePlayerName(n, "Invitado");
            }
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopOnlineProfiles.SteamName"); }
        return "Invitado";
    }

    private static int Clamp(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }

    private static void EnsureLoaded()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            string path = FilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq < 3 || line[0] != 'P') continue;
                int idx = line[1] - '0';
                if (idx < 0 || idx >= profiles.Length || line[2] != '_') continue;
                string key = line.Substring(3, eq - 3);
                string val = line.Substring(eq + 1);
                if (profiles[idx] == null) profiles[idx] = new OnlineLocalPlayer();
                OnlineLocalPlayer p = profiles[idx];
                int n;
                if (key == "Name") p.Name = val;
                else if (key == "Color" && int.TryParse(val, out n)) p.ColorIndex = n;
                else if (key == "Skin") p.SkinId = val;
                else if (key == "Device" && int.TryParse(val, out n) && n >= 0 && n <= (int)OnlineLocalDevice.Pad3) p.Device = (OnlineLocalDevice)n;
            }
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopOnlineProfiles.Load"); }
    }

    private static void Save()
    {
        try
        {
            string path = FilePath;
            if (string.IsNullOrEmpty(path)) return;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < profiles.Length; i++)
            {
                OnlineLocalPlayer p = profiles[i];
                if (p == null) continue;
                sb.Append('P').Append(i).Append("_Name=").Append((p.Name ?? "").Replace('\n', ' ').Replace('\r', ' ')).Append('\n');
                sb.Append('P').Append(i).Append("_Color=").Append(p.ColorIndex).Append('\n');
                sb.Append('P').Append(i).Append("_Skin=").Append(p.SkinId ?? "").Append('\n');
                sb.Append('P').Append(i).Append("_Device=").Append((int)p.Device).Append('\n');
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception e) { SwallowedExceptions.Report(e, "CoopOnlineProfiles.Save"); }
    }
}
