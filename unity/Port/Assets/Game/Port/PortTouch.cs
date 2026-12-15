using UnityEngine;

// Android port: a touch is not a mouse with a visible cursor.
//
// The game's minigames aim with a "hand" that follows Input.mousePosition through a
// spring: the hand lags behind the pointer, and every minigame resolves the press with a
// raycast from the hand sprite, not from the pointer. With a mouse that is fine, because
// the hand has caught up by the time the button goes down. A touch lands at a new place
// in the same frame as the click, so the press is resolved at the hand's old position:
// tap empty space and the previous key is pressed again, start the next shard and the
// hand grabs where the last one was.
//
// Snapping the hand to the finger on the press frame puts the click where the player
// touched. The spring still runs afterwards, so the pain shake and the drag are unchanged.
public static class PortTouch
{
	// The minigame screen is 1048x1048 units; a finger outside it still maps to the edge.
	public static Vector2 PointerLocal(RectTransform screen, float uiScale)
	{
		Vector2 pointer = ((Vector2)PortInput.mousePosition - (Vector2)screen.transform.position) / uiScale;
		return new Vector2(Mathf.Clamp(pointer.x, -524f, 524f), Mathf.Clamp(pointer.y, -524f, 524f));
	}
}
