using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Android port: touch controls, part 2 of 3 -- what a finger means.
//
// The game has no touch scheme: it reads keys and one pointer (Input.mousePosition), and
// its left/right mouse buttons are two different layers (use the item in hand / pick up,
// drag, interact). This class turns fingers into exactly that, with no on-screen button
// for either mouse button:
//
//   * a finger is the mouse. The game's pointer sits under it while it is down.
//   * a finger landing on something the right button would take (an item, the player, a
//     usable object, inventory icons, or anything at all while the radial menu is open)
//     is the right button, held until the finger lifts: pick up, drag and drop, open the
//     radial, use the object. Anywhere else it is the left button: attack, mine, aim.
//     That mirrors what the game itself highlights under the cursor.
//   * a finger starting in the left 40% of the screen drives the fixed movement stick
//     (unless it lands on something usable there); a quick flick up on it jumps.
//   * the right cluster is hand, swap, spec and jump. Holding spec swaps the other three
//     for throw, bark and ragdoll (crawl); sliding onto one fires it.
//   * rack and unload sit behind an edge tab, and a close button exists only while
//     something can be closed.
//
// The scheme reaches the game through PortInput, never by faking engine events. Virtual
// keys are stored per game action ("attack", "jump", ...) and matched against the key the
// action is bound to at the moment of the query. Down/Up last exactly one frame, as the
// game expects, and a tap is always held for one full frame so it cannot vanish.
public static class PortTouchControls
{
    public const int Held = 0;
    public const int Down = 1;
    public const int Up = 2;

    public enum Act
    {
        Left, Right, Up, Down, Jump, Attack, Interact, Pause, Inventory, Wounds, Craft,
        Swap, Throw, Crawl, Bark, Rack, Unload, Alt, Count
    }

    private static readonly string[] Names =
    {
        "left", "right", "up", "down", "jump", "attack", "iteminteract", "pause", "toggleinventory",
        "woundview", "craft", "switchhands", "throw", "ragdoll", "bark", "marksmanrack", "marksmanunload", "altview"
    };

    private enum Role { None, Stick, World, Ui, Button }

    private sealed class Contact
    {
        public int id;
        public Role role;
        public Vector2 start;
        public Vector2 pos;
        public float t0;
        public bool ended;
        public bool dead;
        public bool seen;

        // key this contact holds (an Act, or -1) and when it may go down
        public int act = -1;
        public float downAt;
        public bool sent;
        public int sentFrame;

        // the contact moves the game's pointer
        public bool pointer;
        public Vector2 offset;

        // buttons
        public int kind; // 0 none, 1 jump, 2 handle, 3 cell, 4 close, 5 hand, 6 swap, 7 spec
        public int cell;
        public int extra = -1;  // spec: the extra action the finger reached (0 throw, 1 bark, 2 ragdoll)
        public bool fired;      // hand button: the long-press action already ran
        public bool itemTap;    // grab mode: started on an item (candidate for the quick pickup)
        public bool wantCarry;  // ended as a quick tap: keep the item grabbed
        public bool carryDrop;  // the touch that places a carried item

        // stick
        public Vector2 anchor;
        public bool l, r, u, d, flick;
        public float[] st = new float[8];
        public float[] sy = new float[8];
        public int si;
    }

    public static PortTouchConfig Config;

    // the touch layer is in charge (a run is on screen and nothing modal is open)
    public static bool Active { get; private set; }

    // movement controls make sense now (no panel, minigame or cutscene took over)
    public static bool Usable { get; private set; }

    // something can be closed with the close button
    public static bool Closable { get; private set; }

    public static bool PanelOpen { get; private set; }

    public static bool CrawlOn { get; private set; }

    // The hand button: fingers in the world grab (right button + Ctrl highlight) instead of attack.
    public static bool GrabMode { get; private set; }

    private static bool carry;
    private static float carryAt;
    private static Vector2 carryPos;
    private static int pointerHold;

    // no finger is aiming: the pointer is only parked, so hover tooltips and highlights stay off
    public static bool PointerHidden
    {
        get { EnsurePolled(); return Active && !fingerPointer; }
    }

    private static readonly bool[] held = new bool[(int)Act.Count];
    private static readonly int[] downFrame = new int[(int)Act.Count];
    private static readonly int[] upFrame = new int[(int)Act.Count];
    private static readonly bool[] want = new bool[(int)Act.Count];
    private static readonly int[] tapFrame = new int[(int)Act.Count];

    private static readonly List<Contact> contacts = new List<Contact>();
    private static readonly List<RaycastResult> uiHits = new List<RaycastResult>();
    private static int lastFrame = -1;
    private static float panelUntil;
    private static Vector2 pointer = new Vector2(-1f, -1f);
    private static bool fingerPointer;
    private static float facing = 1f;
    private static int itemMask = -1;
    private static int bodyMask;
    private static int objectMask;

    // ---- queries from PortInput ---------------------------------------------------

    public static bool Query(KeyCode key, int mode)
    {
        EnsurePolled();
        if (!Active || key == KeyCode.None)
        {
            return false;
        }
        int frame = Time.frameCount;
        for (int i = 0; i < (int)Act.Count; i++)
        {
            bool live = held[i] || upFrame[i] == frame;
            if (!live)
            {
                continue;
            }
            bool match = KeyBinds.GetBind(Names[i]) == key
                || (i == (int)Act.Attack && key == KeyCode.Mouse0)
                || (i == (int)Act.Interact && key == KeyCode.Mouse1);
            if (!match)
            {
                continue;
            }
            switch (mode)
            {
                case Held:
                    if (held[i]) return true;
                    break;
                case Down:
                    if (held[i] && downFrame[i] == frame) return true;
                    break;
                default:
                    if (!held[i] && upFrame[i] == frame) return true;
                    break;
            }
        }
        return false;
    }

    public static Vector3 Pointer(Vector3 real)
    {
        EnsurePolled();
        if (!Active)
        {
            return real;
        }
        return new Vector3(pointer.x, pointer.y, 0f);
    }

    // ---- the per-frame step ---------------------------------------------------------

    public static void EnsurePolled()
    {
        int frame = Time.frameCount;
        if (frame == lastFrame)
        {
            return;
        }
        lastFrame = frame;
        if (Config == null)
        {
            Config = PortTouchSkin.LoadConfig(null);
        }
        PortTouchMode.Poll(Config);
        bool was = Active;
        Active = ComputeActive();
        // Unity's own mouse emulation would turn every finger (the stick's too) into a
        // left click at its position; the touch layer decides what a finger means instead.
        // Switching it off while a finger is still on the glass can leave the emulated
        // mouse button stuck down (Unity sent the down but will not send the up), which
        // PortTouchMode would then read as a real mouse. Wait for the glass to clear.
        if (!Active || Input.touchCount == 0)
        {
            Input.simulateMouseWithTouches = !Active;
        }
        if (!Active)
        {
            if (was)
            {
                ReleaseAll();
            }
            return;
        }
        if (!was)
        {
            pointer = RestPoint();
        }
        PortTouchLayout.Update(Config);
        UpdateContext();
        GatherTouches();
        Array.Clear(want, 0, want.Length);
        TickContacts();
        if (CrawlOn)
        {
            want[(int)Act.Crawl] = true;
        }
        if (carry && Time.unscaledTime > carryAt + 0.4f)
        {
            PlayerCamera cpc = PlayerCamera.main;
            if (cpc && !cpc.dragItem)
            {
                carry = false; // the game let go of it by itself
            }
        }
        if (carry)
        {
            want[(int)Act.Interact] = true;
        }
        for (int i = 0; i < (int)Act.Count; i++)
        {
            if (tapFrame[i] == frame)
            {
                want[i] = true;
            }
            SetHeld(i, want[i]);
        }
        if (PanelOpen && Time.unscaledTime > panelUntil && !HasButtonContact())
        {
            PanelOpen = false;
        }
        TickPointer();
    }

