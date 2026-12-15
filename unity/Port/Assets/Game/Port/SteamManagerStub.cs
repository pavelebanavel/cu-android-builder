using System.Collections.Generic;
using UnityEngine;

// Android port: the shipped game talks to Steam (Windows client + native steam_api64).
// The public surface is kept so game code compiles unchanged; achievements are inert.
public class SteamManager : MonoBehaviour
{
	public static SteamManager instance;

	public static bool disableAchievements;

	private readonly HashSet<string> unlockedAchievements = new HashSet<string>();

	public static void CheckInstance()
	{
		if (!instance)
		{
			new GameObject("SteamManager", typeof(SteamManager));
		}
	}

	private void Awake()
	{
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
		instance = this;
		UnityEngine.Debug.Log("PORT SteamManager: no Steam on Android, achievements disabled");
	}

	public static void TryUnlockAchievement(string type, bool force = false)
	{
		if ((bool)instance && (force || !WorldGeneration.world || WorldGeneration.world.biomeOverride != WorldGeneration.OverrideSceneType.Tutorial) && !disableAchievements)
		{
			instance.UnlockAchievement(type);
		}
	}

	private void UnlockAchievement(string type)
	{
		unlockedAchievements.Add(type);
	}

	public bool HasAchievement(string name)
	{
		return false;
	}
}
