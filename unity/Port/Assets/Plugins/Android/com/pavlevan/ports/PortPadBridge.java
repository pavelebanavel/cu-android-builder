package com.pavlevan.ports;

import android.content.Context;
import android.os.Build;
import android.os.SystemClock;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.util.Log;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;

/**
 * The Android half of GamepadSupport's pad backend.
 *
 * That mod ships two backends: XInput (Windows) and SDL2 (desktop). Neither exists on
 * Android, so modconv replaces the bodies of SdlPad's P/Invokes with calls into PortPad,
 * which forwards here. Everything above that seam -- axis mapping, deadzones, bindings,
 * menu navigation, rumble shaping -- stays the mod's own code, so its options keep working.
 *
 * Values come from the events Android already delivers to the activity. Android normalises
 * every gamepad it recognises onto the same axis and key codes, so one mapping covers Xbox,
 * DualShock, Switch Pro and generic HID pads.
 *
 * Rumble goes to the phone's vibrator on purpose: on a phone its motor is far stronger than
 * the pad's. InputDevice.getVibrator() (a pad's own motors) only exists from Android 12, so
 * it is not used here.
 */
public final class PortPadBridge
{
    /** Axes we sample on every motion event. */
    private static final int[] WATCH_AXES = {
        MotionEvent.AXIS_X, MotionEvent.AXIS_Y,
        MotionEvent.AXIS_Z, MotionEvent.AXIS_RZ,
        MotionEvent.AXIS_RX, MotionEvent.AXIS_RY,
        MotionEvent.AXIS_HAT_X, MotionEvent.AXIS_HAT_Y,
        MotionEvent.AXIS_LTRIGGER, MotionEvent.AXIS_RTRIGGER,
        MotionEvent.AXIS_GAS, MotionEvent.AXIS_BRAKE,
    };

    private static final int MAX_AXIS = 64;      // InputDevice axis constants stop at 47
    private static final int MAX_KEY = 256;      // every keycode we map is below this

    /** How long a pad may be missing from a scan before its state is dropped. */
    private static final long GONE_AFTER_MS = 1500L;

    private static final float[] raw = new float[MAX_AXIS];
    private static final boolean[] hasAxis = new boolean[MAX_AXIS];
    private static final float[] axisMin = new float[MAX_AXIS];
    private static final float[] axisMax = new float[MAX_AXIS];
    private static final boolean[] keys = new boolean[MAX_KEY];

    private static int deviceId = -1;
    private static String deviceName = "none";
    private static long lastScan;
    private static long lastSeen;

    private static Vibrator vibrator;
    private static boolean vibrating;
    private static long lastRumble;
    private static float lastAmp;
    private static boolean rumbleTraced;

    /** True when the motor rounds every requested amplitude up to full power. */
    private static Boolean softHaptics;
    /** The amplitude of the previous rumble call, for the soft profile's onset test. */
    private static float softInputAmp;

    /** Below this the soft profile stays quiet; the mod's own floor (0.05) is inaudible
     *  on a motor that can only play full power. */
    private static final float SOFT_FLOOR = 0.10f;
    /** A jump this large between two calls is a new hit, not the tail of the last one. */
    private static final float SOFT_EDGE = 0.12f;

    /** Where key events are appended, so the evidence survives the logcat ring buffer. */
    private static java.io.File traceFile;

    private PortPadBridge()
    {
    }

    /** Called from the activity's onCreate: without a Context there is no vibrator. */
    public static void init(Context context)
    {
        if (context != null && vibrator == null)
        {
            vibrator = (Vibrator) context.getSystemService(Context.VIBRATOR_SERVICE);
        }
        if (context != null && traceFile == null)
        {
            java.io.File dir = context.getExternalFilesDir(null);
            if (dir != null)
            {
                traceFile = new java.io.File(dir, "padtrace.log");
                // One session, one file. This runs before Unity loads, so truncating here
                // keeps keys pressed during startup; the game side appends its header later.
                try (java.io.FileWriter writer = new java.io.FileWriter(traceFile, false))
                {
                    writer.write("# pad trace " + new java.util.Date() + "\n");
                }
                catch (Exception ignored)
                {
                }
            }
        }
        refresh();
    }

    /**
     * Key events go to the same padtrace.log the game side writes: the phone's logcat ring is
     * 256 KB and the system fills it in seconds, so logcat alone loses the evidence.
     */
    private static void trace(String line)
    {
        Log.i("PortPad", line);
        if (traceFile == null)
        {
            return;
        }
        try (java.io.FileWriter writer = new java.io.FileWriter(traceFile, true))
        {
            writer.write(SystemClock.uptimeMillis() + " pad: " + line + "\n");
        }
        catch (Exception ignored)
        {
        }
    }

