using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

// Android port: what the gamepad mod needs from the platform, plus a trace of what it
// makes of a press.
//
// The mod replaces the EventSystem's BaseInput with its own PadBaseInput. That class does
// not override mousePresent, and StandaloneInputModule skips every pointer event while it
// is false -- on a phone it is false, so the mod's pointer would hover and click into
// nothing. The player's Harmony shim applies no patches at runtime, so the override is
// baked into the mod at conversion time instead: tools/modconv/PadBaseInputSupport.cs.
//
// Everything else the mod needs it already does for itself once it is active. The trace
// below is the instrument that shows whether it is.

// Reads the mod's own input state once a frame and writes a line only when it changes, so a
// press can be compared with what the player actually did. Nothing here drives anything:
// it is the instrument, not a fix. Remove it once presses behave.
//
// The phone's logcat ring is 256 KB and the system fills it in seconds, so the evidence goes
// to persistentDataPath/padtrace.log instead: this class writes its own lines there and
// mirrors the mod's log messages, and PortPadBridge appends the raw key events to the same
// directory. Pull it after a session with `adb pull`.
public sealed class PadTrace : MonoBehaviour
{
    private static readonly bool Enabled = true;

    private static readonly string[] Tags =
    {
        "PadTrace", "PortPad", "PortGamepadFixes", "Gamepad Support", "resolve failed",
        "com.asserto",
    };

    private static FieldInfo _buttons;
    private static FieldInfo _prevButtons;
    private static FieldInfo _owns;
    private static FieldInfo _position;
    private static FieldInfo _actions;
    private static FieldInfo _carry;
    private static FieldInfo _aim;
    private static FieldInfo _active;
    private static FieldInfo _sdl;
    private static FieldInfo _connected;
    private static Type _pluginType;

    private static bool _installed;
    private static string _path;
    private static bool _probed;

    private int _last = -1;

    private static string _lastLog;
    private static int _lastLogFrame;
    private static int _repeats;

    // Subscribed before any plugin exists: a plugin whose Awake throws is logged by Unity,
    // and the exception is the only evidence of why it never became active. AfterSceneLoad
    // is far too late for that -- the bootstrap runs at BeforeSceneLoad.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void EarlyInstall()
    {
        if (!Enabled || Application.platform != RuntimePlatform.Android)
        {
            return;
        }
        try
        {
            _path = System.IO.Path.Combine(Application.persistentDataPath, "padtrace.log");
            System.IO.File.AppendAllText(_path, "# early trace " + DateTime.Now.ToString("u") + "\n");
        }
        catch (Exception)
        {
            _path = null;
        }
        // The mods save their config in Awake, which runs at BeforeSceneLoad; on Android
        // the external files directory can still be unmounted at that point.
        try
        {
            System.IO.Directory.CreateDirectory(
                System.IO.Path.Combine(Application.persistentDataPath, "BepInEx", "config"));
        }
        catch (Exception)
        {
        }
        Application.logMessageReceived += OnLog;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (!Enabled || Application.platform != RuntimePlatform.Android)
        {
            return;
        }
        if (_path == null)
        {
            _path = System.IO.Path.Combine(Application.persistentDataPath, "padtrace.log");
        }
        try
        {
            // Append, never truncate: PortPadBridge already started this file before Unity
            // loaded and may have logged keys pressed during startup.
            System.IO.File.AppendAllText(_path, "# game trace " + DateTime.Now.ToString("u") + "\n");
        }
        catch (Exception)
        {
        }
        GameObject go = new GameObject("PadTrace");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.AddComponent<PadTrace>();
    }

    private static void OnLog(string condition, string stack, LogType type)
    {
        if (string.IsNullOrEmpty(condition))
        {
            return;
        }
        // Warnings and errors are evidence even without a tag: an exception in a mod's
        // Awake is logged by Unity itself, before the mod's own logger exists.
        if (type != LogType.Log)
        {
            // QoL's Windows-only cursor driver throws once a frame; collapsing the repeat
            // keeps the file readable without hiding the first occurrence.
            WriteLog(type + ": " + condition + Indent(stack), condition);
            return;
        }
        for (int i = 0; i < Tags.Length; i++)
        {
            if (condition.IndexOf(Tags[i], StringComparison.Ordinal) >= 0)
            {
                WriteLog(type + ": " + condition, condition);
                return;
            }
        }
    }

    private static void WriteLog(string line, string key)
    {
        if (key == _lastLog && Time.frameCount - _lastLogFrame < 300)
        {
            _repeats++;
            return;
        }
        FlushRepeats();
        _lastLog = key;
        _lastLogFrame = Time.frameCount;
        Write(line);
    }

    private static void FlushRepeats()
    {
        if (_repeats > 0)
        {
            Write("  (previous message repeated " + _repeats + " more time(s))");
            _repeats = 0;
        }
    }

    private static string Indent(string stack)
    {
        if (string.IsNullOrEmpty(stack))
        {
            return string.Empty;
        }
        return "\n  " + stack.Replace("\n", "\n  ").TrimEnd();
    }

    private static void Write(string line)
    {
        if (_path == null)
        {
            return;
        }
        try
        {
            System.IO.File.AppendAllText(_path, Time.frameCount + " " + line + "\n");
        }
        catch (Exception)
        {
            _path = null;
        }
    }

