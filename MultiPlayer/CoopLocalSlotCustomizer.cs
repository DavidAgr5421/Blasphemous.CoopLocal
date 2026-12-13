using System;
using System.Collections.Generic;
using Framework.Managers;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Runs <see cref="CoopPlayerCustomizeScreen"/> over LOCAL save-slot players (<see cref="CoopGameConfig.Slots"/>), used by
/// the new game setup (<see cref="CoopGameSetupUI"/>) and the host's saved-match config (<see cref="CoopMatchConfigUI"/>).
/// The pages edit copies; the choices are written back to the slots only when every page is confirmed (back = no change).
/// Control type comes from the player list (<see cref="CoopPlayerListScreen"/>): keyboard, or a gamepad the player binds on
/// the page itself ("Pulsa cualquier botón del mando"); never shared with another active local player.
/// </summary>
internal static class CoopLocalSlotCustomizer
{
    /// <summary>Indices of the active local (non-online, non-skipped) players among the first <paramref name="activeCount"/> slots.</summary>
    internal static int[] LocalSlots(int activeCount)
    {
        List<int> result = new List<int>();
        for (int i = 0; i < Math.Min(activeCount, CoopGameConfig.Slots.Length); i++)
        {
            if (!CoopGameConfig.IsRemoteSlot(i) && CoopGameConfig.Slots[i].Device != CoopDeviceType.Unassigned)
                result.Add(i);
        }
        return result.ToArray();
    }

    /// <summary>
    /// Opens the page for each slot of <paramref name="slots"/> (in order, starting at <paramref name="startPage"/>).
    /// <paramref name="onDone"/> runs after the values were stored; <paramref name="onBack"/> when leaving from the first page.
    /// Returns false (nothing opened) when <paramref name="slots"/> is empty.
    /// </summary>
    internal static bool Open(CoopPlayerCustomizeScreen screen, CoopCustomizeMode mode, int[] slots, int activeCount, int startPage, Action onDone, Action onBack)
    {
        if (screen == null || slots == null || slots.Length == 0) return false;

        OnlineLocalPlayer[] drafts = new OnlineLocalPlayer[slots.Length];
        int[] numbers = new int[slots.Length];
        for (int p = 0; p < slots.Length; p++)
        {
            PlayerSlotConfig cfg = CoopGameConfig.Slots[slots[p]];
            drafts[p] = new OnlineLocalPlayer
            {
                Name = string.IsNullOrEmpty(cfg.Name) ? "Jugador " + (slots[p] + 1) : cfg.Name,
                ColorIndex = cfg.ColorIndex,
                SkinId = CoopGameConfig.IsKnownSkin(cfg.SkinId) ? cfg.SkinId : CoopGameConfig.DefaultSkinId
            };
            numbers[p] = slots[p] + 1;
        }

        SlotDevices devices = new SlotDevices(slots, activeCount);
        screen.Begin(new CoopCustomizeRequest
        {
            Mode = mode,
            Players = drafts,
            PlayerNumbers = numbers,
            StartPage = startPage,
            Devices = devices,
            OnAllDone = chosen =>
            {
                Store(mode, slots, chosen, devices);
                onDone?.Invoke();
            },
            OnBack = onBack
        });
        return true;
    }

    private static void Store(CoopCustomizeMode mode, int[] slots, OnlineLocalPlayer[] chosen, SlotDevices devices)
    {
        for (int p = 0; p < slots.Length; p++)
        {
            PlayerSlotConfig cfg = CoopGameConfig.Slots[slots[p]];
            cfg.Name = CoopGameConfig.SanitizePlayerName(chosen[p].Name, string.IsNullOrEmpty(cfg.Name) ? "Jugador " + (slots[p] + 1) : cfg.Name);
            cfg.ColorIndex = chosen[p].ColorIndex;
            cfg.SkinId = chosen[p].SkinId;
            cfg.IsOnlineConnected = false;

            // Same as the old setup card: P1's skin is also the game's active palette
            if (mode == CoopCustomizeMode.LocalSlotSetup && slots[p] == 0 && Core.ColorPaletteManager != null)
                Core.ColorPaletteManager.SetCurrentColorPaletteId(cfg.SkinId);
        }

        devices.WriteDevices();

        // Like CoopGameConfig.AssignDevice: an inactive slot holding a device now in use loses it
        for (int i = 0; i < CoopGameConfig.Slots.Length; i++)
        {
            if (devices.InGroup(i)) continue;
            PlayerSlotConfig other = CoopGameConfig.Slots[i];
            if (other.Device == CoopDeviceType.RemoteSteam || other.Device == CoopDeviceType.Unassigned) continue;
            for (int p = 0; p < slots.Length; p++)
            {
                if (other.Device == CoopGameConfig.Slots[slots[p]].Device) { other.Device = CoopDeviceType.Unassigned; other.JoystickKey = ""; break; }
            }
        }

        Player2Pad.ResetBindingLog();
        CoopGameConfig.ApplyToRegistry();
        // The new game setup always persisted each change; the match config persists when the match starts.
        if (mode == CoopCustomizeMode.LocalSlotSetup) CoopGameConfig.Save();
    }