    /** Re-scans for a connected pad. Throttled: this runs from the mod's per-frame poll. */
    public static void refresh()
    {
        long now = SystemClock.uptimeMillis();
        if (now - lastScan < 400L)
        {
            return;
        }
        lastScan = now;

        InputDevice found = null;
        for (int id : InputDevice.getDeviceIds())
        {
            InputDevice device = InputDevice.getDevice(id);
            if (device == null || !isPadSource(device.getSources()))
            {
                continue;
            }
            // A joystick source without a stick is some virtual device; ignore it.
            if (device.getMotionRange(MotionEvent.AXIS_X) == null)
            {
                continue;
            }
            found = device;
            lastSeen = now;
            if (id != deviceId)
            {
                adopt(device, id);
            }
            break;
        }

        // A USB pad can drop off the bus for a moment while the screen dims or the port is
        // re-enumerated. Believing that single scan would report every held button released
        // for a frame, which is enough for the mod to cancel a drag and for the game to see
        // a key-up it never got. Only call it gone once it has stayed gone.
        if (found == null && deviceId >= 0 && now - lastSeen > GONE_AFTER_MS)
        {
            deviceId = -1;
            deviceName = "none";
            clearState();
        }
    }

    public static boolean hasPad()
    {
        refresh();
        return deviceId >= 0;
    }

    /** True when this device has a vibration motor; false on a Chromebook or TV box. */
    public static boolean hasVibrator()
    {
        Vibrator v = vibrator;
        return v != null && v.hasVibrator();
    }

    public static String name()
    {
        return deviceName;
    }

    public static int axisCount()
    {
        return 6;
    }

    public static int buttonCount()
    {
        return 15;
    }

    /** SDL_GameControllerGetButton: the mod asks with SDL's button indices. */
    public static boolean button(int sdl)
    {
        switch (sdl)
        {
            case 0: return key(KeyEvent.KEYCODE_BUTTON_A);
            case 1: return key(KeyEvent.KEYCODE_BUTTON_B);
            case 2: return key(KeyEvent.KEYCODE_BUTTON_X);
            case 3: return key(KeyEvent.KEYCODE_BUTTON_Y);
            case 4: return key(KeyEvent.KEYCODE_BACK) || key(KeyEvent.KEYCODE_BUTTON_SELECT);
            case 5: return key(KeyEvent.KEYCODE_BUTTON_MODE);
            case 6: return key(KeyEvent.KEYCODE_BUTTON_START);
            case 7: return key(KeyEvent.KEYCODE_BUTTON_THUMBL);
            case 8: return key(KeyEvent.KEYCODE_BUTTON_THUMBR);
            case 9: return key(KeyEvent.KEYCODE_BUTTON_L1);
            case 10: return key(KeyEvent.KEYCODE_BUTTON_R1);
            case 11: return key(KeyEvent.KEYCODE_DPAD_UP) || hat(MotionEvent.AXIS_HAT_Y) < -0.5f;
            case 12: return key(KeyEvent.KEYCODE_DPAD_DOWN) || hat(MotionEvent.AXIS_HAT_Y) > 0.5f;
            case 13: return key(KeyEvent.KEYCODE_DPAD_LEFT) || hat(MotionEvent.AXIS_HAT_X) < -0.5f;
            case 14: return key(KeyEvent.KEYCODE_DPAD_RIGHT) || hat(MotionEvent.AXIS_HAT_X) > 0.5f;
            default: return false;
        }
    }

    /** SDL_GameControllerGetAxis: SDL's axis indices, already scaled to -32768..32767. */
    public static int axis(int sdl)
    {
        switch (sdl)
        {
            case 0: return stick(MotionEvent.AXIS_X);
            case 1: return stick(MotionEvent.AXIS_Y);
            case 2: return hasAxis[MotionEvent.AXIS_RX]
                    ? stick(MotionEvent.AXIS_RX) : stick(MotionEvent.AXIS_Z);
            case 3: return hasAxis[MotionEvent.AXIS_RY]
                    ? stick(MotionEvent.AXIS_RY) : stick(MotionEvent.AXIS_RZ);
            case 4: return trigger(MotionEvent.AXIS_LTRIGGER, MotionEvent.AXIS_BRAKE,
                    KeyEvent.KEYCODE_BUTTON_L2);
            case 5: return trigger(MotionEvent.AXIS_RTRIGGER, MotionEvent.AXIS_GAS,
                    KeyEvent.KEYCODE_BUTTON_R2);
            default: return 0;
        }
    }

    /** SDL_JoystickGetAxis, used only by the mod's calibration sweep. */
    public static int rawAxis(int index)
    {
        return index >= 0 && index < 6 ? axis(index) : 0;
    }

