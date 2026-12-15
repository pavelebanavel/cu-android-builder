using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Android port: touch controls, part 1 of 3 -- configuration and textures.
//
// Everything the touch layer draws is looked up by name here, and a name resolves in two
// steps: a PNG in <persistentDataPath>/touch/skin/<name>.png wins; if there is none, a
// pixel-art placeholder is drawn from code. The controls therefore work with no assets at
// all, and the final art is a matter of dropping files in (adb push, no rebuild). Files are
// re-read while the game runs (see CheckReload), so a new texture shows up within a second.
//
// Textures are art pixels: the HUD multiplies every sprite by one integer scale (chosen from
// the screen density, see PortTouchLayout), samples with Point filtering and never rotates
// or rescales to a fraction, so a 16x16 icon stays a crisp 16x16 grid at any resolution.
// There is no fixed size per name: a sprite is drawn at its own size, so a bigger or smaller
// PNG simply makes that control bigger or smaller.
//
// Names (all optional):
//   stick_base  stick_knob          the movement stick
//   btn_bg      btn_bg_down         the square behind every button (the _down one is optional)
//   handle      handle_open         the edge tab that opens the action panel
//   icon_jump icon_inventory icon_wounds icon_craft icon_swap icon_throw icon_crawl
//   icon_speed1 icon_speed2 icon_speed3 icon_bark icon_pause icon_rack icon_unload icon_close
[Serializable]
public sealed class PortTouchConfig
{
    // Master switch. false hands the touchscreen back to the game's own mouse emulation.
    public bool enabled = true;

    // Who drives the touch layer, chosen by the app icon in the main menu (PortMenu):
    //   0 = auto: a connected gamepad hides the touch UI until it is gone; a key press or
    //       a real mouse hides it, and the next touch brings it back;
    //   1 = force touch: always show it, even with a pad or a mouse connected;
    //   2 = force off: never show it.
    public int touchMode = 0;

    // Port-level override: mute GamepadSupport's rumble even while the mod's own Rumble
    // setting is on. A device without a vibration motor is silent either way.
    public bool forceVibrationOff = false;

    // Mirror the layout (stick right, buttons left).
    public bool leftHanded = false;

    // Screen pixels per art pixel. 0 = automatic: round(dpi / 100), i.e. one art pixel is
    // about a quarter of a millimetre on any phone.
    public int pixelScale = 0;

    // Screen pixels per art pixel of the stick and the right cluster. 0 = automatic: 2 dp
    // per art pixel.
    public int controlScale = 0;

    // Side of the square in the bottom corner where a touch becomes the movement stick,
    // in art pixels. Touches anywhere else act on the world.
    public float stickZoneArt = 120f;

    // How far the thumb travels for a full push, in art pixels.
    public float stickRadiusArt = 34f;

    // Opacity of the controls when untouched and while in use. 0 hides them completely.
    public float idleAlpha = 0.25f;
    public float activeAlpha = 0.8f;

    // Jump: flick the stick up quickly, and/or a small button in the opposite corner.
    public bool jumpFlick = true;
    public bool jumpButton = true;

    // A flick is this much of the stick radius gained within this many seconds.
    public float flickDistance = 0.75f;
    public float flickSeconds = 0.16f;

    // The arm needs a moment to turn towards a new aim point; a shot fired on the very
    // frame of the touch goes where it used to point. The attack press is held back this
    // long (it is never dropped: a tap shorter than this still fires).
    public float attackLeadSeconds = 0.06f;

    // How far off an item or object a finger may land and still pick it up, in art pixels.
    public float fingerRadiusArt = 10f;

    // While no finger is aiming, the game's pointer rests this far ahead of the player (as a
    // fraction of the screen) in the direction of the last step. It keeps the character
    // facing where it walks and gives the camera a little look-ahead, instead of parking the
    // pointer on the player.
    public float restAimX = 0.18f;
    public float restAimY = 0f;

    // Raise the game's pointer above the fingertip, in art pixels (0 = under the finger).
    public float pointerRaiseArt = 0f;

    // The action panel closes by itself after this many seconds without a touch.
    public float panelIdleSeconds = 6f;

    // Size multiplier for the game's own HUD (speed bar, medical and craft buttons, status
    // icons) while the touch layer is active. They are also moved clear of the stick. 1 = untouched.
    public float uiScale = 1.7f;

