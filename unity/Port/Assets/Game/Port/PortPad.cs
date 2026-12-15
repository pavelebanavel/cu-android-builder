using System;
using System.Runtime.InteropServices;
using UnityEngine;

// Android port: the managed half of GamepadSupport's pad backend.
//
// The mod ships two backends, XInput (Windows) and SDL2 (desktop), and neither library
// exists on Android. tools/modconv/SdlPadSupport.cs rewrites the bodies of SdlPad's
// P/Invokes to call the methods below, so the mod's own SDL code path runs unchanged:
// its axis mapping, deadzones, bindings, menu navigation and rumble shaping all stay the
// mod's, and only the platform seam is replaced.
//
// Everything here forwards to com.pavelebanavel.ports.PortPadBridge, the Java side that reads
// the gamepad events Android already delivers to the activity. Android normalises every
// pad it recognises onto the same axis and key codes, so one mapping covers Xbox,
// DualShock, Switch Pro and generic HID controllers.
//
// Rumble goes to the phone's vibrator: its motor is far stronger than a pad's, and a
// pad's own motors are not reachable below Android 12 anyway.
public static class PortPad
{
    private const string BridgeClass = "com.pavlevan.ports.PortPadBridge";

    private static AndroidJavaClass _bridge;
    private static bool _unavailable;

    private static string _name;
    private static IntPtr _namePointer;

    // -1 unknown, 0 no motor, 1 motor. The motor cannot appear or disappear at runtime.
    private static int _vibrator = -1;
    // Last logged gate state, so a toggle writes one line instead of one per frame.
    private static int _rumbleLogged = -1;

    /// <summary>Lazily binds the Java bridge; returns null when this is not Android.</summary>
    private static AndroidJavaClass Bridge
    {
        get
        {
            if (_bridge != null)
            {
                return _bridge;
            }
            if (_unavailable)
            {
                return null;
            }
            try
            {
                if (Application.platform != RuntimePlatform.Android)
                {
                    _unavailable = true;
                    return null;
                }
                _bridge = new AndroidJavaClass(BridgeClass);
            }
            catch (Exception e)
            {
                _unavailable = true;
                Debug.LogWarning("[PortPad] bridge unavailable: " + e.Message);
            }
            return _bridge;
        }
    }

    // ---- SDL_GameController / SDL_Joystick, as SdlPad sees them -------------------

    /// <summary>SDL_Init: nothing to set up, the activity already feeds the bridge.</summary>
    public static int Init()
    {
        Refresh();
        return 0;
    }

    /// <summary>SDL_NumJoysticks and SDL_IsGameController.</summary>
    public static int JoystickCount()
    {
        return HasPad() ? 1 : 0;
    }

    /// <summary>SDL_GameControllerOpen / SDL_JoystickOpen: any non-zero token will do.</summary>
    public static IntPtr Handle()
    {
        return HasPad() ? new IntPtr(1) : IntPtr.Zero;
    }