    /** Called from the activity for every joystick/gamepad motion event. */
    static void onGenericMotion(MotionEvent event)
    {
        if (!isPadSource(event.getSource()))
        {
            return;
        }
        int id = event.getDeviceId();
        if (id != deviceId)
        {
            adopt(event.getDevice(), id);
        }
        for (int a : WATCH_AXES)
        {
            if (hasAxis[a])
            {
                raw[a] = event.getAxisValue(a);
            }
        }
    }

    /** Called from the activity for every gamepad key event. */
    static void onKey(KeyEvent event)
    {
        int source = event.getSource();
        boolean fromPad = isPadSource(source)
                || (deviceId >= 0 && (source & InputDevice.SOURCE_DPAD) == InputDevice.SOURCE_DPAD);
        if (!fromPad)
        {
            return;
        }
        int code = event.getKeyCode();
        if (code < 0 || code >= MAX_KEY)
        {
            return;
        }
        if (event.getAction() == KeyEvent.ACTION_DOWN)
        {
            keys[code] = true;
        }
        else if (event.getAction() == KeyEvent.ACTION_UP)
        {
            keys[code] = false;
        }

        // Which physical button arrived, and which SDL index it becomes. Compared with the
        // PadTrace line from the game, this says whether a press was misread here or above.
        int sdl = sdlIndex(code);
        if (sdl >= 0)
        {
            trace("key " + code + " -> sdl " + sdl
                    + " action " + (event.getAction() == KeyEvent.ACTION_DOWN ? "down" : "up")
                    + " repeat " + event.getRepeatCount()
                    + " held " + held());
        }
    }

    /** The keycodes currently down, so a stuck button is visible in the trace. */
    private static String held()
    {
        StringBuilder text = new StringBuilder();
        for (int code = 0; code < MAX_KEY; code++)
        {
            if (keys[code])
            {
                if (text.length() > 0)
                {
                    text.append(',');
                }
                text.append(code);
            }
        }
        return text.toString();
    }

    /** The SDL button index a keycode is reported as, or -1 when the pad does not use it. */
    private static int sdlIndex(int code)
    {
        switch (code)
        {
            case KeyEvent.KEYCODE_BUTTON_A: return 0;
            case KeyEvent.KEYCODE_BUTTON_B: return 1;
            case KeyEvent.KEYCODE_BUTTON_X: return 2;
            case KeyEvent.KEYCODE_BUTTON_Y: return 3;
            case KeyEvent.KEYCODE_BACK:
            case KeyEvent.KEYCODE_BUTTON_SELECT: return 4;
            case KeyEvent.KEYCODE_BUTTON_MODE: return 5;
            case KeyEvent.KEYCODE_BUTTON_START: return 6;
            case KeyEvent.KEYCODE_BUTTON_THUMBL: return 7;
            case KeyEvent.KEYCODE_BUTTON_THUMBR: return 8;
            case KeyEvent.KEYCODE_BUTTON_L1: return 9;
            case KeyEvent.KEYCODE_BUTTON_R1: return 10;
            case KeyEvent.KEYCODE_DPAD_UP: return 11;
            case KeyEvent.KEYCODE_DPAD_DOWN: return 12;
            case KeyEvent.KEYCODE_DPAD_LEFT: return 13;
            case KeyEvent.KEYCODE_DPAD_RIGHT: return 14;
            default: return -1;
        }
    }

