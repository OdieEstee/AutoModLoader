using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.InputSystem;

namespace AutoModLoader
{
    // Lives on a hidden GameObject. Everything runs in Update() on Unity's main thread,
    // which is required because the loaded mods touch Unity objects in OnEnable/OnDisable.
    public class LoaderBehaviour : MonoBehaviour
    {
        LoaderConfig config = new LoaderConfig();
        string configDir;
        string configPath;
        DateTime configWriteTime;
        long configLength = -1;

        readonly Dictionary<string, WatchedMod> mods =
            new Dictionary<string, WatchedMod>(StringComparer.OrdinalIgnoreCase);

        // Dependencies that sit next to a dev DLL, cached per file version
        readonly Dictionary<string, KeyValuePair<DateTime, Assembly>> dependencyCache =
            new Dictionary<string, KeyValuePair<DateTime, Assembly>>(StringComparer.OrdinalIgnoreCase);

        Key reloadKey = Key.F5;
        float nextPoll;
        bool unloaded;

        void Awake()
        {
            configDir = ConfigStore.ResolveConfigDir();
            configPath = Path.Combine(configDir, ConfigStore.FileName);
            Log.Info("Config file: " + configPath);

            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
            ReloadConfig();
        }

        void Update()
        {
            if (unloaded) return;
            float now = Time.unscaledTime;

            try
            {
                Keyboard keyboard = Keyboard.current; // null on a dedicated server (no keyboard)
                if (reloadKey != Key.None && keyboard != null && keyboard[reloadKey].wasPressedThisFrame)
                {
                    Log.Info("Reload key pressed, reloading config and all mods");
                    ReloadConfig();
                    foreach (WatchedMod mod in mods.Values) mod.ForceReload();
                }
            }
            catch (Exception e)
            {
                Log.Error("Reload key failed: " + e);
            }

            if (now < nextPoll) return;
            nextPoll = now + Mathf.Max(0.1f, config.PollIntervalSeconds);

            CheckConfigChanged();

            foreach (WatchedMod mod in mods.Values)
            {
                try
                {
                    mod.Poll(now, Mathf.Max(0f, config.SettleSeconds), config.AutoReload);
                }
                catch (Exception e)
                {
                    Log.Error(mod.Name + ": " + e);
                }
            }
        }

        void OnDestroy()
        {
            UnloadAll();
        }

        public void UnloadAll()
        {
            if (unloaded) return;
            unloaded = true;
            foreach (WatchedMod mod in mods.Values) mod.Unload();
            mods.Clear();
            AppDomain.CurrentDomain.AssemblyResolve -= OnAssemblyResolve;
        }

        // ---------- config ----------

        void CheckConfigChanged()
        {
            var info = new FileInfo(configPath);
            if (!info.Exists)
            {
                ReloadConfig(); // deleted: recreate the default file
                return;
            }
            if (info.LastWriteTimeUtc != configWriteTime || info.Length != configLength)
            {
                Log.Info("Config changed, reloading it");
                ReloadConfig();
            }
        }

        void ReloadConfig()
        {
            LoaderConfig newConfig;
            try
            {
                newConfig = ConfigStore.LoadOrCreate(configPath);
            }
            catch (Exception e)
            {
                RememberConfigVersion(); // don't retry until the file changes again
                Log.Error("Config has an error, keeping the previous settings: " + e.Message);
                return;
            }

            RememberConfigVersion();
            config = newConfig;
            reloadKey = ParseKey(config.ReloadKey);
            SyncModList();
        }

        void RememberConfigVersion()
        {
            var info = new FileInfo(configPath);
            configWriteTime = info.Exists ? info.LastWriteTimeUtc : default(DateTime);
            configLength = info.Exists ? info.Length : -1;
        }

        // Start watching new paths, unload and forget paths that were removed from the config
        void SyncModList()
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in config.DllPaths)
            {
                string path = ResolvePath(raw);
                if (path == null || !wanted.Add(path)) continue;
                if (!mods.ContainsKey(path))
                {
                    mods[path] = new WatchedMod(path);
                    Log.Info("Watching " + path);
                }
            }

            foreach (string path in mods.Keys.ToList())
            {
                if (wanted.Contains(path)) continue;
                mods[path].Unload();
                mods.Remove(path);
                Log.Info("Stopped watching " + path);
            }
        }

        string ResolvePath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                // Accepts "Copy as path" quotes, %USERPROFILE%-style variables, and paths relative to the config folder
                string path = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                if (!Path.IsPathRooted(path)) path = Path.Combine(configDir, path);
                path = Path.GetFullPath(path);

                string self = typeof(Plugin).Assembly.Location;
                if (!string.IsNullOrEmpty(self) &&
                    string.Equals(Path.GetFullPath(self), path, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn("Ignoring " + path + ": that's AutoModLoader itself");
                    return null;
                }
                return path;
            }
            catch (Exception e)
            {
                Log.Error("Invalid path in config \"" + raw + "\": " + e.Message);
                return null;
            }
        }

        static Key ParseKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Key.None;
            if (Enum.TryParse(name.Trim(), true, out Key key) && key != Key.None) return key;
            Log.Warn("Unknown ReloadKey \"" + name + "\" (use a key name like F5 or R), reload key is off");
            return Key.None;
        }

        // ---------- dependencies ----------

        // If a dev mod references another DLL sitting next to it (not a game DLL), load that from bytes too
        Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            string name;
            try { name = new AssemblyName(args.Name).Name; }
            catch (Exception) { return null; }

            foreach (WatchedMod mod in mods.Values.ToList())
            {
                string dir = Path.GetDirectoryName(mod.FilePath);
                if (dir == null) continue;
                string candidate = Path.Combine(dir, name + ".dll");
                if (!File.Exists(candidate)) continue;

                try
                {
                    DateTime writeTime = File.GetLastWriteTimeUtc(candidate);
                    if (dependencyCache.TryGetValue(candidate, out var cached) && cached.Key == writeTime)
                        return cached.Value;

                    Assembly dependency = Assembly.Load(FileUtil.ReadAllBytesShared(candidate));
                    dependencyCache[candidate] = new KeyValuePair<DateTime, Assembly>(writeTime, dependency);
                    Log.Info("Loaded dependency " + name + " from " + candidate);
                    return dependency;
                }
                catch (Exception e)
                {
                    Log.Warn("Couldn't load dependency " + candidate + ": " + e.Message);
                }
            }
            return null;
        }
    }
}