    /// <summary>
    /// Control type of the edited slots among every active local player of the slot: keyboard or a bound gamepad
    /// (<see cref="LocalPlayerListModel"/> keeps them exclusive). Nothing is written to the slots until <see cref="WriteDevices"/>.
    /// </summary>
    internal sealed class SlotDevices : ICoopCustomizeBinding
    {
        private readonly int[] pageSlots;
        private readonly List<int> groupSlots = new List<int>();
        private readonly LocalPlayerListModel model = new LocalPlayerListModel(1, false);

        internal SlotDevices(int[] pageSlots, int activeCount)
        {
            this.pageSlots = pageSlots;
            for (int i = 0; i < CoopGameConfig.Slots.Length; i++)
            {
                bool edited = Array.IndexOf(pageSlots, i) >= 0;
                if (!edited && (i >= activeCount || CoopGameConfig.IsRemoteSlot(i) || CoopGameConfig.Slots[i].Device == CoopDeviceType.Unassigned)) continue;
                groupSlots.Add(i);
                model.AddRaw(CoopLocalPlayerSetup.ModeOf(CoopGameConfig.Slots[i]), CoopLocalPlayerSetup.KeyOf(CoopGameConfig.Slots[i]));
            }
            model.Normalize();
        }

        internal bool InGroup(int slot) { return groupSlots.IndexOf(slot) >= 0; }

        private int GroupIndex(int page) { return groupSlots.IndexOf(pageSlots[page]); }

        public string Label(int page)
        {
            int g = GroupIndex(page);
            if (g < 0) return "";
            LocalPlayerEntry e = model[g];
            return e.Mode == LocalPlayerMode.Keyboard ? CoopLoc.T("Teclado", "Keyboard") : CoopPlayerListScreen.ControllerLabel(e.JoystickKey);
        }

        // The control type is chosen in the player list, never cycled on the page
        public bool Cycle(int page, int dir) { return false; }

        public bool IsController(int page)
        {
            int g = GroupIndex(page);
            return g >= 0 && model[g].Mode == LocalPlayerMode.Controller;
        }

        public bool IsBound(int page)
        {
            int g = GroupIndex(page);
            return g >= 0 && model[g].Mode == LocalPlayerMode.Controller && Player2Pad.FindJoystickByKey(model[g].JoystickKey) != null;
        }

        public string TryBind(int page, string joystickKey)
        {
            int g = GroupIndex(page);
            int result = g < 0 ? -2 : model.TryBind(g, joystickKey);
            if (result == -1) return null;
            if (result >= 0) return CoopLoc.T("Ese mando ya está asignado al Jugador ", "That gamepad is already assigned to Player ") + (groupSlots[result] + 1);
            return CoopLoc.T("Mando no válido", "Invalid gamepad");
        }

        /// <summary>Writes device codes and bound gamepads of every group slot (pad slots follow the connected gamepad order when free).</summary>
        internal void WriteDevices()
        {
            int n = groupSlots.Count;
            bool[] isController = new bool[n];
            int[] wanted = new int[n];
            for (int g = 0; g < n; g++)
            {
                isController[g] = model[g].Mode == LocalPlayerMode.Controller;
                wanted[g] = isController[g] ? Player2Pad.JoystickIndexOf(Player2Pad.FindJoystickByKey(model[g].JoystickKey)) : -1;
            }

            // Pad slots held by slots outside the group stay reserved
            int[] reserved = new int[CoopGameConfig.Slots.Length];
            for (int i = 0; i < reserved.Length; i++)
            {
                CoopDeviceType d = CoopGameConfig.Slots[i].Device;
                reserved[i] = !InGroup(i) && d >= CoopDeviceType.Gamepad1 && d <= CoopDeviceType.Gamepad4 ? (int)d - (int)CoopDeviceType.Gamepad1 : -1;
            }

            int[] pads = LocalPlayerListModel.AssignPadSlots(isController, wanted, reserved);
            for (int g = 0; g < n; g++)
            {
                PlayerSlotConfig cfg = CoopGameConfig.Slots[groupSlots[g]];
                if (model[g].Mode == LocalPlayerMode.Keyboard)
                {
                    cfg.Device = CoopDeviceType.Keyboard;
                    cfg.JoystickKey = "";
                }
                else
                {
                    cfg.Device = (CoopDeviceType)((int)CoopDeviceType.Gamepad1 + pads[g]);
                    cfg.JoystickKey = model[g].JoystickKey ?? "";
                }
            }
        }
    }
}
