using System;
using System.Collections.Generic;
using Framework.Managers;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Runs <see cref="CoopPlayerCustomizeScreen"/> over LOCAL save-slot players (<see cref="CoopGameConfig.Slots"/>), used by
/// the new game setup (<see cref="CoopGameSetupUI"/>) and the host's saved-match config (<see cref="CoopMatchConfigUI"/>).
/// The pages edit copies; the choices are written back to the slots only when every page is confirmed (back = no change).
/// Control type: keyboard or gamepad 1..4, never shared with another active local player.
/// </summary>
internal static class CoopLocalSlotCustomizer
{
    /// <summary>Indices of the active local (non-online) players among the first <paramref name="activeCount"/> slots.</summary>
    internal static int[] LocalSlots(int activeCount)
    {
        List<int> result = new List<int>();
        for (int i = 0; i < Math.Min(activeCount, CoopGameConfig.Slots.Length); i++)
        {
            if (!CoopGameConfig.IsRemoteSlot(i)) result.Add(i);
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
            cfg.Device = devices.DeviceOf(slots[p]);
            cfg.IsOnlineConnected = false;

            // Same as the old setup card: P1's skin is also the game's active palette
            if (mode == CoopCustomizeMode.LocalSlotSetup && slots[p] == 0 && Core.ColorPaletteManager != null)
                Core.ColorPaletteManager.SetCurrentColorPaletteId(cfg.SkinId);
        }

        // Like CoopGameConfig.AssignDevice: an inactive slot holding a device now in use loses it
        for (int i = 0; i < CoopGameConfig.Slots.Length; i++)
        {
            if (devices.InGroup(i)) continue;
            PlayerSlotConfig other = CoopGameConfig.Slots[i];
            if (other.Device == CoopDeviceType.RemoteSteam || other.Device == CoopDeviceType.Unassigned) continue;
            for (int p = 0; p < slots.Length; p++)
            {
                if (other.Device == CoopGameConfig.Slots[slots[p]].Device) { other.Device = CoopDeviceType.Unassigned; break; }
            }
        }

        CoopGameConfig.ApplyToRegistry();
        // The new game setup always persisted each change; the match config persists when the match starts.
        if (mode == CoopCustomizeMode.LocalSlotSetup) CoopGameConfig.Save();
    }

    /// <summary>Exclusive device choice for the edited slots among every active local player of the slot.</summary>
    private sealed class SlotDevices : ICoopCustomizeDevices
    {
        private readonly int[] pageSlots;
        private readonly List<int> groupSlots = new List<int>();
        private readonly List<int> groupDevices = new List<int>();

        internal SlotDevices(int[] pageSlots, int activeCount)
        {
            this.pageSlots = pageSlots;
            for (int i = 0; i < CoopGameConfig.Slots.Length; i++)
            {
                bool edited = Array.IndexOf(pageSlots, i) >= 0;
                if (!edited && (i >= activeCount || CoopGameConfig.IsRemoteSlot(i))) continue;
                groupSlots.Add(i);
                groupDevices.Add((int)CoopGameConfig.Slots[i].Device);
            }
            // Edited players always end up with a valid, unshared local device
            foreach (int s in pageSlots)
            {
                int g = groupSlots.IndexOf(s);
                groupDevices[g] = LocalSlotDeviceRules.Resolve(groupDevices, g);
            }
        }

        internal bool InGroup(int slot) { return groupSlots.IndexOf(slot) >= 0; }

        internal CoopDeviceType DeviceOf(int slot)
        {
            int g = groupSlots.IndexOf(slot);
            return g < 0 ? CoopGameConfig.Slots[slot].Device : (CoopDeviceType)groupDevices[g];
        }

        public string Label(int page)
        {
            CoopDeviceType d = DeviceOf(pageSlots[page]);
            if (d == CoopDeviceType.Keyboard) return "Teclado";
            if (d >= CoopDeviceType.Gamepad1 && d <= CoopDeviceType.Gamepad4)
            {
                int pad = (int)d - (int)CoopDeviceType.Gamepad1;
                string label = "Mando " + (pad + 1);
                if (Player2Pad.GetJoystickByIndex(pad) == null) label += " (no conectado)";
                return label;
            }
            return CoopGameConfig.GetDeviceDisplayName(d);
        }

        public bool Cycle(int page, int dir)
        {
            int g = groupSlots.IndexOf(pageSlots[page]);
            if (g < 0) return false;
            int next = LocalSlotDeviceRules.Cycle(groupDevices, g, dir);
            if (next == groupDevices[g]) return false;
            groupDevices[g] = next;
            return true;
        }
    }
}
