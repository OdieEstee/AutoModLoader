using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AutoModLoader
{
    // Saved as <game folder>/config/AutoModLoader/AutoModLoader.json (Unity JsonUtility format)
    [Serializable]
    public class LoaderConfig
    {
        public string _help =
            "Put the full path of each in-development mod DLL in DllPaths, using forward slashes " +
            "(C:/Users/you/MyMod/bin/Debug/netstandard2.1/MyMod.dll) or double backslashes. " +
            "When the DLL is rebuilt, the old version is disabled and the new one is enabled without restarting the game. " +
            "Do NOT also install that DLL in the game's Plugins folder. " +
            "ReloadKey forces a reload of everything (Unity Input System key name, e.g. F5; empty to turn off).";

        public List<string> DllPaths = new List<string>();
        public bool AutoReload = true;
        public string ReloadKey = "F5";
        public float PollIntervalSeconds = 0.5f;
        // How long a DLL must stay unchanged before it is loaded, so a half-written build is never picked up
        public float SettleSeconds = 0.75f;
    }

    internal static class ConfigStore
    {
        public const string FileName = "AutoModLoader.json";

        // <game folder>/config/AutoModLoader, found from the running game, so it works on any install.
        // Falls back to Unity's per-user data folder if the game folder can't be written to.
        public static string ResolveConfigDir()
        {
            try
            {
                // Application.dataPath is "<game folder>/Puck_Data"; its parent is the game folder
                DirectoryInfo gameRoot = Directory.GetParent(Application.dataPath);
                if (gameRoot != null)
                {
                    string dir = Path.Combine(gameRoot.FullName, "config", "AutoModLoader");
                    if (IsWritable(dir)) return dir;
                    Log.Warn("Can't write to " + dir + ", using the per-user data folder instead");
                }
            }
            catch (Exception e)
            {
                Log.Warn("Couldn't find the game folder: " + e.Message);
            }

            string fallback = Path.Combine(Application.persistentDataPath, "config", "AutoModLoader");
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        static bool IsWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write_test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Throws if the JSON is invalid; the caller keeps the previous settings in that case
        public static LoaderConfig LoadOrCreate(string path)
        {
            var config = new LoaderConfig();
            if (!File.Exists(path))
            {
                File.WriteAllText(path, JsonUtility.ToJson(config, true));
                Log.Info("Created default config at " + path);
                return config;
            }

            string json = System.Text.Encoding.UTF8.GetString(FileUtil.ReadAllBytesShared(path));
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException("config file is empty (maybe still being saved)");

            JsonUtility.FromJsonOverwrite(json, config); // fields missing from the file keep their defaults
            if (config.DllPaths == null) config.DllPaths = new List<string>();
            return config;
        }
    }

    internal static class FileUtil
    {
        // Reads without locking the file, so your build can delete or overwrite it at any time
        public static byte[] ReadAllBytesShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }
    }
}
