using UnityEngine;

// Android port: display size handling.
//
// The game was written for a desktop. Its video settings are seeded from
// Screen.resolutions and applied with Screen.SetResolution. On a phone the panel is
// reported in its natural (portrait) orientation — the test OPPO says 720x1600 — while
// the activity runs in landscape. So on first launch the game asked for a 720x1600
// framebuffer, the system scaled that into a 1600x720 surface, and the whole picture came
// out stretched horizontally.
//
// Two things are needed: the seeded value has to be landscape-first, and an apply that
// reads a settings.json written before this fix (which holds the portrait pair) has to
// normalise it. A size equal to the surface is skipped outright, because Android owns the
// surface and re-setting the same size only costs a swapchain rebuild.
public static class PortDisplay
{
	private static Vector2Int NativeSize()
	{
		int width;
		int height;
		Resolution[] all = Screen.resolutions;
		if (all != null && all.Length > 0)
		{
			Resolution last = all[all.Length - 1];
			width = last.width;
			height = last.height;
		}
		else
		{
			width = Screen.width;
			height = Screen.height;
		}
		return (width >= height) ? new Vector2Int(width, height) : new Vector2Int(height, width);
	}

	public static int NativeWidth()
	{
		return NativeSize().x;
	}

	public static int NativeHeight()
	{
		return NativeSize().y;
	}

	// Unity's Android default is 30 fps: with vSyncCount at 0 and targetFrameRate at -1
	// the player renders at a fixed 30 regardless of the panel. The game's "0 = no limit"
	// setting therefore has to become the panel's own refresh rate here, not -1. The
	// highest mode in Screen.resolutions is used because the current mode may already
	// have been negotiated down to 60 by the time the settings are applied.
	public static int NativeRefreshRate()
	{
		float best = 0f;
		Resolution[] all = Screen.resolutions;
		if (all != null)
		{
			foreach (Resolution resolution in all)
			{
				float rate = (float)resolution.refreshRateRatio.value;
				if (rate > best)
				{
					best = rate;
				}
			}
		}
		if (best < 1f)
		{
			best = (float)Screen.currentResolution.refreshRateRatio.value;
		}
		if (best < 1f)
		{
			best = 60f;
		}
		return Mathf.RoundToInt(best);
	}

	public static void ApplyFrameRate(int limit)
	{
		Application.targetFrameRate = (limit > 0) ? Mathf.Max(10, limit) : NativeRefreshRate();
	}

	// Android ignores vSyncCount: targetFrameRate is the only frame-rate control there,
	// and some devices still cap presentation at 60 while vSyncCount is 1. Keep it at 0
	// so the requested rate (including the panel rate for "no limit") is what runs.
	public static void ApplyVSync(bool requested)
	{
		// The game's vsync toggle cannot map to anything on Android; the FPS limit does.
		QualitySettings.vSyncCount = 0;
	}

	public static void ApplyResolution(int width, int height, bool fullscreen)
	{
		if (width <= 0 || height <= 0)
		{
			return;
		}
		if (height > width)
		{
			int num = width;
			width = height;
			height = num;
		}
		if (width == Screen.width && height == Screen.height)
		{
			return;
		}
		Screen.SetResolution(width, height, fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
	}
}