    private static bool ComputeActive()
    {
        if (Config == null || !Config.enabled)
        {
            return false;
        }
        if (!PortTouchMode.AllowsTouch(Config))
        {
            return false;
        }
        PlayerCamera pc = PlayerCamera.main;
        if (!pc || !pc.body || !WorldGeneration.world)
        {
            return false;
        }
        if (PauseHandler.paused || pc.didDeathScreen)
        {
            return false;
        }
        if (ConsoleScript.instance && ConsoleScript.instance.active)
        {
            return false;
        }
        if (pc.itemCustomizer && pc.itemCustomizer.activeSelf)
        {
            return false;
        }
        return true;
    }

    private static bool InMinigame()
    {
        return MinigameBase.main && MinigameBase.main.currentMinigame;
    }

    private static void UpdateContext()
    {
        PlayerCamera pc = PlayerCamera.main;
        bool cutscene = WorldGeneration.world.cutsceneActive;
        bool panelUi = (pc.woundView && pc.woundView.activeSelf)
            || (pc.craftingPanel && pc.craftingPanel.activeSelf)
            || (pc.tradeMenu && pc.tradeMenu.activeSelf);
        Usable = !cutscene && !panelUi && !InMinigame() && !pc.body.forceNoMovement;
        bool minigameExit = InMinigame() && MinigameBase.main.currentMinigame.CanExit();
        // the wound, craft and inventory menus close the way they open: with their own controls
        Closable = !cutscene && (minigameExit || LiquidTransfer.instance || ScrollableText.textExists);
        if (!Usable)
        {
            PanelOpen = false;
        }
    }

    // ---- keys ------------------------------------------------------------------------

    private static void SetHeld(int a, bool on)
    {
        if (on)
        {
            if (!held[a])
            {
                held[a] = true;
                downFrame[a] = Time.frameCount;
            }
        }
        else if (held[a])
        {
            held[a] = false;
            upFrame[a] = Time.frameCount;
        }
    }

    private static void Tap(Act a)
    {
        tapFrame[(int)a] = Time.frameCount;
    }

    private static void ReleaseAll()
    {
        for (int i = 0; i < (int)Act.Count; i++)
        {
            SetHeld(i, false);
        }
        contacts.Clear();
        PanelOpen = false;
        CrawlOn = false;
        carry = false;
        fingerPointer = false;
    }

    // ---- touches -----------------------------------------------------------------------

    private struct Raw
    {
        public int id;
        public TouchPhase phase;
        public Vector2 pos;
    }

    private static readonly List<Raw> raws = new List<Raw>();

    private static void GatherTouches()
    {
        raws.Clear();
        for (int i = 0; i < Input.touchCount; i++)
        {
            Touch t = Input.GetTouch(i);
            raws.Add(new Raw { id = t.fingerId, phase = t.phase, pos = t.position });
        }
        AddInjected();
        foreach (Contact c in contacts)
        {
            c.seen = false;
        }
        foreach (Raw raw in raws)
        {
            Contact c = Find(raw.id);
            bool ending = raw.phase == TouchPhase.Ended || raw.phase == TouchPhase.Canceled;
            if (c == null)
            {
                c = Begin(raw);
                if (c == null)
                {
                    continue;
                }
            }
            c.seen = true;
            if (c.ended)
            {
                continue;
            }
            c.pos = raw.pos;
            if (c.role == Role.Stick)
            {
                StickMove(c);
            }
            if (ending)
            {
                End(c);
            }
        }
        foreach (Contact c in contacts)
        {
            if (!c.seen && !c.ended)
            {
                End(c);
            }
        }
    }

    private static Contact Find(int id)
    {
        foreach (Contact c in contacts)
        {
            if (c.id == id && !c.dead)
            {
                return c;
            }
        }
        return null;
    }

