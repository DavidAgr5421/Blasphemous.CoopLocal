using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Keyboard + gamepad navigation for the online join menus (main-menu context: any of the first pads navigates).
/// Gamepad directions are held states, so they fire once on press and then auto-repeat while held.
/// </summary>
internal sealed class CoopMenuNav
{
    internal bool Up, Down, Left, Right, Confirm, Cancel;
    /// <summary>True when the confirm came from Enter (keyboard); the name field only starts typing from the keyboard.</summary>
    internal bool ConfirmFromKeyboard;

    private int heldDir = -1;      // 0 up, 1 down, 2 left, 3 right
    private float repeatAt;

    private const float FirstRepeat = 0.38f, NextRepeat = 0.14f;

    internal void Read()
    {
        bool kUp = Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W);
        bool kDown = Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S);
        bool kLeft = Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A);
        bool kRight = Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D);
        ConfirmFromKeyboard = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
        bool kCancel = Input.GetKeyDown(KeyCode.Escape);

        Rewired.Joystick p1 = Player2Pad.P1Pad;
        Rewired.Joystick p2 = Player2Pad.Pad;
        int dir = -1;
        if (Player2Pad.GetUp(p1) || Player2Pad.GetUp(p2)) dir = 0;
        else if (Player2Pad.GetDown(p1) || Player2Pad.GetDown(p2)) dir = 1;
        else if (Player2Pad.GetLeft(p1) || Player2Pad.GetLeft(p2)) dir = 2;
        else if (Player2Pad.GetRight(p1) || Player2Pad.GetRight(p2)) dir = 3;

        bool fire = false;
        float now = Time.unscaledTime;
        if (dir < 0) heldDir = -1;
        else if (dir != heldDir) { heldDir = dir; fire = true; repeatAt = now + FirstRepeat; }
        else if (now >= repeatAt) { fire = true; repeatAt = now + NextRepeat; }

        Up = kUp || (fire && dir == 0);
        Down = kDown || (fire && dir == 1);
        Left = kLeft || (fire && dir == 2);
        Right = kRight || (fire && dir == 3);
        Confirm = ConfirmFromKeyboard || (p1 != null && Player2Pad.GetSelectDown(p1)) || (p2 != null && p2 != p1 && Player2Pad.GetSelectDown(p2));
        Cancel = kCancel || (p1 != null && Player2Pad.GetCancelDown(p1)) || (p2 != null && p2 != p1 && Player2Pad.GetCancelDown(p2));
    }

    /// <summary>Forget the held direction (e.g. after a page change) so a still-held stick does not skip rows.</summary>
    internal void Reset() { repeatAt = Time.unscaledTime + FirstRepeat; }
}
