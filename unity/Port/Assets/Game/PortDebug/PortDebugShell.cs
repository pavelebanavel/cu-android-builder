// Debug shell for the Android port. Compiled in only with PORT_DEBUG_SHELL
// (scripts/build_debug.sh); a normal build contains none of this.
//
// Transport: abstract unix socket "cu-debugshell", reached with `adb forward`.
// Only the adb shell (uid 2000) and root may connect. One request line, one JSON
// reply line. Plain lines go to the game's own console; lines starting with ':'
// are the few things the console cannot do. PC side: scripts/cushell.py.
#if PORT_DEBUG_SHELL
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

public sealed class PortDebugShell : MonoBehaviour
{
    const string SocketName = "cu-debugshell";
    const float StepTimeout = 180f;

    sealed class Request
    {
        public string line;
        public string reply;
        public int state; // 0 queued, 1 taken by the main thread, 2 abandoned
        public readonly ManualResetEventSlim done = new ManualResetEventSlim();
    }

    readonly ConcurrentQueue<Request> queue = new ConcurrentQueue<Request>();
    string starting;
    string startError;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (Application.platform != RuntimePlatform.Android) return;
        var go = new GameObject("PortDebugShell");
        DontDestroyOnLoad(go);
        var shell = go.AddComponent<PortDebugShell>();
        new Thread(shell.Listen) { IsBackground = true }.Start();
    }

    // ---- socket threads ---------------------------------------------------

    void Listen()
    {
        AndroidJNI.AttachCurrentThread();
        try
        {
            using (var server = new AndroidJavaObject("android.net.LocalServerSocket", SocketName))
            {
                Debug.Log("PORT debugshell: listening on localabstract:" + SocketName);
                while (true)
                {
                    var socket = server.Call<AndroidJavaObject>("accept");
                    new Thread(() => Serve(socket)) { IsBackground = true }.Start();
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("PORT debugshell: server stopped: " + e.Message);
        }
        finally
        {
            AndroidJNI.DetachCurrentThread();
        }
    }

    void Serve(AndroidJavaObject socket)
    {
        AndroidJNI.AttachCurrentThread();
        try
        {
            using (var peer = socket.Call<AndroidJavaObject>("getPeerCredentials"))
            {
                int uid = peer.Call<int>("getUid");
                if (uid != 2000 && uid != 0) return;
            }
            using (var input = socket.Call<AndroidJavaObject>("getInputStream"))
            using (var output = socket.Call<AndroidJavaObject>("getOutputStream"))
            using (var chars = new AndroidJavaObject("java.io.InputStreamReader", input, "UTF-8"))
            using (var reader = new AndroidJavaObject("java.io.BufferedReader", chars))
            using (var writer = new AndroidJavaObject("java.io.PrintStream", output, true, "UTF-8"))
            {
                string line;
                while ((line = reader.Call<string>("readLine")) != null)
                {
                    var request = new Request { line = line.Trim() };
                    queue.Enqueue(request);
                    if (!request.done.Wait(15000) && Interlocked.CompareExchange(ref request.state, 2, 0) == 0)
                        request.reply = "{\"ok\":false,\"busy\":true,\"lines\":[\"game main thread did not answer (paused or busy); command dropped\"]}";
                    else
                        request.done.Wait();
                    writer.Call("println", request.reply);
                }
            }
        }
        catch (Exception e)
        {
            Debug.Log("PORT debugshell: client dropped: " + e.Message);
        }
        finally
        {
            try { socket.Call("close"); } catch (Exception) { }
            socket.Dispose();
            AndroidJNI.DetachCurrentThread();
        }
    }

    // ---- main thread ------------------------------------------------------

    void Update()
    {
        while (queue.TryDequeue(out var request))
        {
            if (Interlocked.CompareExchange(ref request.state, 1, 0) != 0) continue;
            try { request.reply = Handle(request.line); }
            catch (Exception e) { request.reply = Reply(false, new[] { e.ToString() }); }
            request.done.Set();
        }
    }

    static IEnumerable<string> UiDump(int maxDepth, bool all)
    {
        var pc = PlayerCamera.main;
        Transform canvas = (pc && pc.mainCanvas) ? pc.mainCanvas.transform
            : (PreRunScript.instance && PreRunScript.instance.mainCanvas ? PreRunScript.instance.mainCanvas.transform : null);
        if (!canvas) { yield return "no main canvas"; yield break; }
        var root = canvas;
        var stack = new Stack<KeyValuePair<Transform, int>>();
        // every other root canvas too (tutorial highlights etc. live outside the main canvas)
        if (all)
            foreach (var other in Resources.FindObjectsOfTypeAll<Canvas>())
                if (other && other.isRootCanvas && other.transform != root && other.gameObject.scene.IsValid())
                    stack.Push(new KeyValuePair<Transform, int>(other.transform, 0));
        for (int i = root.childCount - 1; i >= 0; i--) stack.Push(new KeyValuePair<Transform, int>(root.GetChild(i), 1));
        var corners = new Vector3[4];
        while (stack.Count > 0)
        {
            var kv = stack.Pop();
            var t = kv.Key as RectTransform;
            if (t == null) continue;
            if (!all && !t.gameObject.activeInHierarchy) continue;
            t.GetWorldCorners(corners);
            var comps = new List<string>();
            foreach (var c in t.GetComponents<Component>()) if (c != null && !(c is Transform)) comps.Add(c.GetType().Name);
            yield return new string(' ', kv.Value * 2) + t.name + (t.gameObject.activeInHierarchy ? "" : " (off)")
                + " [" + (int)corners[0].x + "," + (int)corners[0].y + " .. " + (int)corners[2].x + "," + (int)corners[2].y + "]"
                + " scale=" + t.localScale.x.ToString("0.##") + " {" + string.Join(",", comps.ToArray()) + "}";
            if (kv.Value < maxDepth)
                for (int i = t.childCount - 1; i >= 0; i--) stack.Push(new KeyValuePair<Transform, int>(t.GetChild(i), kv.Value + 1));
        }
    }

    static IEnumerable<string> ItemsDump(string category)
    {
        if (ItemLootPool.pool == null) { yield return "item pool is not ready"; yield break; }
        if (category == null)
        {
            foreach (var kv in ItemLootPool.pool) yield return kv.Key + " (" + kv.Value.Count + ")";
        }
        else
        {
            List<string> ids;
            if (!ItemLootPool.pool.TryGetValue(category, out ids)) { yield return "no such category"; yield break; }
            yield return string.Join(" ", ids.ToArray());
        }
    }

    // :spawnrow <step> <dx> <id> <id> ...   a row of items starting dx units from the player, they fall to the ground
    string SpawnRow(string[] args)
    {
        var pc = PlayerCamera.main;
        if (!pc || !pc.body) return Reply(false, new[] { "no run" });
        float step = float.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
        var start = (Vector2)pc.body.transform.position + new Vector2(float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), 2f);
        var lines = new List<string>();
        for (int i = 3; i < args.Length; i++)
        {
            var go = Utils.Create(args[i], start + new Vector2((i - 3) * step, 0f), 0f);
            if (!go) { lines.Add("missing " + args[i]); continue; }
            Item item;
            if (go.TryGetComponent<Item>(out item)) item.SetCondition(1f);
        }
        lines.Add("spawned " + (args.Length - 3) + " from " + start);
        return Reply(true, lines);
    }

    string Handle(string line)
    {
        if (line.Length == 0) return Reply(true, new string[0]);
        var args = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        switch (args[0])
        {
            case ":status":
                return Status();
            case ":log":
                var console = ConsoleScript.instance;
                if (!console || console.logs == null) return Reply(false, new[] { "console is not ready" });
                int n = args.Length > 1 ? int.Parse(args[1]) : 20;
                return Reply(true, console.logs.Skip(Math.Max(0, console.logs.Count - n)));
            case ":start":
                return BeginStart(args);
            case ":touch":
                return Reply(true, new[] { PortTouchControls.Inject(args) });
            case ":uidump":
                return Reply(true, UiDump(args.Length > 1 ? int.Parse(args[1]) : 2, args.Length > 2));
            case ":items":
                return Reply(true, ItemsDump(args.Length > 1 ? args[1] : null));
            case ":spawnrow":
                return SpawnRow(args);
            case ":touchstate":
                return Reply(true, new[] { PortTouchControls.DebugDump() });
            default:
                if (args[0].StartsWith(":")) return Reply(false, new[] { "unknown shell command " + args[0] });
                return RunConsole(line, args[0]);
        }
    }

    // Runs one line through the game's console and returns what it logged.
    string RunConsole(string line, string name)
    {
        var console = ConsoleScript.instance;
        if (!console || console.logs == null || ConsoleScript.Commands.Count == 0)
            return Reply(false, new[] { "console is not ready" });

        bool wasOpen = console.active;
        var older = new List<string>(console.logs);
        console.logs.Clear();
        List<string> fresh;
        try
        {
            console.ExecuteCommand(line);
        }
        finally
        {
            fresh = new List<string>(console.logs);
            if (!name.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                console.logs.InsertRange(0, older);
                if (console.logs.Count > 100) console.logs.RemoveRange(0, console.logs.Count - 100);
            }
            // Cheat commands open the console as an on-screen warning; put it back.
            if (console && console.active && !wasOpen)
            {
                console.ToggleActiveState();
                console.input.DeactivateInputField();
                if (EventSystem.current) EventSystem.current.SetSelectedGameObject(null);
            }
        }
        bool failed = fresh.Any(l => l.Contains("<color=orange>Invalid command \"") ||
                                     l.Contains("<color=orange>Command \""));
        return Reply(!failed, fresh);
    }

    // ---- starting a location ---------------------------------------------

    string BeginStart(string[] args)
    {
        if (starting != null) return Reply(false, new[] { "already starting " + starting });
        string what = args.Length > 1 ? args[1] : "";
        string preset = args.Length > 2 ? args[2] : "normal";
        var courses = TutorialHandler.availableCourses.Select(c => c.localeName).ToList();
        if (what != "menu" && what != "world" && what != "continue" && !courses.Contains(what))
            return Reply(false, new[] { "usage: :start menu|world [preset]|continue|" + string.Join("|", courses) });
        if (what == "world" && !RunSettings.presets.Any(p => p.presetName == preset))
            return Reply(false, new[] { "unknown preset " + preset + "; have: " +
                                        string.Join(" ", RunSettings.presets.Select(p => p.presetName)) });
        if (what == "continue" && !SaveSystem.HasSave()) return Reply(false, new[] { "there is no save" });
        starting = what;
        startError = null;
        StartCoroutine(StartLocation(what, preset));
        return Reply(true, new[] { "starting " + what });
    }

    IEnumerator StartLocation(string what, string preset)
    {
        // Every path begins in the main menu, so the game sets itself up as usual.
        if (!PreRunScript.instance)
        {
            Time.timeScale = 1f;
            if (PlayerCamera.main) PlayerCamera.main.ToMainMenu();
            else SceneManager.LoadScene("PreGen");
        }
        yield return Await(() => PreRunScript.instance && GlobalDark.main && ConsoleScript.instance, "main menu");
        yield return null;
        yield return null; // let PreRunScript.Start run
        if (startError != null || what == "menu") { starting = null; yield break; }

        var menu = PreRunScript.instance;
        if (what == "world")
        {
            menu.runSettings = new Dictionary<string, object>(RunSettings.GetPreset(preset).presetValues);
            SaveSystem.loadedRun = false;
            PlayerPrefs.SetInt("tutorial", 0);
            WorldGeneration.runSettings = menu.runSettings;
            menu.StartCoroutine(menu.WaitLoad());
        }
        else if (what == "continue")
        {
            menu.MarkTutorialCompleted();
            menu.LoadRun();
        }
        else
        {
            menu.StartTutorial();
        }

        yield return Await(() => !PreRunScript.instance && WorldReady(), "world generation");

        if (startError == null && what != "world" && what != "continue")
        {
            yield return Await(() => TutorialHandler.main, "tutorial handler");
            yield return null;
            yield return null; // let TutorialHandler.Start run
            if (startError == null)
            {
                var tutorial = TutorialHandler.main;
                var index = TutorialHandler.availableCourses.FindIndex(c => c.localeName == what);
                tutorial.selectedCourse = index;
                tutorial.courseSelectScreen.SetActive(false);
                tutorial.StartCourse(TutorialHandler.availableCourses[index].type);
            }
        }
        starting = null;
    }

    IEnumerator Await(Func<bool> condition, string label)
    {
        if (startError != null) yield break;
        float end = Time.realtimeSinceStartup + StepTimeout;
        while (!condition())
        {
            if (Time.realtimeSinceStartup > end)
            {
                startError = "timed out waiting for " + label;
                yield break;
            }
            yield return null;
        }
    }

    // ---- state ------------------------------------------------------------

    static readonly FieldInfo DoingRegen =
        typeof(WorldGeneration).GetField("doingRegen", BindingFlags.Instance | BindingFlags.NonPublic);

    static bool WorldReady()
    {
        var world = WorldGeneration.world;
        return world && world.worldExists && !world.generatingWorld && PlayerCamera.main &&
               ConsoleScript.instance && !(bool)DoingRegen.GetValue(world);
    }

    string Status()
    {
        string state = starting != null ? "loading"
            : WorldGeneration.world ? (WorldReady() ? "world" : "loading")
            : PreRunScript.instance ? "menu" : "loading";
        var json = new JObject
        {
            ["ok"] = startError == null,
            ["lines"] = new JArray(startError == null ? new string[0] : new[] { startError }),
            ["state"] = state,
            ["scene"] = SceneManager.GetActiveScene().name,
        };
        if (state == "world")
        {
            json["layer"] = WorldGeneration.world.biomeDepth;
            json["tutorial"] = WorldGeneration.world.biomeOverride == WorldGeneration.OverrideSceneType.Tutorial;
            if (TutorialHandler.main && TutorialHandler.main.activeCourse)
                json["course"] = TutorialHandler.main.activeCourse.LocaleName();
        }
        return json.ToString(Formatting.None);
    }

    static string Reply(bool ok, IEnumerable<string> lines)
    {
        return new JObject { ["ok"] = ok, ["lines"] = new JArray(lines.ToArray()) }.ToString(Formatting.None);
    }
}
#endif