    private static bool HasButtonContact()
    {
        foreach (Contact c in contacts)
        {
            if (c.role == Role.Button && !c.ended)
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasRole(Role role)
    {
        foreach (Contact c in contacts)
        {
            if (c.role == role && !c.ended)
            {
                return true;
            }
        }
        return false;
    }

    private static void Log(string text)
    {
        if (Config != null && Config.log)
        {
            Debug.Log("PORT touch: " + text);
        }
    }

    private static Contact Begin(Raw raw)
    {
        Vector2 p = raw.pos;
        float now = Time.unscaledTime;
        Contact c = new Contact { id = raw.id, start = p, pos = p, t0 = now };
        contacts.Add(c);
        PortTouchLayout L = PortTouchLayout.I;

        // a quick-picked item is waiting for the touch that places it
        if (carry)
        {
            c.role = Role.World;
            c.pointer = true;
            c.carryDrop = true;
            Log("carry drop at " + p);
            return c;
        }

        // 1. the controls the layer draws
        if (PanelOpen)
        {
            int cell = L.HitCell(p);
            if (cell >= 0)
            {
                BeginCell(c, cell);
                return c;
            }
            if (L.handle.Contains(p))
            {
                c.role = Role.Button;
                c.kind = 2;
                PanelOpen = false;
                Log("handle: close panel");
                return c;
            }
            PanelOpen = false; // a touch elsewhere closes the panel and then acts as usual
        }
        else if (Usable && !Config.hideHandle && CellCount() > 0 && L.handle.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 2;
            PanelOpen = true;
            panelUntil = now + Config.panelIdleSeconds;
            Log("handle: open panel");
            return c;
        }
        if (Closable && L.close.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 4;
            Tap(Act.Pause);
            Log("close");
            return c;
        }
        // while spec is held its neighbours' cells belong to the extra actions
        if (Usable && SpecOpen && (L.jump.Contains(p) || L.swap.Contains(p) || L.hand.Contains(p) || L.spec.Contains(p)))
        {
            c.role = Role.Button;
            c.kind = 0;
            return c;
        }
        if (Usable && L.spec.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 7;
            Log("spec");
            return c;
        }
        if (Usable && Config.jumpButton && L.jump.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 1;
            Hold(c, Act.Jump, 0f);
            Log("jump button");
            return c;
        }
        if (Usable && L.swap.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 6;
            Tap(Act.Swap);
            Log("swap");
            return c;
        }
        if (Usable && L.hand.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 5;
            Log("hand button down");
            return c;
        }

        // a minigame's hand works by the left button wherever the finger is. Asking the
        // interface first would give its own panel no click at all, and an inventory slot
        // hidden under it the right button, which closes the minigame.
        if (InMinigame() && !HasRole(Role.World) && !HasRole(Role.Ui))
        {
            c.role = Role.World;
            c.pointer = true;
            Hold(c, Act.Attack, 0f);
            Log("minigame at " + p);
            return c;
        }

        // 2. the game's own interface under the finger
        int ui = ClassifyUi(p);
        if (ui != 0)
        {
            c.role = Role.Ui;
            c.pointer = true;
            if (ui == 2)
            {
                Hold(c, Act.Interact, 0f);
            }
            Log("ui " + (ui == 2 ? "drag" : "plain") + " at " + p);
            return c;
        }

        // the gaps between the cluster's buttons (and the corner they leave empty) are not the
        // world: a finger that misses a button must not move the cursor or hit something
        if (Usable && L.clusterZone.Contains(p))
        {
            c.role = Role.Button;
            c.kind = 0;
            return c;
        }

        // 3. the stick. Its zone is large, so things that can be picked or used inside it
        // still belong to the world.
        if (Usable && !HasRole(Role.Stick) && L.stickZone.Contains(p))
        {
            Vector2 at;
            bool item;
            bool usableHere = ClassifyWorld(p, out at, out item);
            PlayerCamera spc = PlayerCamera.main;
            bool world = (spc && spc.radialOpen) || (GrabMode ? item : usableHere);
            if (!world)
            {
                c.role = Role.Stick;
                Log("stick");
                return c;
            }
        }

        // 4. the world
        if (HasRole(Role.World) || HasRole(Role.Ui))
        {
            // a second pointing finger is ignored; it must not steal the first one's keys
            c.role = Role.Button;
            c.kind = 0;
            return c;
        }
        c.role = Role.World;
        Vector2 snapped;
        bool onItem;
        bool interact = ClassifyWorld(p, out snapped, out onItem);
        c.itemTap = GrabMode && onItem;
        c.pointer = true;
        c.offset = snapped - p;
        if (interact)
        {
            Hold(c, Act.Interact, 0f);
        }
        else
        {
            bool instant = InMinigame() || LiquidTransfer.instance;
            Hold(c, Act.Attack, instant ? 0f : Config.attackLeadSeconds);
        }
        Log((interact ? "interact" : "attack") + " at " + p);
        return c;
    }

    private static void Hold(Contact c, Act a, float lead)
    {
        c.act = (int)a;
        c.downAt = Time.unscaledTime + lead;
    }

    private static void End(Contact c)
    {
        c.ended = true;
        if (c.role == Role.Button && c.kind == 3)
        {
            panelUntil = Time.unscaledTime + Config.panelIdleSeconds;
        }
        if (c.role == Role.Button && c.kind == 5 && !c.fired)
        {
            GrabMode = !GrabMode;
            carry = false;
            Log("grab mode " + GrabMode);
        }
        if (c.carryDrop)
        {
            carry = false;
        }
        else if (c.itemTap && c.act == (int)Act.Interact)
        {
            float tapPx = Config.quickTapMoveArt * PortTouchLayout.I.scale;
            c.wantCarry = Time.unscaledTime - c.t0 <= Config.quickTapSeconds && Vector2.Distance(c.pos, c.start) <= tapPx;
        }
    }

    private static void TickContacts()
    {
        int frame = Time.frameCount;
        float now = Time.unscaledTime;
        for (int i = contacts.Count - 1; i >= 0; i--)
        {
            Contact c = contacts[i];
            if (c.role == Role.Stick)
            {
                if (c.ended)
                {
                    contacts.RemoveAt(i);
                    continue;
                }
                StickWant(c);
                continue;
            }
            if (c.role == Role.Button && c.kind == 5 && !c.ended && !c.fired
                && now - c.t0 >= Config.autoPickupHoldSeconds)
            {
                c.fired = true;
                AutoPickup();
            }
            if (c.role == Role.Button && c.kind == 7 && !c.ended && c.extra < 0)
            {
                SpecHover(c);
            }
            if (c.act < 0)
            {
                if (c.ended)
                {
                    contacts.RemoveAt(i);
                }
                continue;
            }
            if (!c.sent && now >= c.downAt)
            {
                c.sent = true;
                c.sentFrame = frame;
            }
            if (c.sent && (!c.ended || frame <= c.sentFrame))
            {
                want[c.act] = true;
            }
            if (c.ended && c.sent && frame > c.sentFrame)
            {
                if (c.wantCarry)
                {
                    PlayerCamera cpc = PlayerCamera.main;
                    if (cpc && cpc.dragItem)
                    {
                        carry = true;
                        carryAt = now;
                        carryPos = c.pos + c.offset;
                        cpc.radialOpen = true;
                        Log("quick pickup: carrying " + cpc.dragItem.name);
                    }
                }
                if (c.kind == 3 && c.act == (int)Act.Throw)
                {
                    PanelOpen = false;
                }
                contacts.RemoveAt(i);
            }
        }
    }

    // ---- stick -----------------------------------------------------------------------------

    private static void StickMove(Contact c)
    {
        PortTouchLayout L = PortTouchLayout.I;
        float radius = PortTouchLayout.StickTravel * L.u;
        Vector2 d = Vector2.ClampMagnitude(c.pos - L.stickHome, radius);
        float nx = d.x / radius;
        float ny = d.y / radius;
        if (nx < -0.35f) c.l = true; else if (nx > -0.22f) c.l = false;
        if (nx > 0.35f) c.r = true; else if (nx < 0.22f) c.r = false;
        float boost = (Mathf.Abs(nx) > 1.6f * Mathf.Abs(ny)) ? 1.5f : 1f;
        if (ny > 0.6f * boost) c.u = true; else if (ny < 0.45f * boost) c.u = false;
        if (ny < -0.65f * boost) c.d = true; else if (ny > -0.5f * boost) c.d = false;
        if (c.l != c.r)
        {
            facing = c.r ? 1f : -1f;
        }
        float now = Time.unscaledTime;
        c.si = (c.si + 1) % c.st.Length;
        c.st[c.si] = now;
        c.sy[c.si] = ny;
        if (Config.jumpFlick)
        {
            if (!c.flick && ny > 0.5f)
            {
                for (int i = 0; i < c.st.Length; i++)
                {
                    if (c.st[i] > 0f && now - c.st[i] <= Config.flickSeconds && ny - c.sy[i] >= Config.flickDistance)
                    {
                        c.flick = true;
                        Log("flick jump");
                        break;
                    }
                }
            }
            else if (c.flick && ny < 0.3f)
            {
                c.flick = false;
            }
        }
    }

    private static void StickWant(Contact c)
    {
        if (c.l) want[(int)Act.Left] = true;
        if (c.r) want[(int)Act.Right] = true;
        if (c.u) want[(int)Act.Up] = true;
        if (c.d) want[(int)Act.Down] = true;
        if (c.flick) want[(int)Act.Jump] = true;
    }

    // Hold on the hand button: the nearest free item within reach goes straight to the body.
    private static void AutoPickup()
    {
        PlayerCamera pc = PlayerCamera.main;
        if (!pc || !pc.body)
        {
            return;
        }
        var body = pc.body;
        Item best = null;
        float bestDistance = float.MaxValue;
        foreach (Collider2D col in Physics2D.OverlapCircleAll(body.transform.position, 10f, LayerMask.GetMask("Item")))
        {
            Item item;
            Container parent;
            if (!col.TryGetComponent<Item>(out item) || body.HoldingItem(item)
                || item.TryGetParentContainer(out parent) || !body.DoPickupCheck(item, true))
            {
                continue;
            }
            float d = Vector2.Distance(item.transform.position, body.transform.position);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = item;
            }
        }
        if (!best)
        {
            Log("auto pickup: nothing in reach");
            return;
        }
        // the game's own rule (starter kit uses it): backpack/pocket container, a free slot, or wear it
        body.AutoPickUpItem(best);
        Log("auto pickup: " + best.name);
    }

    // ---- panel buttons ---------------------------------------------------------------------

    // the edge panel keeps only what the cluster has no place for: the marksman's actions
    public static int CellCount()
    {
        PlayerCamera pc = PlayerCamera.main;
        return (pc && pc.body && pc.body.charType == 1) ? 2 : 0;
    }

    // order of the panel: icon, kind (0 tap, 1 hold, 2 toggle), action
    public static void CellInfo(int index, out string icon, out int kind, out Act act)
    {
        kind = 0;
        if (index == 0)
        {
            icon = "icon_rack";
            act = Act.Rack;
        }
        else
        {
            icon = "icon_unload";
            act = Act.Unload;
        }
    }

    // ---- spec ------------------------------------------------------------------------------

    public static bool SpecOpen
    {
        get { return ButtonHeld(7); }
    }

    // the extra the held spec finger reached, or -1
    public static int SpecExtra
    {
        get
        {
            foreach (Contact c in contacts)
            {
                if (c.role == Role.Button && c.kind == 7 && !c.ended)
                {
                    return c.extra;
                }
            }
            return -1;
        }
    }

    private static void SpecHover(Contact c)
    {
        PortTouchLayout L = PortTouchLayout.I;
        for (int i = 0; i < 3; i++)
        {
            if (Vector2.Distance(c.pos, L.Extra(i).center) > 18f * L.u)
            {
                continue;
            }
            c.extra = i;
            if (i == 0)
            {
                Hold(c, Act.Throw, 0f);
                c.pointer = true; // keep dragging to aim, lift to throw
            }
            else if (i == 1)
            {
                Hold(c, Act.Bark, 0f);
            }
            else
            {
                CrawlOn = !CrawlOn;
            }
            Log("spec extra " + i);
            return;
        }
    }

    public static int SpeedLevel()
    {
        PlayerCamera pc = PlayerCamera.main;
        if (!pc)
        {
            return 0;
        }
        switch (pc.curTimeScale)
        {
            case PlayerCamera.SpeedType.Fast: return 1;
            case PlayerCamera.SpeedType.SuperFast: return 2;
            default: return 0;
        }
    }

    private static void BeginCell(Contact c, int index)
    {
        string icon;
        int kind;
        Act act;
        CellInfo(index, out icon, out kind, out act);
        c.role = Role.Button;
        c.kind = 3;
        c.cell = index;
        panelUntil = Time.unscaledTime + Config.panelIdleSeconds;
        switch (kind)
        {
            case 0:
                Tap(act);
                PanelOpen = false;
                break;
            case 1:
                Hold(c, act, 0f);
                c.pointer = act == Act.Throw; // drag from the button to aim the throw
                break;
            case 2:
                CrawlOn = !CrawlOn;
                PanelOpen = false;
                break;
            default:
                break;
        }
        Log("cell " + icon);
    }

    // Cells that are held (throw, bark) draw as pressed while their contact lives.
    public static bool CellHeld(int index)
    {
        foreach (Contact c in contacts)
        {
            if (c.role == Role.Button && c.kind == 3 && c.cell == index && !c.ended)
            {
                return true;
            }
        }
        return false;
    }

    public static bool ButtonHeld(int kind)
    {
        foreach (Contact c in contacts)
        {
            if (c.role == Role.Button && c.kind == kind && !c.ended)
            {
                return true;
            }
        }
        return false;
    }

    // ---- reading the world -------------------------------------------------------------------

    // 0 nothing of the game's interface, 1 interactive/modal interface, 2 draggable inventory
    private static int ClassifyUi(Vector2 p)
    {
        EventSystem es = EventSystem.current;
        if (!es)
        {
            return 0;
        }
        PointerEventData data = new PointerEventData(es);
        data.position = p;
        uiHits.Clear();
        es.RaycastAll(data, uiHits);
        int uiLayer = LayerMask.NameToLayer("UI");
        bool any = false;
        bool drag = false;
        bool interactive = false;
        foreach (RaycastResult hit in uiHits)
        {
            GameObject go = hit.gameObject;
            if (go.layer != uiLayer)
            {
                continue;
            }
            any = true;
            if (go.GetComponent<InvButton>() || go.GetComponent<ItemLabel>())
            {
                drag = true;
            }
            if (go.GetComponentInParent<Selectable>())
            {
                interactive = true;
            }
        }
        if (drag)
        {
            return 2;
        }
        if (interactive)
        {
            return 1;
        }
        PlayerCamera pc = PlayerCamera.main;
        if (any && pc && !Usable)
        {
            return 1; // a full-screen panel is open: it owns the touch
        }
        return 0;
    }

    // true = the right mouse button would act here. Items are the hand button's business:
    // they count only in grab mode, where every world touch is a grab.
    private static bool ClassifyWorld(Vector2 p, out Vector2 snapped, out bool onItem)
    {
        snapped = p;
        onItem = false;
        PlayerCamera pc = PlayerCamera.main;
        Camera cam = Camera.main;
        if (!pc || !cam || InMinigame() || LiquidTransfer.instance)
        {
            return false;
        }
        if (itemMask < 0)
        {
            itemMask = LayerMask.GetMask("Item");
            bodyMask = LayerMask.GetMask("Body", "Limb");
            objectMask = LayerMask.GetMask("Descriptor", "Ground");
        }
        Vector2 w = cam.ScreenToWorldPoint(new Vector3(p.x, p.y, 0f));
        float reach = Config.fingerRadiusArt * PortTouchLayout.I.scale;
        float radius = Mathf.Abs(cam.ScreenToWorldPoint(new Vector3(p.x + reach, p.y, 0f)).x - w.x);

        Collider2D best = Nearest(Physics2D.OverlapCircleAll(w, radius, itemMask), w);
        if (best)
        {
            onItem = true;
            if (GrabMode)
            {
                snapped = ToScreen(cam, Inside(best, w));
                return true;
            }
        }
        foreach (Collider2D col in Physics2D.OverlapCircleAll(w, radius, bodyMask))
        {
            if (col.CompareTag("Player"))
            {
                snapped = ToScreen(cam, Inside(col, w));
                return true;
            }
        }
        foreach (Collider2D col in Physics2D.OverlapCircleAll(w, radius, objectMask))
        {
            UsableObject usable;
            if (col.TryGetComponent<UsableObject>(out usable)
                && Vector2.Distance(pc.body.transform.position, usable.transform.position) < 10f * usable.rangeMultiplier)
            {
                snapped = ToScreen(cam, Inside(col, w));
                return true;
            }
        }
        onItem = false;
        return GrabMode || pc.radialOpen; // the second tap closes the radial menu, as a right release would
    }

    private static Collider2D Nearest(Collider2D[] hits, Vector2 w)
    {
        Collider2D best = null;
        float bestDistance = float.MaxValue;
        foreach (Collider2D col in hits)
        {
            float d = col.OverlapPoint(w) ? 0f : Vector2.Distance(col.ClosestPoint(w), w);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = col;
            }
        }
        return best;
    }

