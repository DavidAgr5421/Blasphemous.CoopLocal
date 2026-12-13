using System;
using System.Collections.Generic;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>How one player of the local match list is controlled.</summary>
public enum LocalPlayerMode
{
    Keyboard = 0,
    /// <summary>A physical gamepad, identified by <see cref="LocalPlayerEntry.JoystickKey"/> once the player pressed a button on it.</summary>
    Controller = 1,
    /// <summary>A remote Steam player (host only): the guest picks name and skin when joining.</summary>
    Online = 2,
    /// <summary>An absent player skipped for this run without deleting their saved character.</summary>
    Skip = 3
}

public sealed class LocalPlayerEntry
{
    public LocalPlayerMode Mode = LocalPlayerMode.Keyboard;
    /// <summary>Stable key of the bound gamepad (see Player2Pad.JoystickKey); empty = not bound yet.</summary>
    public string JoystickKey = "";
}

/// <summary>
/// Pure logic of the vertical player list of the local match setup (no Unity types, unit tested): row count rules
/// (<see cref="MinPlayers"/>..<see cref="MaxPlayers"/>), Keyboard / Controller (/ Online) toggling with an exclusive
/// keyboard, and exclusive gamepad bindings. The keyboard is owned by exactly one LOCAL player whenever two or more local
/// players exist, because the in-match input layer always needs a keyboard owner (F9 passes it around).
/// </summary>
public sealed class LocalPlayerListModel
{
    public const int MaxPlayers = 4;

    private readonly List<LocalPlayerEntry> entries = new List<LocalPlayerEntry>();

    public int MinPlayers { get; private set; }
    public bool AllowOnline { get; private set; }
    public bool AllowSkip { get; private set; }

    public LocalPlayerListModel(int minPlayers, bool allowOnline)
        : this(minPlayers, allowOnline, false)
    {
    }

    public LocalPlayerListModel(int minPlayers, bool allowOnline, bool allowSkip)
    {
        MinPlayers = Math.Max(1, Math.Min(minPlayers, MaxPlayers));
        AllowOnline = allowOnline;
        AllowSkip = allowSkip;
    }

    public int Count { get { return entries.Count; } }
    public LocalPlayerEntry this[int index] { get { return entries[index]; } }
    public bool CanAdd { get { return entries.Count < MaxPlayers; } }
    public bool CanRemove { get { return entries.Count > MinPlayers; } }

