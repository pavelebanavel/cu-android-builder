using UnityEngine;

// Android port: Discord rich presence needs the Windows client over named pipes.
// The public surface is kept so game code compiles unchanged; nothing is sent.
public class RPCManager : MonoBehaviour
{
	public static RPCManager instance;

	public static void CheckInstance()
	{
		if (!instance)
		{
			new GameObject("RPCManager", typeof(RPCManager));
		}
	}

	private void Awake()
	{
		instance = this;
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
	}

	public void UpdateRichPresence()
	{
	}

	public void Initialize()
	{
	}

	public void DestroyClient()
	{
	}
}