    // a point that is really inside the collider (the game picks with OverlapPoint)
    private static Vector2 Inside(Collider2D col, Vector2 w)
    {
        if (col.OverlapPoint(w))
        {
            return w;
        }
        Vector2 center = col.bounds.center;
        if (col.OverlapPoint(center))
        {
            return center;
        }
        Vector2 near = col.ClosestPoint(w);
        Vector2 mid = Vector2.Lerp(near, center, 0.2f);
        return col.OverlapPoint(mid) ? mid : near;
    }

    private static Vector2 ToScreen(Camera cam, Vector2 world)
    {
        Vector3 s = cam.WorldToScreenPoint(new Vector3(world.x, world.y, 0f));
        return new Vector2(s.x, s.y);
    }

    // ---- the pointer ---------------------------------------------------------------------------

    private static Vector2 RestPoint()
    {
        return new Vector2(Screen.width * (0.5f + facing * Config.restAimX), Screen.height * (0.5f + Config.restAimY));
    }

    private static void TickPointer()
    {
        Contact owner = null;
        foreach (Contact c in contacts)
        {
            if (c.pointer && !c.dead)
            {
                owner = c;
            }
        }
        fingerPointer = owner != null || carry;
        if (owner != null)
        {
            Vector2 raise = Vector2.up * Config.pointerRaiseArt * PortTouchLayout.I.scale;
            pointer = owner.pos + owner.offset + raise;
            pointerHold = Time.frameCount + 2;
        }
        else if (carry)
        {
            pointer = carryPos; // the grabbed item waits where it was picked up
        }
        else if (Time.frameCount > pointerHold)
        {
            // for two frames after a lift the pointer stays put, so the release lands where the finger was
            float k = 1f - Mathf.Exp(-8f * Time.unscaledDeltaTime);
            pointer = Vector2.Lerp(pointer, RestPoint(), k);
        }
        pointer.x = Mathf.Clamp(pointer.x, 0f, Screen.width - 1f);
        pointer.y = Mathf.Clamp(pointer.y, 0f, Screen.height - 1f);
    }