    /// <summary>Number of rows that are active local players (not online and not skipped).</summary>
    public int LocalCount
    {
        get
        {
            int n = 0;
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Mode != LocalPlayerMode.Online && entries[i].Mode != LocalPlayerMode.Skip) n++;
            return n;
        }
    }

    public int KeyboardHolder
    {
        get
        {
            for (int i = 0; i < entries.Count; i++) if (entries[i].Mode == LocalPlayerMode.Keyboard) return i;
            return -1;
        }
    }

    public void Clear() { entries.Clear(); }

    /// <summary>Appends a row as loaded from the saved configuration (no rule is applied until <see cref="Normalize"/>).</summary>
    public LocalPlayerEntry AddRaw(LocalPlayerMode mode, string joystickKey)
    {
        LocalPlayerEntry e = new LocalPlayerEntry { Mode = mode, JoystickKey = joystickKey ?? "" };
        entries.Add(e);
        return e;
    }

    /// <summary>Re-establishes the invariants: an online first row is local, at most one keyboard, one keyboard owner among 2+ local players.</summary>
    public void Normalize()
    {
        if (entries.Count > 0 && (entries[0].Mode == LocalPlayerMode.Online || entries[0].Mode == LocalPlayerMode.Skip))
            entries[0].Mode = LocalPlayerMode.Controller;
        if (!AllowOnline)
            for (int i = 0; i < entries.Count; i++) if (entries[i].Mode == LocalPlayerMode.Online) entries[i].Mode = LocalPlayerMode.Controller;
        if (!AllowSkip)
            for (int i = 0; i < entries.Count; i++) if (entries[i].Mode == LocalPlayerMode.Skip) entries[i].Mode = LocalPlayerMode.Controller;

        bool seen = false;
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Mode != LocalPlayerMode.Keyboard) continue;
            if (seen) entries[i].Mode = LocalPlayerMode.Controller;
            seen = true;
        }
        if (!seen && LocalCount >= 2) EnsureKeyboardOwner(-1);
        DropDuplicateBindings();
    }

    private void DropDuplicateBindings()
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Mode != LocalPlayerMode.Controller || string.IsNullOrEmpty(entries[i].JoystickKey)) continue;
            for (int j = 0; j < i; j++)
            {
                if (entries[j].Mode == LocalPlayerMode.Controller && entries[j].JoystickKey == entries[i].JoystickKey)
                {
                    entries[i].JoystickKey = "";
                    break;
                }
            }
        }
    }

    /// <summary>Gives the keyboard to the first local row (after <paramref name="after"/>, wrapping) when nobody has it.</summary>
    private void EnsureKeyboardOwner(int after)
    {
        if (KeyboardHolder >= 0 || LocalCount < 2) return;
        for (int k = 1; k <= entries.Count; k++)
        {
            int i = ((after + k) % entries.Count + entries.Count) % entries.Count;
            if (entries[i].Mode != LocalPlayerMode.Online && entries[i].Mode != LocalPlayerMode.Skip)
            {
                entries[i].Mode = LocalPlayerMode.Keyboard;
                return;
            }
        }
    }

    /// <summary>Adds a player row (keyboard when nobody uses it, otherwise an unbound controller). False at the maximum.</summary>
    public bool Add()
    {
        if (!CanAdd) return false;
        LocalPlayerEntry e = new LocalPlayerEntry { Mode = KeyboardHolder < 0 ? LocalPlayerMode.Keyboard : LocalPlayerMode.Controller };
        entries.Add(e);
        return true;
    }

    /// <summary>Removes the last row. False at the minimum.</summary>
    public bool RemoveLast()
    {
        if (!CanRemove) return false;
        entries.RemoveAt(entries.Count - 1);
        EnsureKeyboardOwner(-1);
        return true;
    }

    /// <summary>Modes the row can take (Online/Skip only for rows after the first, and only when allowed).</summary>
    public LocalPlayerMode[] ModesFor(int index)
    {
        if (index <= 0) return new[] { LocalPlayerMode.Keyboard, LocalPlayerMode.Controller };
        var list = new List<LocalPlayerMode> { LocalPlayerMode.Keyboard, LocalPlayerMode.Controller };
        if (AllowOnline) list.Add(LocalPlayerMode.Online);
        if (AllowSkip) list.Add(LocalPlayerMode.Skip);
        return list.ToArray();
    }

    /// <summary>Moves the row to the next mode in direction <paramref name="dir"/>. False when nothing changed.</summary>
    public bool CycleMode(int index, int dir)
    {
        LocalPlayerMode[] modes = ModesFor(index);
        int cur = Array.IndexOf(modes, entries[index].Mode);
        if (cur < 0) cur = 0;
        int step = dir < 0 ? -1 : 1;
        LocalPlayerMode next = modes[((cur + step) % modes.Length + modes.Length) % modes.Length];
        return SetMode(index, next);
    }

    public bool SetMode(int index, LocalPlayerMode mode)
    {
        LocalPlayerEntry e = entries[index];
        if (e.Mode == mode) return false;
        if (mode == LocalPlayerMode.Online && !(AllowOnline && index > 0)) return false;
        if (mode == LocalPlayerMode.Skip && !(AllowSkip && index > 0)) return false;

        if (mode == LocalPlayerMode.Keyboard)
        {
            // The keyboard moves here; the previous owner keeps playing on a gamepad.
            int holder = KeyboardHolder;
            if (holder >= 0 && holder != index) entries[holder].Mode = LocalPlayerMode.Controller;
            e.Mode = LocalPlayerMode.Keyboard;
            return true;
        }

        bool hadKeyboard = e.Mode == LocalPlayerMode.Keyboard;
        e.Mode = mode;
        if (hadKeyboard) EnsureKeyboardOwner(index);
        return true;
    }

    /// <summary>Index of another controller row already bound to <paramref name="key"/>, or -1.</summary>
    public int OwnerOfKey(int index, string key)
    {
        if (string.IsNullOrEmpty(key)) return -1;
        for (int i = 0; i < entries.Count; i++)
        {
            if (i == index) continue;
            if (entries[i].Mode == LocalPlayerMode.Controller && entries[i].JoystickKey == key) return i;
        }
        return -1;
    }

    /// <summary>
    /// Binds a gamepad to a controller row. Returns -1 on success, otherwise the index of the other player that already
    /// owns that gamepad (nothing is changed), or -2 when the row is not a controller row.
    /// </summary>
    public int TryBind(int index, string key)
    {
        if (index < 0 || index >= entries.Count || entries[index].Mode != LocalPlayerMode.Controller || string.IsNullOrEmpty(key)) return -2;
        int owner = OwnerOfKey(index, key);
        if (owner >= 0) return owner;
        entries[index].JoystickKey = key;
        return -1;
    }

    /// <summary>
    /// Pad slot (0..3, the CoopDeviceType Gamepad1..4 code minus one) for each entry: <paramref name="wanted"/> (the index of the
    /// bound gamepad among the connected ones, or -1) when it is free, otherwise the first free slot. Entries whose
    /// <paramref name="isController"/> is false get -1. <paramref name="reserved"/> (may be null) holds pad slots already taken
    /// by rows that are not being reassigned (-1 = none).
    /// </summary>
    public static int[] AssignPadSlots(bool[] isController, int[] wanted, int[] reserved)
    {
        int n = isController.Length;
        int[] result = new int[n];
        bool[] used = new bool[4];
        if (reserved != null)
            for (int i = 0; i < reserved.Length; i++)
                if (reserved[i] >= 0 && reserved[i] < 4) used[reserved[i]] = true;

        for (int i = 0; i < n; i++) result[i] = -1;
        for (int i = 0; i < n; i++)
        {
            if (!isController[i]) continue;
            int w = wanted != null && i < wanted.Length ? wanted[i] : -1;
            if (w >= 0 && w < 4 && !used[w]) { used[w] = true; result[i] = w; }
        }
        for (int i = 0; i < n; i++)
        {
            if (!isController[i] || result[i] >= 0) continue;
            for (int g = 0; g < 4; g++)
                if (!used[g]) { used[g] = true; result[i] = g; break; }
        }
        return result;
    }
}