    // Grab mode: a finger that lands on an item and lifts within this many seconds without
    // moving (art pixels) is the "quick pickup": the item stays grabbed, the radial opens and
    // the next tap puts it where the finger lands. A longer or moving touch is a plain drag.
    public float quickTapSeconds = 0.35f;
    public float quickTapMoveArt = 6f;

    // Holding the hand button this long picks up the nearest item by itself.
    public float autoPickupHoldSeconds = 0.45f;

    // Do not draw the edge tab (the panel is then unreachable; for people who bind it elsewhere).
    public bool hideHandle = false;

    // Re-read textures and this file while the game runs.
    public bool devHotReload = true;

    // One log line per touch decision (adb logcat -s Unity).
    public bool log = false;
}

public static class PortTouchSkin
{
    public static string Root
    {
        get { return Path.Combine(Application.persistentDataPath, "touch"); }
    }

    public static string SkinDir
    {
        get { return Path.Combine(Root, "skin"); }
    }

    public static string ConfigPath
    {
        get { return Path.Combine(Root, "touch.json"); }
    }

    private sealed class Entry
    {
        public Sprite sprite;
        public Texture2D texture;
        public long stamp;
        public bool fromFile;
    }

    private static readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>();
    private static float nextCheck;
    private static long configStamp = -1;

    // ---- configuration ---------------------------------------------------------

