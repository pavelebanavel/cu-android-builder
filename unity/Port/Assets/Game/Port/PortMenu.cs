using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Android port: the port settings, presented the way the game's main menu presents its
// own objects, and the way QoL.Unknown adds its geofruit.
//
// The main menu is a painted camp: each action is an object lying in the scene (the game's
// menu items poll Input.mousePosition). QoL clones the game's MP3 object under
// MenuBackground, moves its Clickable/Text to the spot it wants, replaces the art and
// registers the clone with MenuParallax. This does the same for the app icon:
//
//   * the icon is a real child of MenuBackground, so it parallaxes and moves with the camp
//     like every other object instead of sitting in a screen-space corner;
//   * its label fades in only while the pointer is on it; the overlay is not a permanent
//     glow -- at rest it is QoL's 0.025, on hover it fades in at unscaledDeltaTime * 3;
//   * a tap opens the options list QoL builds: uiBlockNano background, Retro Pixel font,
//     VerticalLayoutGroup rows with a checkbox and a name + grey description.
//
// The list has the three touch modes, named after what the row does to the touch layer
// ("Touch:" keeps them apart from other settings, auto/always/never needs no decoding):
//   Touch: auto    the touch layer steps aside while a gamepad is connected (no tap brings
//                  it back), or after a key, mouse button or real mouse move (the next
//                  touch takes it back);
//   Touch: always  keep the touch layer even with a pad or a mouse attached;
//   Touch: never   never draw or map the touch layer (a physical controller only).
// It also has one independent switch:
//   Force vibration off  mute GamepadSupport's rumble even when the mod has it enabled;
//                        a phone with no vibration motor is silent either way.  There is
//                        no vibration without that mod: the game never drives the phone's
//                        motor by itself, only the mod's rumble calls do.
// The choice is saved to <persistentDataPath>/touch/touch.json as touchMode and
// forceVibrationOff.
//
// While the list is up the menu's own raw-input objects are disabled (and the uGUI load
// controls are covered by a clear full-screen raycast target), so the tap that picks a
// mode cannot also press the camp object behind it.
public sealed class PortMenu : MonoBehaviour
{
    // The icon's resting place, as a fraction of the screen: on the cave floor to the
    // right of the sleeping bag, clear of its clickable box and of the logo/version text.
    private const float IconScreenX = 0.7375f;  // 1180 / 1600
    private const float IconScreenYFromTop = 0.8056f; // 580 / 720

