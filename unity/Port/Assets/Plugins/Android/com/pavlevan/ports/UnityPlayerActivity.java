package com.pavlevan.ports;

import android.content.Context;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.Log;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.MotionEvent.PointerCoords;
import android.view.MotionEvent.PointerProperties;
import android.view.View;

import java.io.File;

/**
 * Android's input pipeline turns a mouse's right button into KEYCODE_BACK before the app
 * is involved: the key layout maps the kernel's BTN_RIGHT to BACK, so no mouse button ever
 * reaches the app. Unity's player then reports that BACK as Escape, which is why
 * right-click closed panels and why the rebind screen recorded the right button as Escape.
 *
 * The game binds Mouse1 to "iteminteract" (use items, leave minigames), so the event is
 * rebuilt as a real right-button press instead of being swallowed:
 *
 *  - BACK down (repeats ignored) -> ACTION_DOWN with BUTTON_SECONDARY, rightHeld = true;
 *  - every pointer motion while rightHeld is re-stamped with BUTTON_SECONDARY, because
 *    Android's own hover events always carry buttonState 0 -- without this Unity sees the
 *    button come back up on the very next mouse move (a held right-click lasted 1-5 ms);
 *  - BACK up -> ACTION_UP.
 *
 * A BACK from a keyboard or a gesture has a keyboard source and still reaches the game.
 */
public class UnityPlayerActivity extends com.unity3d.player.UnityPlayerActivity
{
    private static final String TAG = "PORTKEY";

    /** Last cursor position reported by the mouse, in decor-view coordinates. */
    private float cursorX = -1f;
    private float cursorY = -1f;
    /** Device id of the mouse, so the synthesized events belong to the same device. */
    private int mouseDeviceId = 0;
    /** True between a right-button press and its release. */
    private boolean rightHeld = false;
    /** downTime of the synthesized right-button press, so the release matches it. */
    private long rightDownTime = 0L;

    @Override
    protected void onCreate(Bundle savedInstanceState)
    {
        clearStaleIl2cppCache();
        super.onCreate(savedInstanceState);
        // The pad backend reads the events Android delivers here; it needs the activity
        // as a Context for the phone's vibrator (rumble) and to find connected pads.
        PortPadBridge.init(this);
    }

    /**
     * Unity extracts global-metadata.dat and the managed resources once, into
     * files/il2cpp, and reuses them across app updates. A rebuilt APK with different
     * metadata then runs against the previous build's cache: the IL2CPP code and the
     * metadata disagree and the app dies with SIGSEGV (usually a stack overflow) before
     * any managed code runs. The cache carries no version stamp, but after an update its
     * mtime is older than the package's lastUpdateTime, which is enough to spot it.
     * Delete it before super.onCreate() starts the player, so Unity extracts it again.
     */
    private void clearStaleIl2cppCache()
    {
        try
        {
            File root = getExternalFilesDir(null);
            if (root == null)
            {
                return;
            }
            long updated = getPackageManager().getPackageInfo(getPackageName(), 0).lastUpdateTime;
            File cache = new File(root, "il2cpp");
            long cacheTime = cache.lastModified();
            if (cache.isDirectory() && cacheTime < updated)
            {
                deleteTree(cache);
                Log.i(TAG, "cleared stale IL2CPP cache (cache " + cacheTime
                        + " < update " + updated + ")");
            }
            File[] leftovers = root.listFiles();
            if (leftovers != null)
            {
                for (File f : leftovers)
                {
                    if (f.getName().startsWith("il2cpp.stale."))
                    {
                        deleteTree(f);
                        Log.i(TAG, "removed old IL2CPP cache " + f.getName());
                    }
                }
            }
        }
        catch (Exception e)
        {
            // Never block startup: a failed cleanup leaves the old behaviour.
            Log.w(TAG, "IL2CPP cache cleanup failed", e);
        }
    }

    private static void deleteTree(File file)
    {
        File[] children = file.listFiles();
        if (children != null)
        {
            for (File child : children)
            {
                deleteTree(child);
            }
        }
        if (!file.delete() && file.exists())
        {
            Log.w(TAG, "could not delete " + file);
        }
    }

    /**
     * Android 10 builds the window's DecorContext from getDisplay(); when the activity was
     * created through an instrumentation hook that field is never filled in, and the null
     * display crashes the app before Unity starts. Fall back to the default display.
     */
    @Override
    public android.view.Display getDisplay()
    {
        android.view.Display display = super.getDisplay();
        if (display != null)
        {
            return display;
        }
        android.view.WindowManager wm =
                (android.view.WindowManager) getSystemService(WINDOW_SERVICE);
        return wm != null ? wm.getDefaultDisplay() : null;
    }