    public static PortTouchConfig LoadConfig(PortTouchConfig into)
    {
        PortTouchConfig config = into ?? new PortTouchConfig();
        try
        {
            string path = ConfigPath;
            if (File.Exists(path))
            {
                JsonUtility.FromJsonOverwrite(File.ReadAllText(path), config);
                configStamp = File.GetLastWriteTimeUtc(path).Ticks;
            }
            else
            {
                Directory.CreateDirectory(Root);
                Directory.CreateDirectory(SkinDir);
                File.WriteAllText(path, JsonUtility.ToJson(config, true));
                configStamp = File.GetLastWriteTimeUtc(path).Ticks;
                Debug.Log("PORT touch: wrote default config " + path);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("PORT touch: config not read (" + e.Message + "), using defaults");
        }
        return config;
    }

    // ---- sprites ---------------------------------------------------------------

    public static Sprite Get(string name)
    {
        Entry entry;
        if (!cache.TryGetValue(name, out entry))
        {
            entry = Load(name);
            cache[name] = entry;
        }
        return entry.sprite;
    }

    // True when a real PNG, not the built-in placeholder, backs this name.
    public static bool HasFile(string name)
    {
        Entry entry;
        return cache.TryGetValue(name, out entry) && entry.fromFile;
    }

    private static string FilePath(string name)
    {
        return Path.Combine(SkinDir, name + ".png");
    }

    private static Entry Load(string name)
    {
        Entry entry = new Entry();
        string path = FilePath(name);
        try
        {
            if (File.Exists(path))
            {
                Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (texture.LoadImage(File.ReadAllBytes(path), false))
                {
                    Finish(texture);
                    entry.texture = texture;
                    entry.fromFile = true;
                    entry.stamp = File.GetLastWriteTimeUtc(path).Ticks;
                }
                else
                {
                    Debug.LogWarning("PORT touch: " + path + " is not a readable PNG, using the placeholder");
                    UnityEngine.Object.Destroy(texture);
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("PORT touch: " + path + ": " + e.Message);
        }
        if (entry.texture == null)
        {
            entry.texture = PortTouchArt.Make(name);
            Finish(entry.texture);
            entry.stamp = -1;
        }
        entry.sprite = Sprite.Create(entry.texture, new Rect(0f, 0f, entry.texture.width, entry.texture.height),
            new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);
        entry.sprite.name = name;
        return entry;
    }

    private static void Finish(Texture2D texture)
    {
        texture.filterMode = FilterMode.Point;
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.anisoLevel = 0;
    }

    // Cheap enough to call every frame; it only touches the disk about once a second.
    public static void CheckReload(PortTouchConfig config)
    {
        if (config == null || !config.devHotReload || Time.unscaledTime < nextCheck)
        {
            return;
        }
        nextCheck = Time.unscaledTime + 1f;
        try
        {
            string path = ConfigPath;
            if (File.Exists(path))
            {
                long stamp = File.GetLastWriteTimeUtc(path).Ticks;
                if (stamp != configStamp)
                {
                    PortTouchConfig fresh = new PortTouchConfig();
                    JsonUtility.FromJsonOverwrite(File.ReadAllText(path), fresh);
                    configStamp = stamp;
                    JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(fresh), config);
                    Debug.Log("PORT touch: config reloaded");
                }
            }
            List<string> stale = null;
            foreach (KeyValuePair<string, Entry> pair in cache)
            {
                string file = FilePath(pair.Key);
                long now = File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks : -1;
                if (now != pair.Value.stamp)
                {
                    if (stale == null)
                    {
                        stale = new List<string>();
                    }
                    stale.Add(pair.Key);
                }
            }
            if (stale != null)
            {
                foreach (string name in stale)
                {
                    Entry old = cache[name];
                    cache[name] = Load(name);
                    UnityEngine.Object.Destroy(old.sprite);
                    UnityEngine.Object.Destroy(old.texture);
                    Debug.Log("PORT touch: texture " + name + (cache[name].fromFile ? " reloaded from file" : " back to placeholder"));
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("PORT touch: reload check failed: " + e.Message);
        }
    }
}

// The placeholder art. Hand-written bitmaps ('#' = pixel) and a few drawn shapes; nothing
// here is meant to stay, it only has to be recognisable until the real textures exist.
internal static class PortTouchArt
{
    private static readonly Color32 White = new Color32(255, 255, 255, 255);
    private static readonly Color32 Clear = new Color32(0, 0, 0, 0);

    public static Texture2D Make(string name)
    {
        Texture2D proto = PortTouchProtoArt.Make(name);
        if (proto != null)
        {
            return proto;
        }
        switch (name)
        {
            case "stick_base": return Ring(80, 39f, 36f, new Color32(255, 255, 255, 235), new Color32(255, 255, 255, 40), true);
            case "stick_knob": return Knob(36);
            case "btn_bg": return Button(36, new Color32(18, 20, 28, 170), new Color32(225, 228, 238, 235));
            case "btn_bg_down": return Button(36, new Color32(70, 76, 96, 210), new Color32(255, 255, 255, 255));
            case "handle": return Handle(20, 40, false);
            case "handle_open": return Handle(20, 40, true);
            case "icon_jump": return Bitmap(Jump, 2);
            case "icon_inventory": return Bitmap(Inventory, 2);
            case "icon_wounds": return Bitmap(Wounds, 2);
            case "icon_craft": return Bitmap(Craft, 2);
            case "icon_swap": return Bitmap(Swap, 2);
            case "icon_hand": return Bitmap(Hand, 2);
            case "icon_throw": return Bitmap(Throw, 2);
            case "icon_crawl": return Bitmap(Crawl, 2);
            case "icon_speed1": return Speed(1);
            case "icon_speed2": return Speed(2);
            case "icon_speed3": return Speed(3);
            case "icon_bark": return Bitmap(Bark, 2);
            case "icon_pause": return Bitmap(Pause, 2);
            case "icon_rack": return Bitmap(Rack, 2);
            case "icon_unload": return Bitmap(Unload, 2);
            case "icon_close": return Bitmap(Close, 2);
        }
        return Bitmap(Unknown, 2);
    }

    // ---- shapes ----------------------------------------------------------------

    private static Texture2D Blank(int w, int h, out Color32[] pixels)
    {
        pixels = new Color32[w * h];
        return new Texture2D(w, h, TextureFormat.RGBA32, false);
    }

    private static Texture2D Done(Texture2D tex, Color32[] pixels)
    {
        tex.SetPixels32(pixels);
        tex.Apply(false, false);
        return tex;
    }

    // A ring with an optional faint fill and four direction ticks.
    private static Texture2D Ring(int size, float outer, float inner, Color32 line, Color32 fill, bool ticks)
    {
        Color32[] px;
        Texture2D tex = Blank(size, size, out px);
        float c = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                Color32 v = Clear;
                if (d <= outer)
                {
                    v = (d >= inner) ? line : fill;
                }
                px[y * size + x] = v;
            }
        }
        if (ticks)
        {
            int mid = size / 2;
            int reach = (int)inner - 2;
            for (int t = 0; t < 4; t++)
            {
                for (int a = 0; a < 3; a++)
                {
                    for (int b = -1; b <= 1; b++)
                    {
                        int dx = 0;
                        int dy = 0;
                        int along = reach - a;
                        switch (t)
                        {
                            case 0: dx = b; dy = along; break;
                            case 1: dx = b; dy = -along; break;
                            case 2: dx = -along; dy = b; break;
                            default: dx = along; dy = b; break;
                        }
                        px[(mid + dy) * size + (mid + dx)] = line;
                    }
                }
            }
        }
        return Done(tex, px);
    }

    private static Texture2D Knob(int size)
    {
        Color32[] px;
        Texture2D tex = Blank(size, size, out px);
        float c = (size - 1) * 0.5f;
        float r = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                Color32 v = Clear;
                if (d <= r)
                {
                    v = (d >= r - 2.5f) ? new Color32(190, 196, 210, 255) : new Color32(255, 255, 255, 225);
                }
                px[y * size + x] = v;
            }
        }
        return Done(tex, px);
    }