    // The menu icon (game.png, 256x256) as a PNG in the source: the stage APK keeps the
    // game's original resources.assets, so an asset under Assets/Resources would be
    // imported by the player build and then dropped again by stage_apk.py.
    private const string IconBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAQAAAAEACAYAAABccqhmAAAACXBIWXMAAAsTAAALEwEAmpwYAAABemlDQ1BfAAB4nJXRPYsTURTG8V+SlYVlxUILC4tBtDMhWSGoyBaJEmwsokKyVskk2Q0kmTCZRbYXbCwWLLTzpfELiLYWfgBBEATxA1iJoo0ukZkUWQQFn+p/n+ecc+/lkL8PK2XGkyRuNmpBq70VrH6Wk0sTOuFs6p/68X5R+67o/7XW689C/MJmOI0Tcpfx4k4yTfkLToQ7nR75FZyLW+0t8uXU317wlZS7C26lHN9s1smPEGwf4u4hHo9203tTpa9f709u3cBpnDLT1FATuOaquqqKi6qqijaUVPhL/6Os/7pIIBSZ2hMb2rYjcUmgrq6sqKKkLDC1q2tkKBToiYx1DE2yU18vSzoSQ5GJkkBD30RfnPlpTaBrL5u2I5KIhFk6kCgKjc2U0t3+ubPZ4PzG4hfrNY58ms+/nWX1AQf78/nPp/P5wTMKH3k9WfZHT7jwncL+0us+5NU9Tn5Yemcec+wuL99MO3EnswrIDwZ8fc7RNsffsnb7N7zpbFVROQYuAAAIgElEQVR4nO3dT2jfdx3H8V/WNE3arunauUog9A9WtmyjB1lFnAdB/AviYDuIVIYi6IRNxxAviuhFoRsIwgSFwladsIoTRMfUi3jaLiu0B/+sJKxszrKmaZMmTdpGchNP76/9fvP7Ja/H4/zmk1/S5Mnn8ObT4R6bwtTU1Go/v/61a9dKc2+88cZQ5x+Gstvqo8BmIwAQTAAgmABAMAGAYAIAwQQAggkABBMACCYAEMxa5gCv7FbXa9fcfvvtpbnr16/3urC6Wvu2FhYWymdOT0/7/eyYGwAEEwAIJgAQTAAgmABAMAGAYAIAwQQAggkABBMACGbVcp3Xdqsru03XdquruE0MDfn1qDpz5syG/GG5AUAwAYBgAgDBBACCCQAEEwAIJgAQTAAgmABAsA25vTSIj3LeuHGjNDc8PFw+c3R0tNf2Z921a1dfv36TM5tYWlpq/czRBp91dna2NHf27NmB+ptzA4BgAgDBBACCCQAEEwAIJgAQTAAgmABAMAGAYAIAwQZqLfFWHDp0qLTie9tt9ebt2bOn9bXRJuvFTVZRFxcXW1+Z3bp1a69tY2NjvX5q8njqUgfrxU3OXI+1YTcACCYAEEwAIJgAQDABgGACAMEEAIIJAAQTAAgmABCs/kTtJtFkvbeLtdWuXsWt2rZtW3n20qVL5dnqa8P9XsVtYrXBZ62ueFdXtteLGwAEEwAIJgAQTAAgmABAMAGAYAIAwQQAggkABBvoR0H/8uTXy6tYT/31tQ3xKGVXutgw62ITrslDo118/Sbm5+dbP3NmZmag/ubcACCYAEAwAYBgAgDBBACCCQAEEwAIJgAQTAAgmABAsIFaS/xfO3fuLO+CTk1NbYhV4K4ehXzmI0dLcw8+/ZPymT/6/CPl2VP/nC7Nzc7OdvKAacLabhfcACCYAEAwAYBgAgDBBACCCQAEEwAIJgAQTAAgmABAsOH1/oJ/O/H98nrvsWd/Vz53dHS0109d/F/21fXeJiYmJsqzH57Y1/oqcJNV7Hfffbc8+9Zbb236td0uuAFAMAGAYAIAwQQAggkABBMACCYAEEwAIJgAQLB13wT87A9/UZ4dHx/v6yZeE9VNxCaf8z333dXrpz1Td5Znl16pfV+2+waLGwAEEwAIJgAQTAAgmABAMAGAYAIAwQQAggkABBMACLbuDykeOnSo/Cjo4uJi+dy33367NPfAAw+Uzxwa6u87k6ur5R9V77mvfqY0d8+Xv1c+8/777y/PVld8d+zYUT5zZGSkPLu8vFyaW1lZKZ85PT296R8adQOAYAIAwQQAggkABBMACCYAEEwAIJgAQDABgGACAMHWfdXx4MGD5f3WnTt39jbCS79d6fdLx/Pz8+XZ3bt3t7qyu2bLli3l2bm5udLczMzMpl/vbcINAIIJAAQTAAgmABBMACCYAEAwAYBgAgDBBACCDfRWVJMHRJs8oLlRNhGbmJ2dbX27btu2beXZa9eutf71z507N9C/n5uBGwAEEwAIJgAQTAAgmABAMAGAYAIAwQQAggkABBMACDbcG2D9XgU9cOBA6/vFN2/e7HVhYmKi9TObrFdXV3wXFxdv4RPRNjcACCYAEEwAIJgAQDABgGACAMEEAIIJAAQTAAgmABAs7tXVI0eOlPdbr169Wj73jjvuKM2NjY31+qnJKm6TVeAbN26U5sbHx8tnXrx4sTx7+vTpuN/lNrgBQDABgGACAMEEAIIJAAQTAAgmABBMACCYAECwgX4UtIsNvyabeEtLS7fykaJcvny59TOb/FtV//2bbAz++JHPlVchn3jxpQ25iegGAMEEAIIJAAQTAAgmABBMACCYAEAwAYBgAgDBBACCDfT64t13311exdy+fXurj1euWVhYaP1R0KGh+o98dHS09bXlJg99NnmUs/p9NVmv3rt3b3l2eXm59Yded+/eXZ79wtH3lea+9bNfD9TfnBsABBMACCYAEEwAIJgAQDABgGACAMEEAIIJAAQTAAg20K8Cb9mypTx75cqVVldG1+zatas8W11x7WK9t8mK7zvvvFM+c3JysvXPum/fvvKZb775ZuuryNWV8aa/K58+el9p7sr5ufIu9g/+8KfO14bdACCYAEAwAYBgAgDBBACCCQAEEwAIJgAQTAAgWGubgPfee2/9tckONNnaq2rygObKykrr231NzM7Olub2799fPvOZhx8uzz528mTrZz556lR59vz586W5kZGR8pkvPP5QefaPL78+MNt9TbgBQDABgGACAMEEAIIJAAQTAAgmABBMACCYAEAwAYBgra0lHj58uLQ3e/Kxx8pnfu3558uzY2Njra/iNpmdn59vfWW5euaa4eHhvq1Mrzl+9OOluadefaWTVewLFy6U5nbs2NHrwk8/+dHS3KsL/y6feed4/bN+6fhz/9ffshsABBMACCYAEEwAIJgAQDABgGACAMEEAIIJAAQTAAjW2qvA1Vdxr/69vgr57LFj5dmvnDhRmpubm+t1YWZmpq+vvR44cGC17fXapz/4ifLs9vffVZo73qutDK959Pe/LM92seL73Q99oDy7/N7aa8NH/1X7Oa3589l/9LrmBgDBBACCCQAEEwAIJgAQTAAgmABAMAGAYAIAwdZ9e23//v31VbRNuLHXb/3++TdRfei1iUcfvKc8+8Jr58qzv3r8odLcKy+/Xj7ziRdf6vx31Q0AggkABBMACCYAEEwAIJgAQDABgGACAMEEAIIJAASLXoulPZOTk62vGDd56LO64vvtn/+m/Dv/nU99rPw97S1+1m+c+u1A/c25AUAwAYBgAgDBBACCCQAEEwAIJgAQTAAgmABAMAGAYAO1lgj/7cRTXyyv4l6anivNfXPAVnH7zQ0AggkABBMACCYAEEwAIJgAQDABgGACAMEEAHq5/gMHxcjjcDWmnwAAAABJRU5ErkJggg==";