    @Override
    public boolean dispatchGenericMotionEvent(MotionEvent event)
    {
        // Sticks and analog triggers: sampled here, before Unity's player sees the event.
        PortPadBridge.onGenericMotion(event);
        if (isPointer(event.getSource()))
        {
            cursorX = event.getX();
            cursorY = event.getY();
            mouseDeviceId = event.getDeviceId();
            if (rightHeld)
            {
                MotionEvent held = withButtons(event, event.getButtonState() | MotionEvent.BUTTON_SECONDARY);
                if (held != null)
                {
                    boolean handled = super.dispatchGenericMotionEvent(held);
                    held.recycle();
                    return handled;
                }
            }
        }
        return super.dispatchGenericMotionEvent(event);
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent event)
    {
        // Face buttons, bumpers, d-pad and stick clicks.
        PortPadBridge.onKey(event);
        if (event.getKeyCode() == KeyEvent.KEYCODE_BACK)
        {
            int src = event.getSource();
            InputDevice dev = event.getDevice();
            String devInfo = dev == null
                    ? "null"
                    : (dev.getId() + ":" + dev.getName() + ":0x" + Integer.toHexString(dev.getSources()));
            boolean fromPointer = isPointer(src) || (dev != null && isPointer(dev.getSources()));
            Log.i(TAG, "BACK action=" + event.getAction()
                    + " repeat=" + event.getRepeatCount()
                    + " src=0x" + Integer.toHexString(src)
                    + " dev=" + devInfo
                    + " fromPointer=" + fromPointer
                    + " cursor=" + cursorX + "," + cursorY
                    + " devId=" + mouseDeviceId);
            if (fromPointer)
            {
                if (event.getAction() == KeyEvent.ACTION_DOWN)
                {
                    // Holding a key repeats ACTION_DOWN; only the first one is a press.
                    if (event.getRepeatCount() == 0 && !rightHeld)
                    {
                        pressRight();
                    }
                }
                else if (event.getAction() == KeyEvent.ACTION_UP && rightHeld)
                {
                    releaseRight();
                }
                return true;
            }
        }
        return super.dispatchKeyEvent(event);
    }

    private static boolean isPointer(int sources)
    {
        return (sources & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE
                || (sources & InputDevice.SOURCE_TOUCHPAD) == InputDevice.SOURCE_TOUCHPAD
                || (sources & InputDevice.SOURCE_TRACKBALL) == InputDevice.SOURCE_TRACKBALL;
    }

    /** Copy of a single- or multi-pointer event with a different button state. */
    private static MotionEvent withButtons(MotionEvent event, int buttons)
    {
        int count = event.getPointerCount();
        PointerProperties[] pointers = new PointerProperties[count];
        PointerCoords[] coords = new PointerCoords[count];
        for (int i = 0; i < count; i++)
        {
            pointers[i] = new PointerProperties();
            coords[i] = new PointerCoords();
            event.getPointerProperties(i, pointers[i]);
            event.getPointerCoords(i, coords[i]);
        }
        return MotionEvent.obtain(event.getDownTime(), event.getEventTime(), event.getAction(),
                count, pointers, coords, event.getMetaState(), buttons,
                event.getXPrecision(), event.getYPrecision(), event.getDeviceId(),
                event.getEdgeFlags(), event.getSource(), event.getFlags());
    }

    private void pressRight()
    {
        rightHeld = true;
        rightDownTime = SystemClock.uptimeMillis();
        dispatchButton(MotionEvent.ACTION_DOWN, MotionEvent.BUTTON_SECONDARY);
    }

    private void releaseRight()
    {
        rightHeld = false;
        dispatchButton(MotionEvent.ACTION_UP, 0);
    }

    private void dispatchButton(int action, int buttons)
    {
        View decor = getWindow().getDecorView();
        float x = cursorX;
        float y = cursorY;
        if (x < 0f || y < 0f)
        {
            x = decor.getWidth() * 0.5f;
            y = decor.getHeight() * 0.5f;
        }
        long now = SystemClock.uptimeMillis();

        // setButtonState() is @hide, so the full obtain() form is the only public way to
        // build a MotionEvent that says "this is the right button of a mouse".
        PointerProperties pointer = new PointerProperties();
        pointer.id = 0;
        pointer.toolType = MotionEvent.TOOL_TYPE_MOUSE;
        PointerCoords coords = new PointerCoords();
        coords.x = x;
        coords.y = y;
        coords.pressure = buttons != 0 ? 1f : 0f;
        coords.size = 1f;

        MotionEvent event = MotionEvent.obtain(rightDownTime, now, action, 1,
                new PointerProperties[] { pointer }, new PointerCoords[] { coords },
                0, buttons, 1f, 1f, mouseDeviceId, 0, InputDevice.SOURCE_MOUSE, 0);
        decor.dispatchTouchEvent(event);
        event.recycle();
    }
}