    private void Update()
    {
        // Deliberately does not resolve the mod's input: the trace must not change the order
        // in which the game and the mod run, or it would hide the very thing it measures.
        if (!ResolveFields())
        {
            return;
        }
        if (Time.frameCount % 120 == 0)
        {
            State();
        }
        int buttons = (ushort)_buttons.GetValue(null);
        if (buttons == _last)
        {
            return;
        }
        _last = buttons;
        int previous = (ushort)_prevButtons.GetValue(null);
        string actions = Actions();
        bool owns = (bool)_owns.GetValue(null);
        Vector2 position = (Vector2)_position.GetValue(null);
        string carry = _carry == null ? "?" : _carry.GetValue(null).ToString();
        bool aim = _aim != null && (bool)_aim.GetValue(null);
        PlayerCamera camera = PlayerCamera.main;
        string drag = camera == null || camera.dragItem == null
            ? "-" : camera.dragItem.gameObject.name;
        bool wound = camera != null && camera.woundView != null && camera.woundView.activeSelf;
        bool minigame = MinigameBase.main != null && MinigameBase.main.currentMinigame != null;
        Write($"buttons 0x{previous:X4} -> 0x{buttons:X4} {Names(buttons)}" +
              $" actions=[{actions}] carry={carry} aim={aim} owns={owns}" +
              $" pos={position.x:0},{position.y:0} drag={drag} wound={wound} minigame={minigame}");
    }

    private void State()
    {
        bool active = false;
        bool found = false;
        try
        {
            if (_active != null && _pluginType != null)
            {
                UnityEngine.Object plugin = UnityEngine.Object.FindObjectOfType(_pluginType);
                found = plugin != null;
                if (found)
                {
                    active = (bool)_active.GetValue(plugin);
                }
            }
        }
        catch (Exception)
        {
        }
        bool sdl = _sdl != null && (bool)_sdl.GetValue(null);
        bool connected = _connected != null && (bool)_connected.GetValue(null);
        int buttons = (ushort)_buttons.GetValue(null);
        bool aim = _aim != null && (bool)_aim.GetValue(null);
        bool owns = (bool)_owns.GetValue(null);
        Write($"state active={active} found={found} sdl={sdl} connected={connected}" +
              $" aim={aim} owns={owns} buttons=0x{buttons:X4} {Probe()}");
    }

    // Everything here is a read: a probe that drove the mod would hide the fault it looks for.
    private static string Probe()
    {
        string comps;
        try
        {
            GameObject mods = GameObject.Find("PortMods");
            if (mods == null)
            {
                comps = "mods=missing";
            }
            else
            {
                Component[] list = mods.GetComponents<Component>();
                List<string> names = new List<string>();
                for (int i = 0; i < list.Length; i++)
                {
                    names.Add(list[i] == null ? "null" : list[i].GetType().Name);
                }
                comps = "mods=" + string.Join(",", names.ToArray());
            }
        }
        catch (Exception e)
        {
            comps = "mods=?" + e.GetType().Name;
        }
        string bridge;
        try
        {
            bridge = $"pad count={PortPad.JoystickCount()} attached={PortPad.Attached()}" +
                     $" name={System.Runtime.InteropServices.Marshal.PtrToStringAnsi(PortPad.NamePointer())}";
        }
        catch (Exception e)
        {
            bridge = "pad !" + e.GetType().Name + ": " + e.Message;
        }
        // Once: proves whether the directory the mod's config Save failed on is writable
        // later in the same process.
        if (!_probed)
        {
            _probed = true;
            try
            {
                string dir = System.IO.Path.Combine(
                    Application.persistentDataPath, "BepInEx", "config");
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(dir, "port-probe.txt"), DateTime.Now.ToString("u"));
                bridge += " cfgwrite=ok";
            }
            catch (Exception e)
            {
                bridge += " cfgwrite=!" + e.GetType().Name + ": " + e.Message;
            }
        }
        return comps + " " + bridge;
    }

    private string Actions()
    {
        if (_actions == null)
        {
            return "?";
        }
        if (!(_actions.GetValue(null) is IEnumerable list))
        {
            return "?";
        }
        List<string> names = new List<string>();
        foreach (object item in list)
        {
            names.Add(item as string ?? "?");
        }
        return string.Join(",", names.ToArray());
    }

    private static string Names(int buttons)
    {
        string[] bits = { "dpad", "dpad", "dpad", "dpad", "start", "back", "l3", "r3",
                          "lb", "rb", "-", "-", "a", "b", "x", "y" };
        List<string> names = new List<string>();
        for (int i = 0; i < bits.Length; i++)
        {
            if ((buttons & (1 << i)) != 0 && bits[i] != "-")
            {
                names.Add(bits[i]);
            }
        }
        return names.Count == 0 ? "none" : string.Join("+", names.ToArray());
    }

    private static bool ResolveFields()
    {
        if (_installed)
        {
            return _buttons != null;
        }
        _installed = true;
        Type pad = Type.GetType("GamepadSupport.Pad, GamepadSupport");
        Type cursor = Type.GetType("GamepadSupport.PadCursor, GamepadSupport");
        Type bindings = Type.GetType("GamepadSupport.Bindings, GamepadSupport");
        Type input = Type.GetType("GamepadSupport.PadInput, GamepadSupport");
        _pluginType = Type.GetType("GamepadSupport.Plugin, GamepadSupport");
        if (pad == null || cursor == null || bindings == null)
        {
            return false;
        }
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        _buttons = pad.GetField("Buttons", any);
        _prevButtons = pad.GetField("PrevButtons", any);
        _owns = cursor.GetField("Owns", any);
        _position = cursor.GetField("Position", any);
        _aim = cursor.GetField("AimMode", any);
        _actions = bindings.GetField("_cur", any);
        _carry = bindings.GetField("_carry", any);
        _sdl = input?.GetField("_sdl", any);
        _connected = pad.GetField("Connected", any);
        _active = _pluginType?.GetField("_active", instance);
        return _buttons != null && _prevButtons != null && _owns != null &&
               _position != null && _actions != null;
    }
}