    // A square with its four corner pixels cut and a two-pixel border.
    private static Texture2D Button(int size, Color32 fill, Color32 border)
    {
        Color32[] px;
        Texture2D tex = Blank(size, size, out px);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int ex = Mathf.Min(x, size - 1 - x);
                int ey = Mathf.Min(y, size - 1 - y);
                Color32 v = fill;
                if (ex + ey < 3)
                {
                    v = Clear;
                }
                else if (ex < 2 || ey < 2 || ex + ey < 5)
                {
                    v = border;
                }
                px[y * size + x] = v;
            }
        }
        return Done(tex, px);
    }

    private static Texture2D Handle(int w, int h, bool open)
    {
        Color32[] px;
        Texture2D tex = Blank(w, h, out px);
        Color32 fill = new Color32(18, 20, 28, 170);
        Color32 border = new Color32(225, 228, 238, 235);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                // the tab is open towards the screen edge: the border is on the other three sides
                int ex = x;
                int ey = Mathf.Min(y, h - 1 - y);
                Color32 v = fill;
                if (ex + ey < 3)
                {
                    v = Clear;
                }
                else if (ex < 2 || ey < 2)
                {
                    v = border;
                }
                px[y * w + x] = v;
            }
        }
        // grip: three short bars, or a chevron when the panel is open
        int cx = w / 2 - 1;
        for (int i = -1; i <= 1; i++)
        {
            int y = h / 2 + i * 6;
            if (open)
            {
                for (int k = 0; k < 4; k++)
                {
                    px[(y + k - 2) * w + cx + k] = border;
                    px[(y - k + 2) * w + cx + k] = border;
                }
            }
            else
            {
                for (int k = -3; k <= 3; k++)
                {
                    px[y * w + cx + k] = border;
                    px[(y + 1) * w + cx + k] = border;
                }
            }
        }
        return Done(tex, px);
    }

    private static Texture2D Speed(int count)
    {
        // `count` right-pointing triangles side by side on a 12x12 grid, drawn at 2x.
        string[] rows = new string[12];
        int each = 12 / count;
        for (int y = 0; y < 12; y++)
        {
            char[] row = new char[12];
            for (int x = 0; x < 12; x++)
            {
                row[x] = '.';
            }
            float half = (y < 6) ? y : 11 - y; // 0..5
            for (int t = 0; t < count; t++)
            {
                int x0 = t * each;
                int width = Mathf.Max(1, Mathf.RoundToInt((6f - half) * each / 6f));
                if (half >= 5.5f - 0.01f && count == 1)
                {
                    width = 1;
                }
                for (int x = 0; x < width && x0 + x < 12; x++)
                {
                    if (y >= 1 && y <= 10)
                    {
                        row[x0 + x] = '#';
                    }
                }
            }
            rows[y] = new string(row);
        }
        return Bitmap(rows, 2);
    }

    private static Texture2D Bitmap(string[] rows, int scale)
    {
        int h = rows.Length;
        int w = 0;
        foreach (string row in rows)
        {
            w = Mathf.Max(w, row.Length);
        }
        Color32[] px;
        Texture2D tex = Blank(w * scale, h * scale, out px);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool on = x < rows[y].Length && rows[y][x] == '#';
                for (int sy = 0; sy < scale; sy++)
                {
                    for (int sx = 0; sx < scale; sx++)
                    {
                        int ty = (h - 1 - y) * scale + sy;
                        px[ty * w * scale + x * scale + sx] = on ? White : Clear;
                    }
                }
            }
        }
        return Done(tex, px);
    }

    // ---- 12x12 icons ('#' on, '.' off), drawn at 2x ----------------------------

    private static readonly string[] Jump =
    {
        ".....##.....",
        "....####....",
        "...######...",
        "..########..",
        ".##########.",
        "....####....",
        "....####....",
        "....####....",
        "....####....",
        "....####....",
        "............",
        "............",
    };

    private static readonly string[] Inventory =
    {
        "....####....",
        "...#....#...",
        "..########..",
        ".#........#.",
        ".#.######.#.",
        ".#.#....#.#.",
        ".#.######.#.",
        ".#........#.",
        ".#........#.",
        ".#........#.",
        "..########..",
        "............",
    };

    private static readonly string[] Wounds =
    {
        "............",
        "....####....",
        "....####....",
        "....####....",
        "############",
        "############",
        "############",
        "############",
        "....####....",
        "....####....",
        "....####....",
        "............",
    };

    private static readonly string[] Craft =
    {
        "..######....",
        ".########...",
        ".#########..",
        ".########.#.",
        "..######..##",
        ".........##.",
        "........##..",
        ".......##...",
        "......##....",
        ".....##.....",
        "....##......",
        "............",
    };

    private static readonly string[] Hand =
    {
        "............",
        "....#.#.#...",
        "....#.#.#.#.",
        "..#.#.#.#.#.",
        "..#.#.#.###.",
        "..#.#######.",
        "..##########",
        "...#########",
        "....########",
        ".....######.",
        ".....#####..",
        "............",
    };

    private static readonly string[] Swap =
    {
        "............",
        "...#........",
        "..##........",
        ".###########",
        "..##........",
        "...#........",
        "........#...",
        "........##..",
        "###########.",
        "........##..",
        "........#...",
        "............",
    };

    private static readonly string[] Throw =
    {
        "............",
        "......#####.",
        "......#####.",
        ".....#...###",
        "....#.....##",
        "...#......#.",
        "..#.........",
        ".#..........",
        "#...........",
        "#...........",
        "............",
        "............",
    };

    private static readonly string[] Crawl =
    {
        "............",
        "............",
        "............",
        "..##........",
        ".####...###.",
        ".####.######",
        "..##########",
        "...########.",
        "..#.#..#.#..",
        ".#.#....#.#.",
        "............",
        "............",
    };

    private static readonly string[] Bark =
    {
        "............",
        "..########..",
        ".##########.",
        ".##########.",
        ".##########.",
        ".##########.",
        "..########..",
        "...###......",
        "...##.......",
        "...#........",
        "............",
        "............",
    };

    private static readonly string[] Pause =
    {
        "............",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "..###..###..",
        "............",
        "............",
    };

    private static readonly string[] Rack =
    {
        "............",
        ".##########.",
        ".##........#",
        ".##.........",
        ".#########..",
        ".##.........",
        ".##........#",
        ".##########.",
        "............",
        "............",
        "............",
        "............",
    };

    private static readonly string[] Unload =
    {
        "............",
        "..#########.",
        ".##.........",
        ".##.........",
        ".##..#####..",
        ".##.....##..",
        ".##.....##..",
        "..#########.",
        "............",
        "............",
        "............",
        "............",
    };

    private static readonly string[] Close =
    {
        "............",
        ".##......##.",
        ".###....###.",
        "..###..###..",
        "...######...",
        "....####....",
        "....####....",
        "...######...",
        "..###..###..",
        ".###....###.",
        ".##......##.",
        "............",
    };

    private static readonly string[] Unknown =
    {
        "..########..",
        ".##########.",
        ".##......##.",
        ".##......##.",
        ".........##.",
        "......####..",
        "......##....",
        "......##....",
        "............",
        "......##....",
        "......##....",
        "............",
    };
}