    /** Rumble, 0..1 per motor, folded onto the phone's single motor. */
    public static void rumble(float low, float high)
    {
        float amplitude = Math.max(low, high);
        Vibrator v = vibrator;
        boolean ready = v != null && v.hasVibrator();

        if (!rumbleTraced && amplitude >= 0.02f)
        {
            rumbleTraced = true;
            trace("rumble first low=" + low + " high=" + high
                    + " amp=" + amplitude + " vibrator=" + ready);
        }
        if (!ready)
        {
            return;
        }

        if (softHaptics == null)
        {
            // Without amplitude control the HAL plays every non-zero request at full
            // power, so the amplitude the mod sends cannot be honoured; the soft profile
            // turns that into rhythm instead. Rich phones keep the amplitude path.
            softHaptics = Build.VERSION.SDK_INT < Build.VERSION_CODES.O || !v.hasAmplitudeControl();
            trace("haptics profile=" + (softHaptics ? "soft" : "rich")
                    + " sdk=" + Build.VERSION.SDK_INT);
        }

        long now = SystemClock.uptimeMillis();

        if (softHaptics)
        {
            rumbleSoft(v, amplitude, now);
            return;
        }

        if (amplitude < 0.02f)
        {
            if (vibrating)
            {
                v.cancel();
                vibrating = false;
            }
            return;
        }

        // The mod re-sends the decayed value every frame; restarting the motor that often
        // would stutter, so only a real change or a 50 ms refresh gets through.
        if (now - lastRumble < 50L && Math.abs(amplitude - lastAmp) < 0.06f)
        {
            return;
        }
        lastRumble = now;
        lastAmp = amplitude;

        int strength = Math.round(amplitude * 255f);
        if (strength < 1)
        {
            strength = 1;
        }
        else if (strength > 255)
        {
            strength = 255;
        }

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && v.hasAmplitudeControl())
        {
            v.vibrate(VibrationEffect.createOneShot(90L, strength));
        }
        else
        {
            v.vibrate(90L);
        }
        vibrating = true;
    }

    /**
     * The profile for a vibrator without amplitude control. It cannot be quiet, only
     * on or off, so a long one-shot is a buzz. This keeps the pulse short and rations
     * it: one pulse per new hit, and a slow tick while the game holds a rumble. Rhythm
     * carries the intensity the motor cannot: stronger rumble, shorter gaps.
     */
    private static void rumbleSoft(Vibrator v, float amplitude, long now)
    {
        if (amplitude < SOFT_FLOOR)
        {
            if (vibrating)
            {
                v.cancel();
                vibrating = false;
            }
            softInputAmp = 0f;
            return;
        }

        float t = (amplitude - SOFT_FLOOR) / (1f - SOFT_FLOOR);
        long pulse = (long) (40f + 30f * t);
        long period = (long) (300f - 100f * t);

        float previous = softInputAmp;
        softInputAmp = amplitude;

        boolean first = previous < SOFT_FLOOR * 0.5f;
        boolean onset = amplitude >= previous + SOFT_EDGE && amplitude >= previous * 1.6f;
        boolean held = Math.abs(amplitude - previous) < 0.0005f;
        boolean due = now - lastRumble >= period;

        // Even a stream of hits keeps at least this much silence between pulses, so the
        // motor can spin down; without it a fast envelope would turn into the old buzz.
        if (now - lastRumble < 120L)
        {
            return;
        }

        // A decaying tail is one hit already felt: let it fade instead of re-pulsing.
        if (vibrating && !first && !onset && !(held && due))
        {
            return;
        }

        lastRumble = now;
        v.vibrate(pulse);
        vibrating = true;
    }

    private static void adopt(InputDevice device, int id)
    {
        deviceId = id;
        deviceName = device != null && device.getName() != null ? device.getName() : "gamepad";
        clearState();
        if (device == null)
        {
            return;
        }
        for (int a : WATCH_AXES)
        {
            InputDevice.MotionRange range = device.getMotionRange(a);
            if (range == null)
            {
                continue;
            }
            hasAxis[a] = true;
            axisMin[a] = range.getMin();
            axisMax[a] = range.getMax();
        }
    }

    private static void clearState()
    {
        for (int i = 0; i < MAX_AXIS; i++)
        {
            raw[i] = 0f;
            hasAxis[i] = false;
        }
        for (int i = 0; i < MAX_KEY; i++)
        {
            keys[i] = false;
        }
    }

    private static boolean isPadSource(int sources)
    {
        return (sources & InputDevice.SOURCE_GAMEPAD) == InputDevice.SOURCE_GAMEPAD
                || (sources & InputDevice.SOURCE_JOYSTICK) == InputDevice.SOURCE_JOYSTICK;
    }

    private static boolean key(int code)
    {
        return code >= 0 && code < MAX_KEY && keys[code];
    }

    private static float hat(int axis)
    {
        if (!hasAxis[axis])
        {
            return 0f;
        }
        float lo = axisMin[axis];
        float hi = axisMax[axis];
        if (hi - lo < 1e-6f)
        {
            return 0f;
        }
        return (raw[axis] - lo) / (hi - lo) * 2f - 1f;
    }

    private static int stick(int axis)
    {
        float n = hat(axis);
        if (n > 1f)
        {
            n = 1f;
        }
        else if (n < -1f)
        {
            n = -1f;
        }
        return Math.round(n * 32767f);
    }

    private static int trigger(int primary, int secondary, int keyCode)
    {
        int axis = hasAxis[primary] ? primary : (hasAxis[secondary] ? secondary : -1);
        if (axis >= 0)
        {
            float lo = axisMin[axis];
            float hi = axisMax[axis];
            if (hi - lo < 1e-6f)
            {
                return 0;
            }
            float n = (raw[axis] - lo) / (hi - lo);
            if (n < 0f)
            {
                n = 0f;
            }
            else if (n > 1f)
            {
                n = 1f;
            }
            return Math.round(n * 32767f);
        }
        return key(keyCode) ? 32767 : 0;
    }
}
