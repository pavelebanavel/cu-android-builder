using UnityEngine;

// The one entry point the port owns. Unity records [RuntimeInitializeOnLoadMethod]
// methods in RuntimeInitializeOnLoads.json while the player is built, so a hook added
// to the assembly afterwards (modconv's PortMods.Bootstrap) is never in that list.
// This method exists in source, so it is listed, and modconv fills its body with the
// call to the mod bootstrap once mods are staged. Any edit here therefore has to be
// followed by a full player build, not just a script recompile.
public static class PortEntry
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
    }
}
