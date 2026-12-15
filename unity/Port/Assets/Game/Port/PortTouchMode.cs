using UnityEngine;

// Android port: who drives the game -- a finger or a physical device.
//
// The touch layer draws nothing and maps nothing while a physical device is in use:
//
//   * a connected gamepad (the pad backend sees it without waiting for its first button);
//   * a keyboard key, mouse button, wheel tick or a real pointer move. None of those can
//     come from the glass: a touch is always visible in Input.touchCount on the same frame.
//
// A connected pad wins over the glass: no tap brings the touch controls back while one is
// attached, because a pad player tapping a puzzle or a lock must not see the stick and
// buttons flash over the screen. Without a pad, a finger still switches back at once, so
// Auto is never a trap. Keyboard and mouse keep switching on activity: Android offers no
// reliable "a keyboard is attached" signal, and none of them can come from the glass.
// The two forced modes in the main menu (PortMenu) override the detection: a pad or a
// mouse can stay connected while the player still wants the touch UI (force touch), or a
// phone can run with no touch layer at all (force off).
public static class PortTouchMode
{
    public const int Auto = 0;
    public const int ForceTouch = 1;
    public const int ForceOff = 2;

    private static bool physical;
    private static Vector3 lastMouse;
    private static bool hasLastMouse;
    private static float touchAt = -99f;

    /// <summary>True when Auto is in physical-device mode: a pad is attached, or the last input was physical.</summary>
    public static bool Physical { get { return physical; } }

    public static bool AllowsTouch(PortTouchConfig config)
    {
        if (config == null)
        {
            return false;
        }
        switch (config.touchMode)
        {
            case ForceTouch:
                return true;
            case ForceOff:
                return false;
            default:
                return !physical;
        }
    }

    public static void Poll(PortTouchConfig config)
    {
        if (config != null && config.touchMode != Auto)
        {
            physical = config.touchMode == ForceOff;
            return;
        }

        // A connected pad is physical even before its first button: its own cursor and
        // menu bindings are live, and two pointers on screen would fight each other.
        // Presence wins over a finger: a pad player may tap the glass to type a code or
        // pick a lock, and that tap must not bring the on-screen stick and buttons back.
        //
        // On Android the Java bridge scans InputDevice and is authoritative. Unity's own
        // joystick list keeps a disconnected pad until something refreshes it, so trusting
        // it here would leave the touch layer hidden after an unplug. Outside Android (or
        // if the bridge failed) that list is all there is.
        bool pad = Application.platform == RuntimePlatform.Android && PortPad.Available
            ? PortPad.Attached()
            : PortPad.Attached() || Input.GetJoystickNames().Length > 0;
        if (pad)
        {
            physical = true;
            // The tap moves the emulated mouse; remember where it is so a later frame
            // without the pad does not mistake that motion for a physical mouse.
            lastMouse = Input.mousePosition;
            hasLastMouse = true;
            return;
        }

        if (Input.touchCount > 0)
        {
            physical = false;
            touchAt = Time.unscaledTime;
            // A touch moves the emulated mouse too; remember where it is so the next
            // frame does not mistake that motion for a physical mouse.
            lastMouse = Input.mousePosition;
            hasLastMouse = true;
            return;
        }

        // Unity can echo the last touch as an emulated mouse press or move a frame later,
        // after touchCount is already 0. That echo must not count as a physical device, or
        // the tap that is meant to bring the touch layer back would immediately hide it
        // again. A real mouse or key keeps working from the next event on.
        if (Time.unscaledTime - touchAt < 0.5f)
        {
            physical = false;
            lastMouse = Input.mousePosition;
            hasLastMouse = true;
            return;
        }

        // Keyboard, mouse buttons and the wheel with no finger on the glass. The buttons
        // are checked on the press edge, not held: Unity's touch-to-mouse emulation can
        // leave GetMouseButton(0) down after a finger that switched the layer back on.
        if (Input.anyKeyDown || Input.mouseScrollDelta.sqrMagnitude > 0f
            || Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
        {
            physical = true;
        }

        Vector3 mouse = Input.mousePosition;
        if (!hasLastMouse)
        {
            lastMouse = mouse;
            hasLastMouse = true;
        }
        else if (mouse != lastMouse)
        {
            lastMouse = mouse;
            // On Android mousePresent is also true for the touchscreen's emulated mouse,
            // but a touch was handled above, so a move here means a real pointer.
            if (Input.mousePresent)
            {
                physical = true;
            }
        }
    }
}
