using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Compilation;

// Applies the mods' Harmony patches to the player's Assembly-CSharp during the build.
//
// The event fires once per player assembly, after Bee has compiled it and before IL2CPP
// consumes it, which is the only window where the patched IL can still reach the native
// build. The actual work is done by tools/modconv in a separate process: it loads the
// assembly, runs the mods' Harmony patches, and writes the patched IL back.
[InitializeOnLoad]
static class ModBuildHook
{
    const string AccessorManifestName = "portmods.accessors";

    static ModBuildHook()
    {
        CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompiled;
    }

    static void OnAssemblyCompiled(string assemblyPath, CompilerMessage[] messages)
    {
        if (!string.Equals(Path.GetFileName(assemblyPath), "Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase))
            return;

        string modsDir = Environment.GetEnvironmentVariable("PORT_MODS");
        if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir)) return;

        // Bee sometimes reports the same assembly again without recompiling it, and the file
        // on disk is then already the patched one. Patching it twice would duplicate every
        // prefix, so remember what the last patched output looked like.
        string before = Hash(assemblyPath);
        if (before != null && before == ReadState("patched"))
        {
            Log("already patched, skipping " + assemblyPath);
            return;
        }

        string converter = Environment.GetEnvironmentVariable("PORT_MODCONV");
        if (string.IsNullOrEmpty(converter) || !File.Exists(converter))
        {
            Log("converter not found: " + converter);
            return;
        }

        var mods = Directory.GetFiles(modsDir, "*.dll")
            .Where(p =>
            {
                var name = Path.GetFileName(p);
                return !name.Equals("0Harmony.dll", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("BepInEx.dll", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("DiscordRPC.dll", StringComparison.OrdinalIgnoreCase);
            })
            .ToArray();
        if (mods.Length == 0)
        {
            Log("no mod assemblies in " + modsDir);
            return;
        }

        var args = new List<string>
        {
            converter,
            Path.GetFullPath(assemblyPath),
            Path.GetFullPath(assemblyPath),
        };
        args.AddRange(mods);

        var manifest = Path.Combine(modsDir, AccessorManifestName);
        if (File.Exists(manifest))
        {
            args.Add("--accessors");
            args.Add(manifest);
        }

        foreach (var dir in SearchDirectories(modsDir))
        {
            if (!Directory.Exists(dir)) continue;
            args.Add("--search");
            args.Add(dir);
        }

        string dotnet = Environment.GetEnvironmentVariable("PORT_DOTNET");
        if (string.IsNullOrEmpty(dotnet)) dotnet = "dotnet";

        Log("patching " + assemblyPath + " with " + string.Join(", ", mods.Select(Path.GetFileName)));
        var result = Run(dotnet, args);
        Log(result);
        if (!result.Contains("rewrote "))
            throw new BuildFailedException("modconv failed, see logs/modbuild.log");

        WriteState(before, Hash(assemblyPath));
    }

    static string StatePath => Path.Combine("logs", "modbuild.state");

    static string ReadState(string key)
    {
        try
        {
            if (!File.Exists(StatePath)) return null;
            foreach (var line in File.ReadAllLines(StatePath))
            {
                int eq = line.IndexOf('=');
                if (eq > 0 && line.Substring(0, eq) == key) return line.Substring(eq + 1);
            }
        }
        catch { }
        return null;
    }

    static void WriteState(string unpatched, string patched)
    {
        try
        {
            Directory.CreateDirectory("logs");
            File.WriteAllText(StatePath, "unpatched=" + unpatched + "\npatched=" + patched + "\n");
        }
        catch { }
    }

    static string Hash(string path)
    {
        try
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = File.OpenRead(path))
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2")));
        }
        catch { return null; }
    }

    static IEnumerable<string> SearchDirectories(string modsDir)
    {
        string managed = Environment.GetEnvironmentVariable("PORT_UNITY_MANAGED") ?? "";
        yield return modsDir;
        yield return managed;
        // Engine modules are not in Managed itself but in Managed/UnityEngine.
        if (!string.IsNullOrEmpty(managed))
            yield return Path.Combine(managed, "UnityEngine");
        yield return Environment.GetEnvironmentVariable("PORT_BEPINEX_CORE") ?? "";
        yield return Path.Combine(Directory.GetCurrentDirectory(), "Library", "ScriptAssemblies");
    }

    static string Run(string exe, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);

        using (var process = Process.Start(info))
        {
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return "exit=" + process.ExitCode + "\n" + stdout + stderr;
        }
    }

    static void Log(string message)
    {
        UnityEngine.Debug.Log("PORT modconv: " + message);
        try
        {
            Directory.CreateDirectory("logs");
            File.AppendAllText(Path.Combine("logs", "modbuild.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + "\n");
        }
        catch { }
    }
}
