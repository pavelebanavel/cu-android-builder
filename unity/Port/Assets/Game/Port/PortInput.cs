using UnityEngine;

// Android port: the one place gameplay code reads keys and the pointer from.
//
// scripts/make_game_source.py rewrites every Input.GetKey/GetKeyDown/GetKeyUp/mousePosition
// in the game to the members below. Each one asks the real Input first (keyboard, mouse,
// gamepad -- the gamepad mod still reaches it through modconv's PortEngine proxies, because
// these calls live in this assembly) and then the touch layer, which holds virtual keys
// keyed by the game's own action names, so a touch button follows KeyBinds like any key.
// With the touch layer idle every member is exactly the engine call.
public static class PortInput
{
    public static bool GetKey(KeyCode key)
    {
        return Input.GetKey(key) || PortTouchControls.Query(key, PortTouchControls.Held);
    }

    public static bool GetKeyDown(KeyCode key)
    {
        return Input.GetKeyDown(key) || PortTouchControls.Query(key, PortTouchControls.Down)
            || PortTouchSkip.Query(key);
    }

    public static bool GetKeyUp(KeyCode key)
    {
        return Input.GetKeyUp(key) || PortTouchControls.Query(key, PortTouchControls.Up);
    }

    public static Vector3 mousePosition
    {
        get { return PortTouchControls.Pointer(Input.mousePosition); }
    }
}
