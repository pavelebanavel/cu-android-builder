using UnityEngine;
using UnityEngine.UI;

// Android port: hold-to-skip for the intro lore.
//
// The intro is a ScrollableText shown once per app launch, before a run: "Click to
// continue... Or, click RMB/Esc to instantly close." A phone has no RMB and no Esc, so a
// finger can only page through it. This component adds the missing gesture:
//
//   * hold the screen for 1 second while the intro is visible;
//   * after 0.2 seconds a ring appears around the finger and fills clockwise;
//   * at 1 second it presses the game's pause key (Escape by default), which is what
//     ScrollableText.Update listens for and which closes the intro instantly.
//
// It is deliberately scoped to the intro: the same ScrollableText is used for in-game
// notes and cutscene text, but this only arms when the menu is up (PreRunScript exists,
// a ScrollableText exists and no run is loaded). A tap still pages the intro normally;
// only a 1-second still hold skips it.
//
// The ring is its own canvas so it works in the menu, where the touch HUD is inactive.
// It has no raycaster, so it never steals a touch from the game's UI.
[DefaultExecutionOrder(-31000)]
public sealed class PortTouchSkip : MonoBehaviour
{
    private const float ShowAfter = 0.2f;
    private const float SkipAfter = 1f;
    private const float FadeIn = 0.15f;

    private static int skipFrame = -1;