    /// <summary>SDL_GameControllerName: ANSI bytes, as the mod's Marshal.PtrToStringAnsi wants.</summary>
    public static IntPtr NamePointer()
    {
        string name = CallString("name");
        if (string.IsNullOrEmpty(name))
        {
            name = "gamepad";
        }
        if (_namePointer == IntPtr.Zero || !string.Equals(_name, name, StringComparison.Ordinal))
        {
            if (_namePointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_namePointer);
            }
            _name = name;
            _namePointer = Marshal.StringToHGlobalAnsi(name);
        }
        return _namePointer;
    }

    /// <summary>SDL_GameControllerUpdate / SDL_JoystickUpdate: re-scans for a pad.</summary>
    public static void Refresh()
    {
        Call("refresh");
    }

    /// <summary>SDL_GameControllerGetButton, by SDL's button index.</summary>
    public static bool Button(int sdl)
    {
        return CallBool("button", sdl);
    }

    /// <summary>SDL_GameControllerGetAxis, by SDL's axis index, -32768..32767.</summary>
    public static int Axis(int sdl)
    {
        return CallInt("axis", sdl);
    }

    /// <summary>SDL_JoystickGetAxis, used only by the mod's calibration sweep.</summary>
    public static int RawAxis(int sdl)
    {
        return CallInt("rawAxis", sdl);
    }

    /// <summary>True when the Android bridge is present and usable.</summary>
    public static bool Available { get { return Bridge != null; } }

    /// <summary>SDL_GameControllerGetAttached.</summary>
    public static bool Attached()
    {
        return HasPad();
    }

    /// <summary>SDL_JoystickNumAxes.</summary>
    public static int AxisCount()
    {
        return CallInt("axisCount");
    }

    /// <summary>SDL_JoystickNumButtons.</summary>
    public static int ButtonCount()
    {
        return CallInt("buttonCount");
    }

    /// <summary>SDL_GameControllerGetBindForAxis: 0 keeps the mod's analog-trigger path.</summary>
    public static int BindType(int sdl)
    {
        return 0;
    }

    /// <summary>
    /// SDL_GameControllerRumble. Motors arrive already scaled to 0..65535. The motor that
    /// plays the rumble belongs to the phone, so this works with or without a pad; a
    /// device with no motor, or one where Port Settings forced vibration off, gets a zero.
    /// </summary>
    public static int Rumble(ushort low, ushort high)
    {
        bool allowed = RumbleAllowed;
        if (_rumbleLogged != (allowed ? 1 : 0))
        {
            _rumbleLogged = allowed ? 1 : 0;
            Debug.Log("[PortPad] rumble " + (allowed ? "allowed" : "muted")
                + " (vibrator=" + (HasVibrator() ? "yes" : "no") + ")");
        }
        if (!allowed)
        {
            low = 0;
            high = 0;
        }
        AndroidJavaClass bridge = Bridge;
        if (bridge == null)
        {
            return -1;
        }
        try
        {
            bridge.CallStatic("rumble", low / 65535f, high / 65535f);
            return 0;
        }
        catch (Exception e)
        {
            Disable(e);
            return -1;
        }
    }

    /// <summary>
    /// GamepadSupport's rumble writer, bound by modconv in place of its SDL one.
    /// SdlPad.Write bails while no controller is open; here the pad is irrelevant,
    /// because the motor that plays the rumble is the phone's.
    /// </summary>
    public static bool WriteRumble(int slot, float low, float high)
    {
        Rumble((ushort)(Mathf.Clamp01(low) * 65535f),
               (ushort)(Mathf.Clamp01(high) * 65535f));
        return RumbleAllowed;
    }

    /// <summary>Stop the motor now, e.g. when Port Settings turns vibration off.</summary>
    public static void MuteRumble()
    {
        Rumble(0, 0);
    }

    /// <summary>
    /// True when this device has a vibration motor. The platform answers, not the pad:
    /// a phone with a motor must rumble with no controller attached, and a Chromebook
    /// without one must stay silent.
    /// </summary>
    public static bool HasVibrator()
    {
        if (_vibrator < 0)
        {
            if (Bridge == null)
            {
                return false;
            }
            _vibrator = CallBool("hasVibrator") ? 1 : 0;
        }
        return _vibrator == 1;
    }

    /// <summary>
    /// The port's rumble gate: a motor must exist and Port Settings must not have forced
    /// vibration off. GamepadSupport's own Rumble setting is checked by the mod first.
    /// </summary>
    public static bool RumbleAllowed
    {
        get
        {
            if (!HasVibrator())
            {
                return false;
            }
            PortTouchConfig config = PortTouchControls.Config;
            if (config == null)
            {
                config = PortTouchSkin.LoadConfig(null);
                PortTouchControls.Config = config;
            }
            return !config.forceVibrationOff;
        }
    }

    // ---- plumbing ----------------------------------------------------------------

    private static bool HasPad()
    {
        return CallBool("hasPad");
    }

    private static void Call(string method, params object[] args)
    {
        AndroidJavaClass bridge = Bridge;
        if (bridge == null)
        {
            return;
        }
        try
        {
            bridge.CallStatic(method, args);
        }
        catch (Exception e)
        {
            Disable(e);
        }
    }

    private static bool CallBool(string method, params object[] args)
    {
        AndroidJavaClass bridge = Bridge;
        if (bridge == null)
        {
            return false;
        }
        try
        {
            return bridge.CallStatic<bool>(method, args);
        }
        catch (Exception e)
        {
            Disable(e);
            return false;
        }
    }

    private static int CallInt(string method, params object[] args)
    {
        AndroidJavaClass bridge = Bridge;
        if (bridge == null)
        {
            return 0;
        }
        try
        {
            return bridge.CallStatic<int>(method, args);
        }
        catch (Exception e)
        {
            Disable(e);
            return 0;
        }
    }

    private static string CallString(string method, params object[] args)
    {
        AndroidJavaClass bridge = Bridge;
        if (bridge == null)
        {
            return null;
        }
        try
        {
            return bridge.CallStatic<string>(method, args);
        }
        catch (Exception e)
        {
            Disable(e);
            return null;
        }
    }

    // A bridge that throws is not going to start working on the next frame; failing once
    // and staying quiet keeps a broken build from filling the log at 60 lines a second.
    private static void Disable(Exception e)
    {
        if (_unavailable)
        {
            return;
        }
        _unavailable = true;
        Debug.LogWarning("[PortPad] disabled after: " + e);
    }
}
