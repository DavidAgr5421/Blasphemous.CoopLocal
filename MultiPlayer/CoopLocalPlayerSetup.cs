using System;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Bridge between the player list (<see cref="LocalPlayerListModel"/>) and the live slot configuration
/// (<see cref="CoopGameConfig.Slots"/>): builds the list from the slots and writes the list back (player count, control
/// type and gamepad bindings; the per-player pages then fill in name, color and skin).
/// </summary>
internal static class CoopLocalPlayerSetup
{
    internal static LocalPlayerMode ModeOf(PlayerSlotConfig cfg)
    {
        switch (cfg.Device)
        {
            case CoopDeviceType.Keyboard: return LocalPlayerMode.Keyboard;
            case CoopDeviceType.RemoteSteam: return LocalPlayerMode.Online;
            case CoopDeviceType.Unassigned: return LocalPlayerMode.Skip;
            default: return LocalPlayerMode.Controller;
        }
    }

    /// <summary>Gamepad key saved for a slot that uses a gamepad (empty otherwise or when never bound).</summary>
    internal static string KeyOf(PlayerSlotConfig cfg)
    {
        bool pad = cfg.Device >= CoopDeviceType.Gamepad1 && cfg.Device <= CoopDeviceType.Gamepad4;
        return pad ? (cfg.JoystickKey ?? "") : "";
    }

    /// <summary>List with the first <paramref name="count"/> slots as rows.</summary>
    internal static LocalPlayerListModel BuildModel(int count, int minPlayers, bool allowOnline, bool allowSkip = false)
    {
        LocalPlayerListModel model = new LocalPlayerListModel(minPlayers, allowOnline, allowSkip);
        count = Math.Max(1, Math.Min(count, LocalPlayerListModel.MaxPlayers));
        for (int i = 0; i < count; i++)
            model.AddRaw(ModeOf(CoopGameConfig.Slots[i]), KeyOf(CoopGameConfig.Slots[i]));
        model.Normalize();
        return model;
    }

    /// <summary>
    /// Writes the list into <see cref="CoopGameConfig"/>. With <paramref name="soloDisablesCoop"/> (new game setup) a single row
    /// turns cooperative mode off; otherwise the player count is simply the row count. Nothing is saved to disk here.
    /// </summary>
    internal static void Apply(LocalPlayerListModel model, bool soloDisablesCoop)
    {
        int n = model.Count;
        if (soloDisablesCoop)
        {
            if (n <= 1) CoopGameConfig.IsCoopEnabled = false;
            else { CoopGameConfig.IsCoopEnabled = true; CoopGameConfig.PlayerCount = n; }
        }
        else
        {
            CoopGameConfig.IsCoopEnabled = n >= 2;
            CoopGameConfig.PlayerCount = Math.Max(1, n);
        }

        bool[] isController = new bool[n];
        int[] wanted = new int[n];
        for (int i = 0; i < n; i++)
        {
            isController[i] = model[i].Mode == LocalPlayerMode.Controller;
            wanted[i] = isController[i] ? Player2Pad.JoystickIndexOf(Player2Pad.FindJoystickByKey(model[i].JoystickKey)) : -1;
        }
        int[] pads = LocalPlayerListModel.AssignPadSlots(isController, wanted, null);

        for (int i = 0; i < n; i++)
        {
            PlayerSlotConfig cfg = CoopGameConfig.Slots[i];
            switch (model[i].Mode)
            {
                case LocalPlayerMode.Keyboard:
                    cfg.Device = CoopDeviceType.Keyboard;
                    cfg.JoystickKey = "";
                    cfg.IsOnlineConnected = false;
                    break;
                case LocalPlayerMode.Controller:
                    cfg.Device = (CoopDeviceType)((int)CoopDeviceType.Gamepad1 + pads[i]);
                    cfg.JoystickKey = model[i].JoystickKey ?? "";
                    cfg.IsOnlineConnected = false;
                    break;
                case LocalPlayerMode.Skip:
                    cfg.Device = CoopDeviceType.Unassigned;
                    cfg.JoystickKey = "";
                    cfg.IsOnlineConnected = false;
                    break;
                default:
                    if (cfg.Device != CoopDeviceType.RemoteSteam) cfg.IsOnlineConnected = false;
                    cfg.Device = CoopDeviceType.RemoteSteam;
                    cfg.JoystickKey = "";
                    break;
            }
        }

        // Rows that are no longer in use must not keep a local device another player now owns
        for (int i = n; i < CoopGameConfig.Slots.Length; i++)
        {
            PlayerSlotConfig cfg = CoopGameConfig.Slots[i];
            if (cfg.Device == CoopDeviceType.RemoteSteam || cfg.Device == CoopDeviceType.Unassigned) continue;
            cfg.Device = CoopDeviceType.Unassigned;
            cfg.JoystickKey = "";
        }

        Player2Pad.ResetBindingLog();
        CoopGameConfig.ApplyToRegistry();
    }
}