    // ---- what the HUD needs ------------------------------------------------------------------------

    public static bool StickState(out Vector2 anchor, out Vector2 knob)
    {
        foreach (Contact c in contacts)
        {
            if (c.role == Role.Stick && !c.ended)
            {
                anchor = c.anchor;
                knob = c.pos;
                return true;
            }
        }
        anchor = knob = Vector2.zero;
        return false;
    }

    public static void TogglePanel()
    {
        PanelOpen = !PanelOpen;
        panelUntil = Time.unscaledTime + (Config != null ? Config.panelIdleSeconds : 6f);
    }

    public static string DebugDump()
    {
        EnsurePolled();
        StringBuilder sb = new StringBuilder();
        sb.Append("active=").Append(Active).Append(" usable=").Append(Usable).Append(" closable=").Append(Closable);
        sb.Append(" grab=").Append(GrabMode).Append(" carry=").Append(carry).Append(" panel=").Append(PanelOpen).Append(" scale=").Append(PortTouchLayout.I.scale);
        sb.Append(" u=").Append(PortTouchLayout.I.u).Append(" stick=").Append(PortTouchLayout.I.stickHome).Append(" spec=").Append(PortTouchLayout.I.spec);
        sb.Append(" pointer=").Append(pointer).Append(" finger=").Append(fingerPointer);
        sb.Append(" screen=").Append(Screen.width).Append('x').Append(Screen.height).Append(" dpi=").Append(Screen.dpi);
        sb.Append(" mode=").Append(Config != null ? Config.touchMode : -1);
        sb.Append(" physical=").Append(PortTouchMode.Physical).Append(" touches=").Append(Input.touchCount);
        sb.Append(" pad=").Append(PortPad.Attached()).Append(" joy=").Append(Input.GetJoystickNames().Length);
        sb.Append(" mb=").Append(Input.GetMouseButton(0) ? '1' : '0').Append(Input.GetMouseButton(1) ? '1' : '0').Append(Input.GetMouseButton(2) ? '1' : '0');
        sb.Append(" emu=").Append(Input.simulateMouseWithTouches ? '1' : '0');
        sb.Append(" keys=[");
        for (int i = 0; i < (int)Act.Count; i++)
        {
            if (held[i])
            {
                sb.Append(Names[i]).Append(' ');
            }
        }
        sb.Append("] contacts=[");
        foreach (Contact c in contacts)
        {
            sb.Append(c.id).Append(':').Append(c.role).Append(c.act >= 0 ? "/" + Names[c.act] : "").Append(c.ended ? "(end)" : "").Append(' ');
        }
        sb.Append(']');
        return sb.ToString();
    }

#if PORT_DEBUG_SHELL
    // Synthetic fingers for the debug shell: `:touch down 1 800 360`, `move`, `up`.
    private sealed class Injected
    {
        public int id;
        public Vector2 pos;
        public int state; // 0 new, 1 held, 2 ending
    }

    private static readonly List<Injected> injected = new List<Injected>();

    public static string Inject(string[] args)
    {
        try
        {
            string verb = args[1];
            int id = 9000 + int.Parse(args[2]);
            Injected found = injected.Find(i => i.id == id);
            if (verb == "down" || verb == "move")
            {
                Vector2 p = new Vector2(float.Parse(args[3]), float.Parse(args[4]));
                if (found == null)
                {
                    injected.Add(new Injected { id = id, pos = p });
                }
                else
                {
                    found.pos = p;
                }
            }
            else if (verb == "up" && found != null)
            {
                found.state = 2;
            }
            return "ok";
        }
        catch (Exception e)
        {
            return "usage: :touch down|move <id> <x> <y> | :touch up <id>  (" + e.Message + ")";
        }
    }

    private static void AddInjected()
    {
        for (int i = injected.Count - 1; i >= 0; i--)
        {
            Injected f = injected[i];
            TouchPhase phase = f.state == 0 ? TouchPhase.Began : f.state == 2 ? TouchPhase.Ended : TouchPhase.Moved;
            raws.Add(new Raw { id = f.id, phase = phase, pos = f.pos });
            if (f.state == 2)
            {
                injected.RemoveAt(i);
            }
            else
            {
                f.state = 1;
            }
        }
    }
#else
    private static void AddInjected()
    {
    }
#endif
}

// Where everything sits, in screen pixels, computed from the screen and the configuration.
// Both the hit tests above and the HUD below read this one source.
public sealed class PortTouchLayout
{
    public static readonly PortTouchLayout I = new PortTouchLayout();

    public int scale = 3;
    public Rect stickZone;
    public Vector2 stickHome;
    public Rect jump;
    public Rect swap;
    public Rect hand;
    public Rect handle;
    public Rect close;
    public Rect spec;
    // the whole cluster and a margin: gaps and corners between its buttons belong to nobody
    public Rect clusterZone;
    // screen pixels per art pixel of the stick and the cluster (the prototype's --u)
    public int u = 4;
    public const int StickTravel = 32;
    public const int SpecStep = 38;
    private static float density;
    private readonly Rect[] cells = new Rect[16];
    private int cellCount;

    public static float Scale { get { return I.scale; } }

    public static void Update(PortTouchConfig config)
    {
        I.Compute(config);
    }

    private void Compute(PortTouchConfig cfg)
    {
        float dpi = Screen.dpi > 0f ? Screen.dpi : Screen.height / 3.6f;
        scale = cfg.pixelScale > 0 ? cfg.pixelScale : Mathf.Clamp(Mathf.RoundToInt(dpi / 100f), 2, 6);
        float s = scale;
        Rect safe = Screen.safeArea;
        float margin = 8f * s;
        float left = safe.xMin + margin;
        float right = safe.xMax - margin;
        float bottom = safe.yMin + margin;
        float top = safe.yMax - margin;
        bool lh = cfg.leftHanded;

        Cluster(safe, lh, cfg.controlScale);

        float hw = 20f * s;
        float hh = 40f * s;
        handle = lh ? new Rect(safe.xMin, top - hh, hw, hh) : new Rect(safe.xMax - hw, top - hh, hw, hh);

        float cb = 36f * s;
        close = lh ? new Rect(right - cb, top - cb, cb, cb) : new Rect(left, top - cb, cb, cb);

        cellCount = PortTouchControls.CellCount();
        float cell = 36f * s;
        float gap = 3f * s;
        const int columns = 3;
        float panelWidth = columns * cell + (columns - 1) * gap;
        float x1 = lh ? handle.xMax + gap : handle.xMin - gap - panelWidth;
        float y1 = handle.yMax;
        for (int i = 0; i < cellCount; i++)
        {
            int col = i % columns;
            int row = i / columns;
            cells[i] = new Rect(x1 + col * (cell + gap), y1 - (row + 1) * cell - row * gap, cell, cell);
        }
    }

    // 0 throw (hand's cell), 1 bark (swap's), 2 ragdoll (jump's)
    public Rect Extra(int i)
    {
        return i == 0 ? hand : i == 1 ? swap : jump;
    }

    private static float Density()
    {
        if (density <= 0f)
        {
            try
            {
                using (AndroidJavaClass player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject windows = activity.Call<AndroidJavaObject>("getWindowManager"))
                using (AndroidJavaObject display = windows.Call<AndroidJavaObject>("getDefaultDisplay"))
                using (AndroidJavaObject metrics = new AndroidJavaObject("android.util.DisplayMetrics"))
                {
                    // the whole panel, cutout included. dp per rendered pixel, long side against
                    // long side in case the screen has not turned yet
                    display.Call("getRealMetrics", metrics);
                    float d = metrics.Get<float>("density");
                    int panel = Mathf.Max(metrics.Get<int>("widthPixels"), metrics.Get<int>("heightPixels"));
                    density = panel > 0 ? d * Mathf.Max(Screen.width, Screen.height) / panel : d;
                }
            }
            catch (System.Exception)
            {
                density = Screen.dpi > 0f ? Screen.dpi / 160f : 2f;
            }
        }
        return density;
    }

