using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

// Android port: the shipped game reads Lang/*.json and custommusic/ from
// Application.dataPath, which on Android is the APK *file*, not a folder -- file IO on it
// fails and the game falls back to "Language missing!". Both folders ship inside the APK
// (assets/Lang/..., assets/custommusic/...) and are unpacked into persistentDataPath on
// first use, so translations stay replaceable and the user's own music sits next to them.
public static class PortPaths
{
    const string LangEntry = "assets/Lang/";
    const string MusicEntry = "assets/custommusic/";
    const string StampFile = ".port-unpack";

    static bool ready;
    static string langDir;
    static string musicDir;

    public static string LangDir { get { EnsureUserDirs(); return langDir; } }
    public static string MusicDir { get { EnsureUserDirs(); return musicDir; } }

    public static void EnsureUserDirs()
    {
        if (ready) return;
        ready = true;

        if (Application.platform != RuntimePlatform.Android)
        {
            // editor: the shipped layout, next to the project's data folder
            langDir = Path.Combine(Application.dataPath, "Lang");
            musicDir = Path.Combine(Application.dataPath, "custommusic");
            return;
        }

        string root = Application.persistentDataPath;
        langDir = Path.Combine(root, "Lang");
        musicDir = Path.Combine(root, "custommusic");
        try
        {
            Directory.CreateDirectory(langDir);
            Directory.CreateDirectory(musicDir);

            // Lang is game data: replace it whenever this APK differs from the last run
            // (an update ships new translations). custommusic is the user's: only fill in
            // what is missing and never touch an existing file.
            string stamp = Path.Combine(root, StampFile);
            string want = Application.version + ":" + ApkStamp();
            bool fresh = !File.Exists(stamp) || ReadStamp(stamp) != want;
            Unpack(LangEntry, langDir, overwrite: fresh);
            Unpack(MusicEntry, musicDir, overwrite: false);
            if (fresh) File.WriteAllText(stamp, want);
        }
        catch (Exception e)
        {
            // a broken unpack must not take the game down: the caller will find an empty
            // folder and the log says why
            Debug.LogError("PORT user dirs: " + e);
        }
    }

    static string ApkStamp()
    {
        try
        {
            FileInfo apk = new FileInfo(Application.dataPath);
            return apk.Exists ? apk.Length + ":" + apk.LastWriteTimeUtc.Ticks : "unknown";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    static string ReadStamp(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception) { return ""; }
    }

    static void Unpack(string prefix, string destDir, bool overwrite)
    {
        int written = 0, kept = 0;
        // the APK is a zip on disk, and the player's dataPath is its path
        using (FileStream fs = File.OpenRead(Application.dataPath))
        using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
        {
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                if (!e.FullName.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string name = e.FullName.Substring(prefix.Length);
                if (name.Length == 0 || name.EndsWith("/", StringComparison.Ordinal)) continue;
                string dst = Path.Combine(destDir, name);
                if (File.Exists(dst))
                {
                    if (!overwrite) { kept++; continue; }
                    File.Delete(dst);
                }
                using (Stream src = e.Open())
                using (FileStream outF = File.Create(dst))
                    src.CopyTo(outF);
                written++;
            }
        }
        Debug.Log("PORT unpacked " + written + " file(s) from " + prefix + " into " + destDir
                  + (kept > 0 ? " (" + kept + " kept)" : ""));
    }
}
