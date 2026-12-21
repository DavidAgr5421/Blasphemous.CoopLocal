using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class LocalPlayerListModelTests
{
    private static LocalPlayerListModel TwoPlayers()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, true);
        m.AddRaw(LocalPlayerMode.Controller, "I:aaa");
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        m.Normalize();
        return m;
    }

    [Fact]
    public void AddRemove_RespectLimits()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(2, false);
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        m.AddRaw(LocalPlayerMode.Controller, "");
        Assert.False(m.CanRemove);
        Assert.False(m.RemoveLast());
        Assert.True(m.Add());
        Assert.True(m.Add());
        Assert.False(m.CanAdd);
        Assert.False(m.Add());
        Assert.Equal(4, m.Count);
        Assert.True(m.RemoveLast());
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void NewRow_IsKeyboardOnlyWhenNobodyHasIt()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, false);
        m.AddRaw(LocalPlayerMode.Controller, "");
        Assert.True(m.Add());
        Assert.Equal(LocalPlayerMode.Keyboard, m[1].Mode);
        Assert.True(m.Add());
        Assert.Equal(LocalPlayerMode.Controller, m[2].Mode);
    }

    [Fact]
    public void Keyboard_IsExclusive_PreviousOwnerBecomesController()
    {
        LocalPlayerListModel m = TwoPlayers();
        Assert.True(m.SetMode(0, LocalPlayerMode.Keyboard));
        Assert.Equal(LocalPlayerMode.Keyboard, m[0].Mode);
        Assert.Equal(LocalPlayerMode.Controller, m[1].Mode);
    }

    [Fact]
    public void AllLocalPlayers_MayUseControllers()
    {
        LocalPlayerListModel m = TwoPlayers();
        Assert.True(m.CycleMode(1, 1)); // keyboard -> controller
        Assert.Equal(LocalPlayerMode.Controller, m[0].Mode);
        Assert.Equal(LocalPlayerMode.Controller, m[1].Mode);
        Assert.Equal(-1, m.KeyboardHolder);
    }

    [Fact]
    public void SingleLocalPlayer_MayUseAController()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, false);
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        Assert.True(m.CycleMode(0, 1));
        Assert.Equal(LocalPlayerMode.Controller, m[0].Mode);
        Assert.Equal(-1, m.KeyboardHolder);
    }

    [Fact]
    public void Online_OnlyAfterFirstRow_AndOnlyWhenAllowed()
    {
        LocalPlayerListModel m = TwoPlayers();
        Assert.Equal(2, m.ModesFor(0).Length);
        Assert.Equal(3, m.ModesFor(1).Length);
        Assert.False(m.SetMode(0, LocalPlayerMode.Online));

        LocalPlayerListModel noOnline = new LocalPlayerListModel(1, false);
        noOnline.AddRaw(LocalPlayerMode.Keyboard, "");
        noOnline.AddRaw(LocalPlayerMode.Controller, "");
        Assert.Equal(2, noOnline.ModesFor(1).Length);
        Assert.False(noOnline.SetMode(1, LocalPlayerMode.Online));
    }

    [Fact]
    public void LeavingKeyboardForOnline_DoesNotForceKeyboardOntoControllers()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, true);
        m.AddRaw(LocalPlayerMode.Controller, "");
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        m.AddRaw(LocalPlayerMode.Controller, "");
        Assert.True(m.SetMode(1, LocalPlayerMode.Online));
        Assert.Equal(LocalPlayerMode.Online, m[1].Mode);
        Assert.Equal(LocalPlayerMode.Controller, m[0].Mode);
        Assert.Equal(LocalPlayerMode.Controller, m[2].Mode);
        Assert.Equal(-1, m.KeyboardHolder);
    }

    [Fact]
    public void TryBind_RejectsAGamepadAlreadyBoundToAnotherPlayer()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, false);
        m.AddRaw(LocalPlayerMode.Controller, "I:aaa");
        m.AddRaw(LocalPlayerMode.Controller, "");
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        Assert.Equal(0, m.TryBind(1, "I:aaa"));
        Assert.Equal("", m[1].JoystickKey);
        Assert.Equal(-1, m.TryBind(1, "I:bbb"));
        Assert.Equal("I:bbb", m[1].JoystickKey);
        Assert.Equal(-1, m.TryBind(1, "I:bbb")); // rebinding the same pad to the same player is fine
    }

    [Fact]
    public void TryBind_IgnoresKeyboardRowsAndStaleKeys()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, false);
        m.AddRaw(LocalPlayerMode.Controller, "");
        m.AddRaw(LocalPlayerMode.Keyboard, "I:old"); // stale key of a keyboard row does not block the pad
        Assert.Equal(-1, m.TryBind(0, "I:old"));
        Assert.Equal(-2, m.TryBind(1, "I:zzz")); // not a controller row
        Assert.Equal(-2, m.TryBind(0, ""));
    }

    [Fact]
    public void Normalize_FixesLoadedConfigurations()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, true);
        m.AddRaw(LocalPlayerMode.Online, "");
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        m.AddRaw(LocalPlayerMode.Controller, "I:a");
        m.Normalize();
        Assert.Equal(LocalPlayerMode.Controller, m[0].Mode); // the first player cannot be online
        Assert.Equal(LocalPlayerMode.Keyboard, m[1].Mode);
        Assert.Equal(LocalPlayerMode.Controller, m[2].Mode);

        LocalPlayerListModel noKeyboard = new LocalPlayerListModel(1, false);
        noKeyboard.AddRaw(LocalPlayerMode.Controller, "I:x");
        noKeyboard.AddRaw(LocalPlayerMode.Controller, "I:a");
        noKeyboard.AddRaw(LocalPlayerMode.Controller, "I:a");
        noKeyboard.Normalize();
        Assert.Equal(LocalPlayerMode.Controller, noKeyboard[0].Mode);
        Assert.Equal(-1, noKeyboard.KeyboardHolder);
        Assert.Equal("I:a", noKeyboard[1].JoystickKey);
        Assert.Equal("", noKeyboard[2].JoystickKey); // a gamepad cannot be bound twice
    }

    [Fact]
    public void AssignPadSlots_PrefersTheConnectedOrder_AndAvoidsCollisions()
    {
        bool[] isController = { true, false, true, true };
        int[] pads = LocalPlayerListModel.AssignPadSlots(isController, new[] { 2, -1, 2, -1 }, null);
        Assert.Equal(new[] { 2, -1, 0, 1 }, pads);

        int[] reserved = LocalPlayerListModel.AssignPadSlots(new[] { true, true }, new[] { 0, -1 }, new[] { 1, -1, -1, -1 });
        Assert.Equal(new[] { 0, 2 }, reserved);
    }

    [Fact]
    public void Skip_OnlyAfterFirstRow_DoesNotForceKeyboardOntoControllers()
    {
        LocalPlayerListModel m = new LocalPlayerListModel(1, true, true);
        m.AddRaw(LocalPlayerMode.Controller, "I:a");
        m.AddRaw(LocalPlayerMode.Keyboard, "");
        m.AddRaw(LocalPlayerMode.Controller, "I:b");
        m.Normalize();

        Assert.False(m.SetMode(0, LocalPlayerMode.Skip));
        Assert.Equal(4, m.ModesFor(1).Length);
        Assert.True(m.SetMode(1, LocalPlayerMode.Skip));
        Assert.Equal(LocalPlayerMode.Skip, m[1].Mode);
        Assert.Equal(2, m.LocalCount);
        Assert.Equal(LocalPlayerMode.Controller, m[0].Mode);
        Assert.Equal(LocalPlayerMode.Controller, m[2].Mode);
        Assert.Equal(-1, m.KeyboardHolder);
    }
}