    // The prototype's layout: the stick and spec share a centreline just below mid-screen.
    private void Cluster(Rect safe, bool lh, int forced)
    {
        float d = Mathf.Max(0.5f, Density());
        float w = Screen.width;
        float h = Screen.height;
        // the prototype's smallest step (--u = 2 dp): the size approved on the phone
        u = forced > 0 ? forced : Mathf.Max(2, Mathf.FloorToInt(2f * d));
        float side = Mathf.Round(Mathf.Max(12f * d, w * 0.025f));
        float cy = Mathf.Round(Mathf.Clamp(h * 0.48f, Mathf.Min(54f * u + side, h * 0.5f), Mathf.Max(h - 54f * u - side, h * 0.5f)));

        float size = 64f * u;
        float stickX = Mathf.Max(w * 0.1875f, safe.xMin + 12f * u + size * 0.5f);
        float zone = w * 0.4f;
        stickZone = lh ? new Rect(w - zone, 0f, zone, h) : new Rect(0f, 0f, zone, h);
        if (lh)
        {
            stickX = Mathf.Min(w * 0.8125f, safe.xMax - 12f * u - size * 0.5f);
        }
        stickHome = new Vector2(Mathf.Round(stickX), cy);

        float b = 32f * u;
        float step = SpecStep * u;
        // the grid keeps its shape when mirrored: swap stays left of spec
        float cx = lh ? safe.xMin + side + b * 0.5f + step : safe.xMax - side - b * 0.5f;
        spec = new Rect(cx - b * 0.5f, cy - b * 0.5f, b, b);
        hand = new Rect(spec.x, spec.y + step, b, b);
        jump = new Rect(spec.x, spec.y - step, b, b);
        swap = new Rect(spec.x - step, spec.y, b, b);
        float pad = 8f * u;
        clusterZone = Rect.MinMaxRect(swap.xMin - pad, jump.yMin - pad, spec.xMax + pad, hand.yMax + pad);
    }

    public int CellCount { get { return cellCount; } }

    public Rect Cell(int i)
    {
        return cells[i];
    }

    public int HitCell(Vector2 p)
    {
        float pad = 2f * scale;
        for (int i = 0; i < cellCount; i++)
        {
            Rect r = cells[i];
            r.xMin -= pad; r.xMax += pad; r.yMin -= pad; r.yMax += pad;
            if (r.Contains(p))
            {
                return i;
            }
        }
        return -1;
    }
}

// Draws the controls: one overlay canvas, every element an Image with a skin sprite at an
// integer multiple of its own size. It has no raycaster, so the game's UI never sees it.
[DefaultExecutionOrder(-32000)]
public sealed class PortTouchHud : MonoBehaviour
{
    private sealed class Elem
    {
        public GameObject go;
        public RectTransform rt;
        public Image img;

        public Elem(Transform parent, string name)
        {
            go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            go.transform.SetParent(parent, false);
            rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            img = go.GetComponent<Image>();
            img.raycastTarget = false;
            img.type = Image.Type.Simple;
            go.SetActive(false);
        }

        // centre in screen pixels; the sprite is drawn at `zoom` times its own size
        public void Show(Sprite sprite, Vector2 centre, float zoom, Color color)
        {
            if (!go.activeSelf)
            {
                go.SetActive(true);
            }
            if (img.sprite != sprite)
            {
                img.sprite = sprite;
            }
            Vector2 size = sprite.rect.size * zoom;
            rt.sizeDelta = size;
            // keep odd/even sizes on whole pixels so point sampling never shimmers
            float ox = (Mathf.RoundToInt(size.x) % 2 == 0) ? 0f : 0.5f;
            float oy = (Mathf.RoundToInt(size.y) % 2 == 0) ? 0f : 0.5f;
            rt.anchoredPosition = new Vector2(Mathf.Round(centre.x - ox) + ox, Mathf.Round(centre.y - oy) + oy);
            img.color = color;
        }

        public void Hide()
        {
            if (go.activeSelf)
            {
                go.SetActive(false);
            }
        }
    }