    private static PortMenu instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }
        GameObject go = new GameObject("PortMenu");
        DontDestroyOnLoad(go);
        go.AddComponent<PortMenu>();
    }

    private sealed class Row
    {
        public int mode;
        public bool toggle;
        public RectTransform rect;
        public Image check;
    }

    // ---- shared state ---------------------------------------------------------------

    private Sprite iconSprite;
    private Sprite outlineSprite;
    private Sprite blockSprite;
    private TMP_FontAsset font;

    private Canvas canvas;
    private GameObject iconRoot;
    private RectTransform iconClickRect;
    private Image iconOverlay;
    private TextMeshProUGUI iconLabel;

    private GameObject blocker;
    private GameObject panelContainer;
    private RectTransform panelList;
    private readonly List<Row> rows = new List<Row>();

    private bool panelOpen;
    private int openedFrame = -1;
    private bool unmuteNextFrame;
    private readonly List<Behaviour> muted = new List<Behaviour>();

    private void Awake()
    {
        instance = this;
        iconSprite = LoadIcon();
        outlineSprite = MakeOutline(iconSprite);
        blockSprite = FindSprite("uiBlockNano");
    }

    // ---- per-frame ------------------------------------------------------------------

    private void Update()
    {
        // A tap that closes the panel must not also press the menu object underneath it.
        // The menu's raw-input objects stay disabled until the next frame, whatever order
        // the scripts run in.
        if (unmuteNextFrame)
        {
            unmuteNextFrame = false;
            MuteMenu(false);
        }
        if (!MenuUp())
        {
            Hide();
            return;
        }
        if (!Built())
        {
            Build();
        }
        if (!Built())
        {
            return;
        }
        if (iconRoot && !iconRoot.activeSelf)
        {
            iconRoot.SetActive(true);
        }
        if (panelOpen)
        {
            UpdatePanel();
            return;
        }
        if (Tap(out Vector2 p) && Over(iconClickRect, p))
        {
            OpenPanel();
        }
    }

    private void Hide()
    {
        if (panelOpen)
        {
            ClosePanel();
        }
        if (iconRoot && iconRoot.activeSelf)
        {
            iconRoot.SetActive(false);
        }
        if (panelContainer && panelContainer.activeSelf)
        {
            panelContainer.SetActive(false);
        }
        if (blocker && blocker.activeSelf)
        {
            blocker.SetActive(false);
        }
    }

    private static bool MenuUp()
    {
        PreRunScript p = PreRunScript.instance;
        if (!p || !p.mainCanvas)
        {
            return false;
        }
        if (WorldGeneration.world)
        {
            return false;
        }
        if (ScrollableText.textExists)
        {
            return false;
        }
        if (p.contentWarning && p.contentWarning.activeSelf)
        {
            return false;
        }
        if (p.runSettingsScreen && p.runSettingsScreen.activeSelf)
        {
            return false;
        }
        if (p.tutorialWarning && p.tutorialWarning.activeSelf)
        {
            return false;
        }
        if (p.creditsScreen && p.creditsScreen.activeSelf)
        {
            return false;
        }
        if (SettingsMenu.instance)
        {
            return false;
        }
        return true;
    }

    private bool Built()
    {
        PreRunScript p = PreRunScript.instance;
        return p && p.mainCanvas && canvas == p.mainCanvas
            && iconRoot && iconClickRect && panelContainer && panelList;
    }

    // ---- the scene icon -------------------------------------------------------------

    private void Build()
    {
        PreRunScript p = PreRunScript.instance;
        if (!p || !p.mainCanvas)
        {
            return;
        }
        Transform menuBg = p.mainCanvas.transform.Find("MenuBackground");
        Transform mp3 = menuBg ? menuBg.Find("MP3") : null;
        if (!mp3)
        {
            return;
        }
        canvas = p.mainCanvas;
        font = GeofruitFont();
        if (!blockSprite)
        {
            blockSprite = FindSprite("uiBlockNano");
        }
        if (panelOpen)
        {
            panelOpen = false;
            unmuteNextFrame = false;
            MuteMenu(false);
        }
        rows.Clear();
        BuildIcon(menuBg, mp3);
        if (!iconRoot || !iconClickRect)
        {
            if (iconRoot)
            {
                Destroy(iconRoot);
            }
            iconRoot = null;
            return;
        }
        BuildPanel();
    }

    private void BuildIcon(Transform menuBg, Transform mp3)
    {
        GameObject clone = Instantiate(mp3.gameObject, menuBg);
        clone.name = "Port_Icon";
        clone.transform.SetAsLastSibling();
        iconRoot = clone;

        RectTransform root = clone.GetComponent<RectTransform>();
        RectTransform source = mp3 as RectTransform;
        Vector2 basePos = root.anchoredPosition;
        float mouseScale = 0f;

        MenuParallax parallax = canvas.GetComponentInChildren<MenuParallax>();
        if (parallax && parallax.parallax != null && parallax.parallax.layers != null)
        {
            foreach (MenuParallax.ParallaxLayerInfo layer in parallax.parallax.layers)
            {
                if (layer.reference == source)
                {
                    basePos = layer.originalPos;
                    mouseScale = layer.mouseMoveScale;
                    break;
                }
            }
            // QoL puts its menu object on the foreground layer's scale; using the same
            // layer for the port icon keeps the two additions moving together.
            Transform experiment = menuBg.Find("Experiment");
            if (experiment)
            {
                foreach (MenuParallax.ParallaxLayerInfo layer in parallax.parallax.layers)
                {
                    if (layer.reference == experiment)
                    {
                        mouseScale = layer.mouseMoveScale;
                        break;
                    }
                }
            }
        }
        root.anchoredPosition = basePos;

        // The clone brings the radio's full-screen art and its click handler; keep the
        // object, its RectTransform and its children, and replace what it looks like.
        Image rootImage = clone.GetComponent<Image>();
        if (rootImage)
        {
            rootImage.sprite = null;
            rootImage.color = Color.clear;
            rootImage.raycastTarget = false;
        }

        Transform clickTransform = clone.transform.Find("Clickable");
        if (!clickTransform)
        {
            Destroy(clone);
            iconRoot = null;
            return;
        }
        AdaptiveButton adaptive = clickTransform.GetComponent<AdaptiveButton>();
        if (adaptive)
        {
            adaptive.enabled = false;
            Destroy(adaptive);
        }
        foreach (EventTrigger trigger in clickTransform.GetComponents<EventTrigger>())
        {
            Destroy(trigger);
        }
        UITooltip tooltip = clickTransform.GetComponent<UITooltip>();
        if (tooltip)
        {
            Destroy(tooltip);
        }
        Image clickImage = clickTransform.GetComponent<Image>();
        if (clickImage)
        {
            clickImage.sprite = null;
            clickImage.color = Color.clear;
            clickImage.raycastTarget = false;
            Destroy(clickImage);
        }

        iconClickRect = (RectTransform)clickTransform;
        iconClickRect.anchorMin = iconClickRect.anchorMax = new Vector2(0.5f, 0.5f);
        iconClickRect.pivot = new Vector2(0.5f, 0.5f);

        float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        float artUnits = 96f / scale;
        iconClickRect.sizeDelta = new Vector2(104f / scale, 104f / scale);

        Vector2 iconPos = LocalPoint(root,
            new Vector2(Screen.width * IconScreenX,
                Screen.height * (1f - IconScreenYFromTop)));
        iconClickRect.anchoredPosition = iconPos;

        Image art = NewImage("Art", root, iconSprite);
        RectTransform artRect = art.rectTransform;
        artRect.anchorMin = artRect.anchorMax = new Vector2(0.5f, 0.5f);
        artRect.pivot = new Vector2(0.5f, 0.5f);
        artRect.anchoredPosition = iconPos;
        artRect.sizeDelta = new Vector2(artUnits, artUnits);
        art.preserveAspect = true;
        art.raycastTarget = false;

        // QoL's overlay is the menu object's hover art; here it is the icon's silhouette,
        // so the fade highlights the creature without washing it out.
        Transform overlayTransform = clone.transform.Find("Overlay");
        iconOverlay = overlayTransform ? overlayTransform.GetComponent<Image>() : null;
        if (iconOverlay)
        {
            RectTransform overlayRect = iconOverlay.rectTransform;
            overlayRect.anchorMin = overlayRect.anchorMax = new Vector2(0.5f, 0.5f);
            overlayRect.pivot = new Vector2(0.5f, 0.5f);
            overlayRect.anchoredPosition = iconPos;
            overlayRect.sizeDelta = new Vector2(artUnits, artUnits);
            iconOverlay.sprite = outlineSprite;
            iconOverlay.color = new Color(1f, 1f, 1f, 0.025f);
            iconOverlay.raycastTarget = false;
            overlayTransform.SetAsLastSibling();
        }

        Transform textTransform = clone.transform.Find("Text");
        iconLabel = textTransform ? textTransform.GetComponent<TextMeshProUGUI>() : null;
        if (iconLabel)
        {
            UILocalizer localizer = iconLabel.GetComponent<UILocalizer>();
            if (localizer)
            {
                Destroy(localizer);
            }
            RectTransform labelRect = iconLabel.rectTransform;
            labelRect.anchorMin = labelRect.anchorMax = new Vector2(0.5f, 0.5f);
            labelRect.pivot = new Vector2(0.5f, 0.5f);
            labelRect.anchoredPosition = iconPos + new Vector2(0f, -110f);
            iconLabel.text = "Port\nSettings";
            if (font)
            {
                iconLabel.font = font;
            }
            iconLabel.color = new Color(1f, 1f, 1f, 0f);
            iconLabel.alignment = TextAlignmentOptions.Center;
            iconLabel.enableWordWrapping = false;
            iconLabel.raycastTarget = false;
        }

        PortMenuButton button = clickTransform.gameObject.AddComponent<PortMenuButton>();
        button.overlay = iconOverlay;
        button.label = iconLabel;

        if (parallax && parallax.parallax != null && parallax.parallax.layers != null)
        {
            bool registered = false;
            foreach (MenuParallax.ParallaxLayerInfo layer in parallax.parallax.layers)
            {
                if (layer.reference == root)
                {
                    registered = true;
                    break;
                }
            }
            if (!registered)
            {
                parallax.parallax.layers.Add(new MenuParallax.ParallaxLayerInfo
                {
                    reference = root,
                    mouseMoveScale = mouseScale,
                    originalPos = basePos
                });
            }
        }
    }

    // QoL turns a screen point into the clone's own local point before placing the
    // Clickable, which is why its object stays on the floor at every aspect ratio.
    private static Vector2 LocalPoint(RectTransform root, Vector2 screen)
    {
        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(root, screen, null, out local))
        {
            return Vector2.zero;
        }
        // anchoredPosition for a centred anchor is measured from the parent rect's centre,
        // while local coordinates start at its pivot.
        return local - new Vector2((0.5f - root.pivot.x) * root.rect.width,
            (0.5f - root.pivot.y) * root.rect.height);
    }

    // ---- QoL-style options list -----------------------------------------------------

    private void BuildPanel()
    {
        // A clear full-screen raycast target behind the list: QoL relies on its Harmony
        // patch to drop menu clicks, the port has no Harmony at runtime, so the uGUI load
        // and preset controls are covered while the list is up.
        Image shield = NewImage("PortPanelShield", canvas.transform, null);
        RectTransform shieldRect = shield.rectTransform;
        shieldRect.anchorMin = Vector2.zero;
        shieldRect.anchorMax = Vector2.one;
        shieldRect.offsetMin = Vector2.zero;
        shieldRect.offsetMax = Vector2.zero;
        shield.color = new Color(0f, 0f, 0f, 0f);
        shield.raycastTarget = true;
        blocker = shield.gameObject;
        blocker.SetActive(false);

        GameObject main = new GameObject("PortOptionsButton", typeof(RectTransform));
        main.transform.SetParent(canvas.transform, false);
        main.transform.SetAsLastSibling();
        panelContainer = main;
        RectTransform mainRect = (RectTransform)main.transform;
        mainRect.anchorMin = mainRect.anchorMax = new Vector2(0f, 1f);
        mainRect.pivot = new Vector2(0.5f, 1f);
        mainRect.anchoredPosition = new Vector2(1630f, -90f);

        VerticalLayoutGroup mainLayout = main.AddComponent<VerticalLayoutGroup>();
        mainLayout.spacing = 15f;
        mainLayout.childAlignment = TextAnchor.MiddleCenter;
        mainLayout.childControlHeight = false;
        mainLayout.childForceExpandHeight = false;
        mainLayout.childControlWidth = false;
        mainLayout.childForceExpandWidth = false;
        ContentSizeFitter mainFit = main.AddComponent<ContentSizeFitter>();
        mainFit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        mainFit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        GameObject list = new GameObject("PortOptionsList",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        list.transform.SetParent(main.transform, false);
        panelList = (RectTransform)list.transform;
        Image listImage = list.GetComponent<Image>();
        listImage.sprite = blockSprite;
        listImage.type = Image.Type.Sliced;
        listImage.color = new Color(1f, 1f, 1f, 0.5f);
        list.AddComponent<LayoutElement>().minWidth = 580f;

        VerticalLayoutGroup listLayout = list.AddComponent<VerticalLayoutGroup>();
        listLayout.childControlHeight = false;
        listLayout.childControlWidth = false;
        listLayout.childForceExpandHeight = false;
        listLayout.childForceExpandWidth = false;
        listLayout.spacing = 10f;
        listLayout.padding = new RectOffset(15, 15, 10, 10);
        ContentSizeFitter listFit = list.AddComponent<ContentSizeFitter>();
        listFit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        listFit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

        string[] names = { "Touch: auto", "Touch: always", "Touch: never" };
        string[] notes =
        {
            "a pad hides it while connected; otherwise touch takes back",
            "the touch controls stay, even with a pad or a mouse",
            "the touch controls never appear: keyboard and pad only"
        };
        int[] modes = { PortTouchMode.Auto, PortTouchMode.ForceTouch, PortTouchMode.ForceOff };
        for (int i = 0; i < modes.Length; i++)
        {
            rows.Add(AddRow(list.transform, names[i], notes[i], modes[i]));
        }

        rows.Add(AddRow(list.transform, "Force vibration off",
            "vibration comes from the GamepadSupport mod; mute it here", 0, true));

        Refresh();
        panelContainer.SetActive(false);
    }

    private Row AddRow(Transform parent, string name, string note, int mode, bool toggle = false)
    {
        Row row = new Row { mode = mode, toggle = toggle };

        GameObject rowGo = new GameObject("Row_" + name, typeof(RectTransform));
        rowGo.transform.SetParent(parent, false);
        row.rect = (RectTransform)rowGo.transform;
        row.rect.sizeDelta = new Vector2(550f, 40f);

        HorizontalLayoutGroup layout = rowGo.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        layout.childControlHeight = false;
        layout.childControlWidth = false;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.padding = new RectOffset(0, 0, 4, 4);

        GameObject box = new GameObject("Background",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        box.transform.SetParent(rowGo.transform, false);
        ((RectTransform)box.transform).sizeDelta = new Vector2(32.4f, 32.4f);
        Image boxImage = box.GetComponent<Image>();
        boxImage.sprite = blockSprite;
        boxImage.type = Image.Type.Sliced;
        boxImage.raycastTarget = true;

        GameObject check = new GameObject("Checkmark",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        check.transform.SetParent(box.transform, false);
        RectTransform checkRect = (RectTransform)check.transform;
        checkRect.sizeDelta = new Vector2(20f, 20f);
        checkRect.anchorMin = checkRect.anchorMax = new Vector2(0.5f, 0.5f);
        checkRect.anchoredPosition = Vector2.zero;
        row.check = check.GetComponent<Image>();
        row.check.color = Color.white;
        row.check.raycastTarget = false;

        GameObject labelGo = new GameObject("Label",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        labelGo.transform.SetParent(rowGo.transform, false);
        ((RectTransform)labelGo.transform).sizeDelta = new Vector2(550f, 40f);
        TextMeshProUGUI label = labelGo.GetComponent<TextMeshProUGUI>();
        if (font)
        {
            label.font = font;
        }
        label.fontSize = 16f;
        label.enableWordWrapping = false;
        label.raycastTarget = true;
        label.text = name + "\n<color=#aaaaaa><size=80%>" + note + "</size></color>";
        return row;
    }

    private void Refresh()
    {
        PortTouchConfig cfg = PortTouchControls.Config;
        int mode = cfg != null ? cfg.touchMode : PortTouchMode.Auto;
        bool vibrationOff = cfg != null && cfg.forceVibrationOff;
        for (int i = 0; i < rows.Count; i++)
        {
            bool on = rows[i].toggle ? vibrationOff : rows[i].mode == mode;
            rows[i].check.gameObject.SetActive(on);
        }
    }

    private void OpenPanel()
    {
        panelOpen = true;
        openedFrame = Time.frameCount;
        Refresh();
        panelContainer.SetActive(true);
        blocker.SetActive(true);
        MuteMenu(true);
        // QoL closes its own geofruit list when another menu opens; do the same so the two
        // lists never stack on the same corner.
        GameObject qolList = GameObject.Find("QoLOptionsList");
        if (qolList && qolList.activeSelf)
        {
            qolList.SetActive(false);
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)panelContainer.transform);
        LayoutRebuilder.ForceRebuildLayoutImmediate(panelList);
        Debug.Log("PORT menu: port settings opened");
    }

    private void ClosePanel()
    {
        if (!panelOpen)
        {
            return;
        }
        panelOpen = false;
        if (panelContainer)
        {
            panelContainer.SetActive(false);
        }
        if (blocker)
        {
            blocker.SetActive(false);
        }
        unmuteNextFrame = true;
        Debug.Log("PORT menu: port settings closed");
    }

    private void UpdatePanel()
    {
        if (!Tap(out Vector2 p) || Time.frameCount == openedFrame)
        {
            return;
        }
        for (int i = 0; i < rows.Count; i++)
        {
            if (Over(rows[i].rect, p))
            {
                if (rows[i].toggle)
                {
                    ToggleVibration();
                }
                else
                {
                    SetMode(rows[i].mode);
                }
                return;
            }
        }
        if (!Over(panelList, p))
        {
            ClosePanel();
        }
    }

    private void SetMode(int mode)
    {
        PortTouchConfig cfg = PortTouchControls.Config ?? PortTouchSkin.LoadConfig(null);
        PortTouchControls.Config = cfg;
        cfg.enabled = true;
        if (cfg.touchMode == mode)
        {
            Refresh();
            return;
        }
        cfg.touchMode = mode;
        PortTouchMode.Poll(cfg);
        Refresh();
        SaveConfig(cfg, "PORT menu: touch mode " + mode + " saved");
    }

    private void ToggleVibration()
    {
        PortTouchConfig cfg = PortTouchControls.Config ?? PortTouchSkin.LoadConfig(null);
        PortTouchControls.Config = cfg;
        cfg.forceVibrationOff = !cfg.forceVibrationOff;
        if (cfg.forceVibrationOff)
        {
            PortPad.MuteRumble();
        }
        Refresh();
        SaveConfig(cfg, "PORT menu: force vibration off "
            + (cfg.forceVibrationOff ? "on" : "off") + " saved");
    }

    private static void SaveConfig(PortTouchConfig cfg, string message)
    {
        try
        {
            Directory.CreateDirectory(PortTouchSkin.Root);
            File.WriteAllText(PortTouchSkin.ConfigPath, JsonUtility.ToJson(cfg, true));
            Debug.Log(message);
        }
        catch (Exception e)
        {
            Debug.LogWarning("PORT menu: could not save touch.json: " + e.Message);
        }
    }

    // The menu's own objects click on raw Input.mousePosition; while the panel is up they
    // must not also fire from the same tap.
    private void MuteMenu(bool mute)
    {
        if (mute)
        {
            muted.Clear();
            foreach (AdaptiveButton b in FindObjectsOfType<AdaptiveButton>())
            {
                if (b.enabled)
                {
                    b.enabled = false;
                    muted.Add(b);
                }
            }
            foreach (MonoBehaviour mb in FindObjectsOfType<MonoBehaviour>())
            {
                if (mb.enabled && mb.GetType().Name == "QoLMenuButton")
                {
                    mb.enabled = false;
                    muted.Add(mb);
                }
            }
            return;
        }
        for (int i = 0; i < muted.Count; i++)
        {
            Behaviour b = muted[i];
            if (b)
            {
                b.enabled = true;
            }
        }
        muted.Clear();
    }

    // ---- resources ------------------------------------------------------------------

    private static Sprite LoadIcon()
    {
        Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!tex.LoadImage(Convert.FromBase64String(IconBase64)))
        {
            Debug.LogWarning("PORT menu: embedded game.png is corrupt");
            return null;
        }
        tex.filterMode = FilterMode.Point;
        tex.wrapMode = TextureWrapMode.Clamp;
        return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
    }

    // QoL's menu overlay (geofruitOverlay) is a transparent full-screen image holding a
    // thin white outline of the object at its place in the camp; here the same idea is a
    // sprite the size of the icon: a hairline halo just outside the silhouette, nothing
    // inside it, so fade-in at hover highlights the creature without washing it out.
    private static Sprite MakeOutline(Sprite source)
    {
        if (!source)
        {
            return null;
        }
        Texture2D tex = source.texture;
        int w = tex.width;
        int h = tex.height;
        Color32[] src = tex.GetPixels32();
        Color32[] px = new Color32[w * h];
        const int grow = 3;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                int a = 0;
                if (src[i].a <= 16)
                {
                    for (int dy = -grow; dy <= grow && a < 255; dy++)
                    {
                        int yy = y + dy;
                        if (yy < 0 || yy >= h)
                        {
                            continue;
                        }
                        for (int dx = -grow; dx <= grow; dx++)
                        {
                            int xx = x + dx;
                            if (xx < 0 || xx >= w || src[yy * w + xx].a <= 16)
                            {
                                continue;
                            }
                            int d = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
                            int v = (grow - d + 1) * 255 / grow;
                            if (v > a)
                            {
                                a = v;
                            }
                        }
                    }
                }
                px[i] = new Color32(255, 255, 255, (byte)a);
            }
        }
        Texture2D outline = new Texture2D(w, h, TextureFormat.RGBA32, false);
        outline.filterMode = FilterMode.Point;
        outline.wrapMode = TextureWrapMode.Clamp;
        outline.SetPixels32(px);
        outline.Apply();
        return Sprite.Create(outline, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f),
            100f, 0, SpriteMeshType.FullRect);
    }

    private static Sprite FindSprite(string name)
    {
        Sprite[] sprites = Resources.FindObjectsOfTypeAll<Sprite>();
        for (int i = 0; i < sprites.Length; i++)
        {
            if (sprites[i] && sprites[i].name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return sprites[i];
            }
        }
        return null;
    }

    // QoL's geofruit font lookup: the game's retro pixel font, not the body font.
    private static TMP_FontAsset GeofruitFont()
    {
        TMP_FontAsset[] fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        string[] keys =
        {
            "Retro Pixel Extended", "Retro Gaming Extended",
            "retrogamingextended", "Retro GamingPix"
        };
        for (int k = 0; k < keys.Length; k++)
        {
            for (int i = 0; i < fonts.Length; i++)
            {
                if (fonts[i] && fonts[i].name.IndexOf(keys[k], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return fonts[i];
                }
            }
        }
        PreRunScript p = PreRunScript.instance;
        if (p && p.versionText && p.versionText.font)
        {
            return p.versionText.font;
        }
        return TMP_Settings.defaultFontAsset;
    }

    // ---- small helpers --------------------------------------------------------------

    private static bool Tap(out Vector2 pos)
    {
        if (Input.touchCount > 0)
        {
            Touch t = Input.GetTouch(0);
            if (t.phase == TouchPhase.Began)
            {
                pos = t.position;
                return true;
            }
        }
        if (Input.GetMouseButtonDown(0))
        {
            pos = Input.mousePosition;
            return true;
        }
        pos = Vector2.zero;
        return false;
    }

    private static bool Over(RectTransform rect, Vector2 p)
    {
        return rect && RectTransformUtility.RectangleContainsScreenPoint(rect, p, null);
    }

    private Image NewImage(string name, Transform parent, Sprite sprite)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);
        Image img = go.GetComponent<Image>();
        img.sprite = sprite;
        img.raycastTarget = false;
        return img;
    }

    private void OnDestroy()
    {
        MuteMenu(false);
        if (iconSprite)
        {
            Destroy(iconSprite.texture);
            Destroy(iconSprite);
        }
        if (outlineSprite)
        {
            Destroy(outlineSprite.texture);
            Destroy(outlineSprite);
        }
        if (instance == this)
        {
            instance = null;
        }
    }
}