    // PortInput asks this for the pause key on the frame the hold completes.
    public static bool Query(KeyCode key)
    {
        if (skipFrame != Time.frameCount)
        {
            return false;
        }
        // The key ScrollableText listens for: the game's pause action, Escape by default.
        KeyCode pause = KeyBinds.GetBind("pause");
        return pause != KeyCode.None && key == pause;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }
        GameObject go = new GameObject("PortTouchSkip");
        DontDestroyOnLoad(go);
        go.AddComponent<PortTouchSkip>();
    }

    private Image track;
    private Image fill;
    private Sprite ring;

    private bool intro;
    private bool down;
    private bool mouseDown;
    private int fingerId = -1;
    private Vector2 finger;
    private float heldSince;
    private bool fired;

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 31000;

        ring = MakeRing(128, 11f);
        track = MakeImage("ringTrack", 0.18f);
        fill = MakeImage("ringFill", 0.9f);
        fill.fillAmount = 0f;
    }

    private Image MakeImage(string name, float alpha)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(transform, false);
        RectTransform rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = Vector2.zero;
        rt.pivot = new Vector2(0.5f, 0.5f);

        Image img = go.GetComponent<Image>();
        img.sprite = ring;
        img.raycastTarget = false;
        img.type = Image.Type.Filled;
        img.fillMethod = Image.FillMethod.Radial360;
        img.fillOrigin = (int)Image.Origin360.Top;
        img.fillClockwise = true;
        img.fillAmount = 1f;
        img.color = new Color(1f, 1f, 1f, alpha);
        img.enabled = false;
        return img;
    }

    private static Sprite MakeRing(int size, float thickness)
    {
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;

        Color32[] px = new Color32[size * size];
        float c = (size - 1) * 0.5f;
        float outer = c - 2f;
        float inner = outer - thickness;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                float a = Mathf.Clamp01(outer - d) * Mathf.Clamp01(d - inner);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f),
            100f, 0, SpriteMeshType.FullRect);
    }

    private static bool IntroVisible()
    {
        if (!PreRunScript.instance || !ScrollableText.textExists)
        {
            return false;
        }
        if (WorldGeneration.world && WorldGeneration.world.cutsceneActive)
        {
            return false;
        }
        // The menu has no loaded world; in-game notes must not arm the gesture.
        return !WorldGeneration.world;
    }

    private void Update()
    {
        bool now = IntroVisible();
        if (!now)
        {
            if (intro)
            {
                Debug.Log("PORT touch: intro skip disarmed");
            }
            intro = false;
            fired = false; // the next intro (a fresh app launch) may be skipped again
            EndHold();
            Hide();
            return;
        }
        if (!intro)
        {
            intro = true;
            fired = false;
            EndHold();
            Debug.Log("PORT touch: intro skip armed");
        }
        if (fired)
        {
            // The pulse is out; wait for ScrollableText to finish closing.
            Hide();
            return;
        }

        if (!TrackTouch())
        {
            Hide();
            return;
        }

        float held = Time.unscaledTime - heldSince;
        if (held < ShowAfter)
        {
            Hide();
            return;
        }

        float t = Mathf.Clamp01((held - ShowAfter) / (SkipAfter - ShowAfter));
        Show(finger, t, Mathf.Clamp01((held - ShowAfter) / FadeIn));
        if (held >= SkipAfter)
        {
            fired = true;
            skipFrame = Time.frameCount;
            EndHold();
            Hide();
            Debug.Log("PORT touch: intro skip fired");
        }
    }

    // Follows the finger that started the hold. Returns false while no finger is down.
    // Only a touch that begins after the intro appeared arms the gesture, so a tap that
    // dismissed the content warning can never carry over into a skip.
    private bool TrackTouch()
    {
        if (Input.touchCount > 0)
        {
            if (fingerId < 0)
            {
                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch begun = Input.GetTouch(i);
                    if (begun.phase == TouchPhase.Began)
                    {
                        fingerId = begun.fingerId;
                        down = true;
                        mouseDown = false;
                        finger = begun.position;
                        heldSince = Time.unscaledTime;
                        return true;
                    }
                }
                return false;
            }
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch t = Input.GetTouch(i);
                if (t.fingerId != fingerId)
                {
                    continue;
                }
                if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
                {
                    EndHold();
                    return false;
                }
                finger = t.position;
                return true;
            }
            EndHold(); // the held finger left without an Ended phase
            return false;
        }
        if (down && fingerId >= 0)
        {
            EndHold(); // last frame's touch is gone
            return false;
        }

        // Editor and mouse fallback, and the emulated mouse some devices produce.
        if (!mouseDown)
        {
            if (!Input.GetMouseButtonDown(0))
            {
                return false;
            }
            mouseDown = true;
            finger = Input.mousePosition;
            heldSince = Time.unscaledTime;
            return true;
        }
        if (Input.GetMouseButtonUp(0) || !Input.GetMouseButton(0))
        {
            EndHold();
            return false;
        }
        finger = Input.mousePosition;
        return true;
    }

    private void Show(Vector2 pos, float amount, float alpha)
    {
        float scale = Scale();
        float size = 54f * scale;
        float half = size * 0.5f;
        float x = Mathf.Clamp(pos.x, half, Screen.width - half);
        float y = Mathf.Clamp(pos.y, half, Screen.height - half);

        track.rectTransform.sizeDelta = new Vector2(size, size);
        fill.rectTransform.sizeDelta = new Vector2(size, size);
        track.rectTransform.position = new Vector3(x, y, 0f);
        fill.rectTransform.position = new Vector3(x, y, 0f);
        track.color = new Color(1f, 1f, 1f, 0.18f * alpha);
        fill.color = new Color(1f, 1f, 1f, 0.9f * alpha);
        fill.fillAmount = amount;
        track.enabled = true;
        fill.enabled = true;
    }

    private void Hide()
    {
        if (track)
        {
            track.enabled = false;
        }
        if (fill)
        {
            fill.enabled = false;
        }
    }

    private void EndHold()
    {
        down = false;
        mouseDown = false;
        fingerId = -1;
        heldSince = 0f;
    }

    private static float Scale()
    {
        float dpi = Screen.dpi > 0f ? Screen.dpi : Screen.height / 3.6f;
        return Mathf.Clamp(Mathf.RoundToInt(dpi / 100f), 2, 6);
    }

    private void OnDestroy()
    {
        if (ring)
        {
            Destroy(ring.texture);
            Destroy(ring);
        }
    }
}