    private Elem stickBase;
    private Elem stickKnob;
    private Elem jumpBtn;
    private Elem swapBtn;
    private Elem handBtn;
    private Elem specBtn;
    private readonly Elem[] extraBtn = new Elem[3];
    private static readonly string[] ExtraNames = { "btn_throw", "btn_bark", "btn_ragdoll" };
    private const float Phase = 0.08f; // the outgoing icons reach spec before the incoming leave
    private const float Pressed = 0.7f;
    private float specTime; // 0 closed .. 2 * Phase open
    private int hotExtra = -1;
    private Vector2 knobNow;
    private Vector2 knobFrom;
    private float releasedAt;
    private bool wasGrabbed;
    private Elem handleBg;
    private Elem closeBg;
    private Elem closeIcon;
    private readonly Elem[] cellBg = new Elem[16];
    private readonly Elem[] cellIcon = new Elem[16];

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }
        GameObject go = new GameObject("PortTouchHud");
        DontDestroyOnLoad(go);
        go.AddComponent<PortTouchHud>();
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 30000;
        Transform t = transform;
        stickBase = new Elem(t, "stickBase");
        stickKnob = new Elem(t, "stickKnob");
        jumpBtn = new Elem(t, "jump");
        swapBtn = new Elem(t, "swap");
        handBtn = new Elem(t, "hand");
        for (int i = 0; i < extraBtn.Length; i++)
        {
            extraBtn[i] = new Elem(t, "extra" + i);
        }
        specBtn = new Elem(t, "spec"); // last of the cluster: the others slide under it
        handleBg = new Elem(t, "handle");
        closeBg = new Elem(t, "closeBg");
        closeIcon = new Elem(t, "closeIcon");
        for (int i = 0; i < cellBg.Length; i++)
        {
            cellBg[i] = new Elem(t, "cellBg" + i);
            cellIcon[i] = new Elem(t, "cellIcon" + i);
        }
    }

    private void Update()
    {
        PortTouchControls.EnsurePolled();
        PortTouchSkin.CheckReload(PortTouchControls.Config);
        PortTouchConfig cfg = PortTouchControls.Config;
        if (!PortTouchControls.Active || cfg == null)
        {
            HideAll();
            return;
        }
        PortTouchLayout L = PortTouchLayout.I;
        float z = L.scale;
        bool usable = PortTouchControls.Usable;
        Color idle = new Color(1f, 1f, 1f, cfg.idleAlpha);
        Color live = new Color(1f, 1f, 1f, cfg.activeAlpha);

        if (usable)
        {
            DrawStick(L);
            DrawCluster(L, cfg);
        }
        else
        {
            HideCluster();
        }

        if (usable && !cfg.hideHandle && PortTouchControls.CellCount() > 0)
        {
            handleBg.Show(PortTouchSkin.Get(PortTouchControls.PanelOpen ? "handle_open" : "handle"),
                L.handle.center, z, PortTouchControls.PanelOpen ? live : idle);
        }
        else
        {
            handleBg.Hide();
        }

        if (PortTouchControls.Closable)
        {
            bool down = PortTouchControls.ButtonHeld(4);
            closeBg.Show(PortTouchSkin.Get("btn_bg"), L.close.center, L.close.width / PortTouchSkin.Get("btn_bg").rect.width, Shade(live, down));
            closeIcon.Show(PortTouchSkin.Get("icon_close"), L.close.center, z, live);
        }
        else
        {
            closeBg.Hide();
            closeIcon.Hide();
        }

        int cells = (usable && PortTouchControls.PanelOpen) ? PortTouchControls.CellCount() : 0;
        for (int i = 0; i < cellBg.Length; i++)
        {
            if (i >= cells)
            {
                cellBg[i].Hide();
                cellIcon[i].Hide();
                continue;
            }
            string icon;
            int kind;
            PortTouchControls.Act act;
            PortTouchControls.CellInfo(i, out icon, out kind, out act);
            bool pressed = PortTouchControls.CellHeld(i) || (kind == 2 && PortTouchControls.CrawlOn);
            Rect r = L.Cell(i);
            Sprite bg = PortTouchSkin.Get(pressed && PortTouchSkin.HasFile("btn_bg_down") ? "btn_bg_down" : "btn_bg");
            cellBg[i].Show(bg, r.center, r.width / bg.rect.width, Shade(live, pressed));
            cellIcon[i].Show(PortTouchSkin.Get(icon), r.center, z, live);
        }
    }

    private void DrawStick(PortTouchLayout L)
    {
        int u = L.u;
        Vector2 anchor, finger;
        bool grabbed = PortTouchControls.StickState(out anchor, out finger);
        if (grabbed)
        {
            // the knob moves on the art-pixel grid, inside the travel circle
            Vector2 art = Vector2.ClampMagnitude((finger - L.stickHome) / u, PortTouchLayout.StickTravel);
            knobNow = new Vector2((int)art.x, (int)art.y);
            knobFrom = knobNow;
        }
        else
        {
            if (wasGrabbed)
            {
                releasedAt = Time.unscaledTime;
            }
            float p = Mathf.Clamp01((Time.unscaledTime - releasedAt) / 0.1f);
            float left = (1f - p) * (1f - p) * (1f - p);
            knobNow = new Vector2(Mathf.Round(knobFrom.x * left), Mathf.Round(knobFrom.y * left));
        }
        wasGrabbed = grabbed;
        Color c = new Color(1f, 1f, 1f, grabbed ? Pressed : 1f);
        stickBase.Show(PortTouchSkin.Get("stick_base"), L.stickHome, u, c);
        stickKnob.Show(PortTouchSkin.Get("stick_knob"), L.stickHome + knobNow * u, u, c);
    }

    private void DrawCluster(PortTouchLayout L, PortTouchConfig cfg)
    {
        bool open = PortTouchControls.SpecOpen;
        specTime = Mathf.Clamp(specTime + (open ? 1f : -1f) * Time.unscaledDeltaTime, 0f, 2f * Phase);
        if (open)
        {
            hotExtra = PortTouchControls.SpecExtra;
        }
        float a = Mathf.Clamp01(specTime / Phase);           // normal buttons into spec
        float b = Mathf.Clamp01((specTime - Phase) / Phase); // extras out of spec
        float aMove = open ? 1f - (1f - a) * (1f - a) * (1f - a) : a;
        float bMove = open ? 1f - (1f - b) * (1f - b) * (1f - b) : b;
        float baseAlpha = open ? Mathf.Clamp01((0.8f - a) / 0.3f) : Mathf.Clamp01((1f - a) / 0.3f);
        float extraAlpha = open ? Mathf.Clamp01(b / 0.3f) : Mathf.Clamp01(1f - (1f - b) * 2.2f);
        Vector2 spec = L.spec.center;

        Slot(handBtn, "btn_hand", PortTouchControls.GrabMode || PortTouchControls.ButtonHeld(5),
            L.hand.center, spec, aMove, baseAlpha, L.u);
        Slot(swapBtn, "btn_swap", PortTouchControls.ButtonHeld(6), L.swap.center, spec, aMove, baseAlpha, L.u);
        if (cfg.jumpButton)
        {
            Slot(jumpBtn, "btn_jump", PortTouchControls.ButtonHeld(1), L.jump.center, spec, aMove, baseAlpha, L.u);
        }
        else
        {
            jumpBtn.Hide();
        }
        for (int i = 0; i < extraBtn.Length; i++)
        {
            // ragdoll also shows as pressed while the character is already crawling
            bool hot = hotExtra == i || (i == 2 && PortTouchControls.CrawlOn);
            Slot(extraBtn[i], ExtraNames[i], hot, spec, L.Extra(i).center, bMove, extraAlpha, L.u, true);
        }
        Slot(specBtn, "btn_spec", open, spec, spec, 0f, 1f, L.u);
    }

    // k = 0..1 along from -> to; the icon is full size in its own cell and half size in spec
    private static void Slot(Elem e, string name, bool down, Vector2 from, Vector2 to, float k, float alpha, int u,
        bool growing = false)
    {
        if (alpha <= 0f)
        {
            e.Hide();
            return;
        }
        int size = Mathf.RoundToInt(Mathf.Lerp(growing ? 16f : 32f, growing ? 32f : 16f, k));
        if (u % 2 != 0)
        {
            size -= size % 2;
        }
        Vector2 step = (to - from) * k / u;
        Vector2 pos = from + new Vector2(Mathf.Round(step.x), Mathf.Round(step.y)) * u;
        Sprite sprite = PortTouchSkin.Get(down ? name + "_inv" : name);
        e.Show(sprite, pos, u * size / 32f, new Color(1f, 1f, 1f, alpha * (down ? Pressed : 1f)));
    }

    private void HideCluster()
    {
        stickBase.Hide();
        stickKnob.Hide();
        jumpBtn.Hide();
        swapBtn.Hide();
        handBtn.Hide();
        specBtn.Hide();
        foreach (Elem e in extraBtn)
        {
            e.Hide();
        }
        specTime = 0f;
        knobFrom = knobNow = Vector2.zero;
        wasGrabbed = false;
    }

    private void LateUpdate()
    {
        PortTouchConfig cfg = PortTouchControls.Config;
        if (cfg != null && PortTouchControls.Active)
        {
            PortTouchUi.Apply(cfg);
        }
        else
        {
            PortTouchUi.Restore();
        }
    }

    // pressed buttons without their own _down texture are just darker
    private static Color Shade(Color c, bool pressed)
    {
        return pressed ? new Color(c.r * 0.7f, c.g * 0.7f, c.b * 0.75f, c.a) : c;
    }

    private void HideAll()
    {
        HideCluster();
        handleBg.Hide();
        closeBg.Hide();
        closeIcon.Hide();
        for (int i = 0; i < cellBg.Length; i++)
        {
            cellBg[i].Hide();
            cellIcon[i].Hide();
        }
    }
}


// The game's own HUD is laid out for a mouse: a 64 px button is about 6 mm on the test phone.
// While the touch layer is active the pieces that matter are enlarged in place (from the
// corners they already sit in) and go back exactly as they were when it is not. The original position is read
// again every frame (after taking our own shift off), so a HUD that slides or shakes stays right.
public static class PortTouchUi
{
    private sealed class Orig
    {
        public RectTransform rt;
        public Vector3 scale;
        public Vector3 shift;
        // our shift in the element's own canvas units. A world-space shift goes stale when
        // the canvas scale changes while the HUD is grown, and the difference stays in the
        // element's position for good: the element would sit lower than the game put it.
        public Vector2 localShift;
        // panel buttons are moved in their parent's units: the health panel scales open
        public Vector2 anchoredShift;
        // original (game-driven) corners, for mapping tutorial highlights onto grown elements
        public Vector2 omin;
        public Vector2 omax;
        public bool fromRight; // grown from the bottom-right corner (speed bar) instead of the screen corner
        // the game moves its tutorial highlights itself: when it wrote the position, keep its value
        public bool trackGameWrites;
        public Vector3 lastPos;
    }

    private static readonly Dictionary<RectTransform, Orig> origs = new Dictionary<RectTransform, Orig>();
    private static readonly Vector3[] corners = new Vector3[4];
    private static RectTransform speedBar;
    private static bool applied;
    private static readonly List<Orig> grown = new List<Orig>();