// One menu object's hover behaviour, copied from QoL's QoLMenuButton: the overlay's alpha
// follows the distance to the pointer (1 on the object, 0.025 far away), the label appears
// only while the pointer is on it, and both are lerped at unscaled time so a paused menu
// still animates. PortMenu owns the tap itself, next to the other raw menu input.
public sealed class PortMenuButton : MonoBehaviour
{
    public Image overlay;
    public TextMeshProUGUI label;

    private RectTransform rect;
    private Vector3 lastMousePosition;
    private float lastDistanceToCursor = 99999f;

    private void Start()
    {
        rect = (RectTransform)transform;
    }

    private void OnEnable()
    {
        lastMousePosition = new Vector3(-99999f, -99999f, 0f);
        lastDistanceToCursor = 99999f;
    }

    private void Update()
    {
        if (!rect)
        {
            rect = (RectTransform)transform;
        }
        Vector3 mouse = Input.mousePosition;
        if (mouse != lastMousePosition)
        {
            lastMousePosition = mouse;
            lastDistanceToCursor = DistanceToCursor(mouse);
        }
        float distance = lastDistanceToCursor;
        if (OverlayBlocked())
        {
            distance = 99999f;
        }
        float overlayAlpha = Mathf.Max(1f - distance * 0.005f, 0.025f);
        if (overlay)
        {
            overlay.color = Color.Lerp(overlay.color,
                new Color(1f, 1f, 1f, overlayAlpha), Time.unscaledDeltaTime * 3f);
        }
        float labelAlpha = distance <= 0f ? 1f : 0f;
        if (label)
        {
            label.color = Color.Lerp(label.color,
                new Color(1f, 1f, 1f, labelAlpha), Time.unscaledDeltaTime * 3f);
        }
    }

    // QoL hides the hover when another menu screen (run settings, warnings, credits, the
    // intro text or the settings menu) owns the mouse.
    private static bool OverlayBlocked()
    {
        PreRunScript p = PreRunScript.instance;
        if (!p)
        {
            return true;
        }
        bool modal = (p.runSettingsScreen && p.runSettingsScreen.activeSelf)
            || (p.contentWarning && p.contentWarning.activeSelf)
            || (p.tutorialWarning && p.tutorialWarning.activeSelf)
            || ScrollableText.textExists || SettingsMenu.instance;
        if (modal)
        {
            return true;
        }
        return p.creditsScreen && p.creditsScreen.activeSelf;
    }

    private float DistanceToCursor(Vector3 mouse)
    {
        if (!rect)
        {
            return 99999f;
        }
        Vector2 local;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, mouse, null, out local);
        Rect r = rect.rect;
        if (r.Contains(local))
        {
            return 0f;
        }
        float x = Mathf.Clamp(local.x, r.xMin, r.xMax);
        float y = Mathf.Clamp(local.y, r.yMin, r.yMax);
        return Vector2.Distance(local, new Vector2(x, y));
    }
}