    private static Orig Get(RectTransform rt)
    {
        if (!rt)
        {
            return null;
        }
        Orig o;
        if (!origs.TryGetValue(rt, out o))
        {
            o = new Orig { rt = rt, scale = rt.localScale };
            origs[rt] = o;
        }
        return o;
    }

    // undo what Place did and return the element's own (game-driven) lower-left corner
    private static Vector2 Undo(Orig o)
    {
        if (o.localShift != Vector2.zero)
        {
            o.rt.anchoredPosition -= o.localShift;
            o.localShift = Vector2.zero;
        }
        if (o.anchoredShift != Vector2.zero)
        {
            o.rt.anchoredPosition -= o.anchoredShift;
            o.anchoredShift = Vector2.zero;
        }
        if (!o.trackGameWrites || (o.rt.position - o.lastPos).sqrMagnitude < 0.01f)
        {
            o.rt.position -= o.shift;
        }
        o.shift = Vector3.zero;
        o.rt.localScale = o.scale;
        o.rt.GetWorldCorners(corners);
        return corners[0];
    }

    // move the element by a world-space delta and remember it in canvas units
    private static void Move(Orig o, Vector3 worldDelta)
    {
        Vector2 before = o.rt.anchoredPosition;
        o.rt.position += worldDelta;
        o.localShift = o.rt.anchoredPosition - before;
    }

    private static float lastWarn;

    // the grown HUD keeps its lower-left corner at or above the screen corner it grows from
    private static void Watch(Orig o, string name)
    {
        o.rt.GetWorldCorners(corners);
        if ((corners[0].x < -2f || corners[0].y < -2f) && Time.unscaledTime - lastWarn > 5f)
        {
            lastWarn = Time.unscaledTime;
            Debug.LogWarning("PortTouchUi: " + name + " left the screen corner=" + corners[0] + " screen=" + Screen.width + "x" + Screen.height
                + " canvasScale=" + PlayerCamera.main.mainCanvas.transform.lossyScale + " localShift=" + o.localShift + " anchored=" + o.rt.anchoredPosition);
        }
    }

    private static RectTransform Rt(Component c)
    {
        return c ? c.GetComponent<RectTransform>() : null;
    }

    public static void Apply(PortTouchConfig cfg)
    {
        PlayerCamera pc = PlayerCamera.main;
        if (!pc || !pc.mainCanvas || cfg.uiScale <= 1.001f)
        {
            Restore();
            return;
        }
        applied = true;
        float k = cfg.uiScale;
        Vector2 origin = Vector2.zero;
        grown.Clear();

        // left cluster: keeps its own place and layout, only grown from the screen corner
        LeftCluster(Rt(pc.woundButton), k, origin);
        LeftCluster(pc.craftButton ? pc.craftButton.GetComponent<RectTransform>() : null, k, origin);
        LeftCluster(MoodleManager.main ? MoodleManager.main.GetComponent<RectTransform>() : null, k, origin);

        // speed bar: grows from its own bottom-right corner
        if (!speedBar)
        {
            foreach (Transform t in pc.mainCanvas.transform)
            {
                if (t.Find("Speed"))
                {
                    speedBar = t as RectTransform;
                    break;
                }
            }
        }
        float lift = 0f;
        Orig sp = Get(speedBar);
        if (sp != null)
        {
            Vector2 smin = Undo(sp);
            float smaxX = corners[2].x;
            float topBefore = corners[1].y;
            sp.omin = smin;
            sp.omax = new Vector2(smaxX, topBefore);
            sp.fromRight = true;
            sp.rt.localScale = sp.scale * k;
            sp.rt.GetWorldCorners(corners);
            Move(sp, new Vector3(smaxX - corners[2].x, smin.y - corners[0].y, 0f));
            sp.rt.GetWorldCorners(corners);
            lift = corners[1].y - topBefore;
            grown.Add(sp);
        }

        // The medicine panel's right column (nap, workout, hand) sits right above the speed
        // bar. Lift it by as much as the bar grew upwards, but in its parent's units: the
        // health panel scales open from 0.01 to 1, and a world-space shift gets multiplied
        // by that scale (22 px became 2200). Undo every frame, so a closed panel puts the
        // buttons back exactly where the game left them.
        if (pc.woundView)
        {
            float canvasScaleY = pc.mainCanvas.transform.lossyScale.y;
            foreach (string name in new[] { "NapButton", "WorkoutButton", "HandButton" })
            {
                Orig col = Get(pc.woundView.transform.Find(name) as RectTransform);
                if (col == null)
                {
                    continue;
                }
                Undo(col);
                if (pc.woundView.activeInHierarchy && canvasScaleY > 0.0001f)
                {
                    float delta = lift / canvasScaleY;
                    col.rt.anchoredPosition += new Vector2(0f, delta);
                    col.anchoredShift = new Vector2(0f, delta);
                }
            }
        }

        // the wound view's action button (remove shrapnel, fix a dislocation, take off a
        // tourniquet or splint) hangs above the limb and follows it by position, so it is
        // grown in place by scale; the game never writes its scale
        WoundView wv = WoundView.view;
        if (wv && wv.specialUseButton)
        {
            Orig sb = Get(wv.specialUseButton.GetComponent<RectTransform>());
            if (sb != null)
            {
                sb.rt.localScale = sb.scale * k;
            }
        }

        // the tutorial's pulsing highlights live in another canvas and are placed in unscaled
        // coordinates: carry them along with whatever they point at
        if (TutorialCourse.tutorial)
        {
            Highlight(Rt(TutorialCourse.tutorial.healthPanelHighlight), k);
            Highlight(Rt(TutorialCourse.tutorial.customHighlight), k);
        }
    }

    private static Vector2 MapPoint(Orig e, Vector2 p, float k)
    {
        if (e.fromRight)
        {
            return new Vector2(e.omax.x - (e.omax.x - p.x) * k, e.omin.y + (p.y - e.omin.y) * k);
        }
        return p * k;
    }

    private static void Highlight(RectTransform rt, float k)
    {
        Orig o = Get(rt);
        if (o == null)
        {
            return;
        }
        o.trackGameWrites = true;
        Undo(o);
        Vector2 center = (corners[0] + corners[2]) * 0.5f;
        Orig target = null;
        foreach (Orig e in grown)
        {
            if (center.x >= e.omin.x - 4f && center.x <= e.omax.x + 4f && center.y >= e.omin.y - 4f && center.y <= e.omax.y + 4f)
            {
                target = e;
                break;
            }
        }
        if (target != null)
        {
            Vector2 want = MapPoint(target, center, k);
            o.rt.localScale = o.scale * k;
            o.rt.GetWorldCorners(corners);
            Vector2 got = (corners[0] + corners[2]) * 0.5f;
            o.shift = new Vector3(want.x - got.x, want.y - got.y, 0f);
            o.rt.position += o.shift;
        }
        o.lastPos = o.rt.position;
    }

    private static void LeftCluster(RectTransform rt, float k, Vector2 origin)
    {
        Orig o = Get(rt);
        if (o == null)
        {
            return;
        }
        Vector2 min = Undo(o);
        o.omin = min;
        o.omax = corners[2];
        o.fromRight = false;
        grown.Add(o);
        o.rt.localScale = o.scale * k;
        o.rt.GetWorldCorners(corners);
        Vector2 target = origin + min * k;
        Move(o, new Vector3(target.x - corners[0].x, target.y - corners[0].y, 0f));
        Watch(o, rt.name);
    }

    public static void Restore()
    {
        if (!applied)
        {
            return;
        }
        applied = false;
        foreach (Orig o in origs.Values)
        {
            if (o.rt)
            {
                Undo(o);
            }
        }
    }
}
