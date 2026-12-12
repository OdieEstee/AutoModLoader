using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace AutoModLoader
{
    // One in-development DLL from the config: watches the file and swaps versions when it changes.
    internal class WatchedMod
    {
        public readonly string FilePath;
        public string Name => Path.GetFileName(FilePath);

        Assembly assembly;
        readonly List<IPuckPlugin> plugins = new List<IPuckPlugin>();
        bool everLoaded;

        // The file version that is currently running (or that last failed, so we don't retry it forever)
        DateTime loadedWriteTime;
        long loadedLength = -1;
        DateTime failedWriteTime;
        long failedLength = -1;

        // What the last poll saw, used to wait until the build has finished writing
        bool seenExists;
        DateTime seenWriteTime;
        long seenLength = -1;
        float stableSince;
        bool missingLogged;

        public WatchedMod(string filePath)
        {
            FilePath = filePath;
        }

        public bool IsLoaded => assembly != null;

        public void Poll(float now, float settleSeconds, bool autoReload)
        {
            var info = new FileInfo(FilePath);
            bool exists = info.Exists;
            DateTime writeTime = exists ? info.LastWriteTimeUtc : default(DateTime);
            long length = exists ? info.Length : -1;

            // Something changed since the last poll: deleted, re-added, or still being written
            if (exists != seenExists || writeTime != seenWriteTime || length != seenLength)
            {
                if (!exists && seenExists && IsLoaded)
                    Log.Info(Name + ": file removed, waiting for the new build (current version keeps running)");
                seenExists = exists;
                seenWriteTime = writeTime;
                seenLength = length;
                stableSince = now;
                return;
            }

            if (!exists)
            {
                if (!everLoaded && !missingLogged)
                {
                    Log.Warn(Name + ": not found at " + FilePath + " (will load it as soon as it appears)");
                    missingLogged = true;
                }
                return;
            }

            if (now - stableSince < settleSeconds) return;                         // build may still be writing
            if (writeTime == loadedWriteTime && length == loadedLength) return;   // this version is already running
            if (writeTime == failedWriteTime && length == failedLength) return;   // this version already failed
            if (everLoaded && !autoReload) return;                                // auto reload turned off

            TryReload(IsLoaded ? "file changed" : "first load", writeTime, length);
        }

        // Reload button: load the current file even if it looks unchanged or failed before
        public void ForceReload()
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists)
            {
                Log.Warn(Name + ": can't reload, file not found at " + FilePath);
                return;
            }
            TryReload("manual reload", info.LastWriteTimeUtc, info.Length);
        }

        void TryReload(string reason, DateTime writeTime, long length)
        {
            byte[] dllBytes;
            byte[] pdbBytes = null;
            try
            {
                dllBytes = FileUtil.ReadAllBytesShared(FilePath);
                string pdbPath = Path.ChangeExtension(FilePath, ".pdb");
                if (File.Exists(pdbPath))
                {
                    try { pdbBytes = FileUtil.ReadAllBytesShared(pdbPath); }
                    catch (Exception) { pdbBytes = null; } // symbols are optional (they add line numbers to errors)
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Usually the compiler still has the file open. The next poll tries again.
                Log.Warn(Name + ": can't read yet (" + e.Message + "), retrying");
                return;
            }

            // Mono treats two assemblies with the same name as the same assembly: loading a rebuilt
            // MyPuckMod.dll would quietly give back the FIRST version again. So every load gets a
            // unique in-memory name (MyPuckMod-hot<ticks>). The file on disk is never modified.
            string assemblyName;
            string uniqueName;
            byte[] renamedDll;
            byte[] renamedPdb;
            try
            {
                renamedDll = AssemblyRenamer.Rename(dllBytes, pdbBytes, Path.GetDirectoryName(FilePath),
                    out assemblyName, out uniqueName, out renamedPdb);
            }
            catch (Exception e)
            {
                MarkFailed(writeTime, length);
                Log.Error(Name + ": not a valid .NET DLL (or couldn't be renamed for reloading): " + e.Message);
                return;
            }

            if (IsAlsoInstalledInGame(assemblyName))
            {
                MarkFailed(writeTime, length);
                Log.Error(assemblyName + " is also installed in the game's Plugins folder, so it would run twice. " +
                          "Remove it from there (and stop your build from copying it there), then press the reload key.");
                return;
            }

            // Loading from bytes (not from the file) is what keeps the DLL unlocked
            Assembly newAssembly;
            try
            {
                newAssembly = renamedPdb != null ? Assembly.Load(renamedDll, renamedPdb) : Assembly.Load(renamedDll);
            }
            catch (Exception e)
            {
                MarkFailed(writeTime, length);
                Log.Error(Name + ": failed to load: " + e.Message);
                return;
            }

            List<Type> pluginTypes = FindPluginTypes(newAssembly);
            if (pluginTypes.Count == 0)
            {
                MarkFailed(writeTime, length);
                Log.Error(Name + ": no public class implementing IPuckPlugin found");
                return;
            }

            // Create the new plugins before touching the old version, so a broken build
            // that can't even be constructed leaves the old version running.
            var newPlugins = new List<IPuckPlugin>();
            foreach (Type type in pluginTypes)
            {
                try
                {
                    newPlugins.Add((IPuckPlugin)Activator.CreateInstance(type));
                }
                catch (Exception e)
                {
                    Log.Error(Name + ": couldn't create " + type.FullName + ": " + (e.InnerException ?? e));
                }
            }
            if (newPlugins.Count == 0)
            {
                MarkFailed(writeTime, length);
                return;
            }

            // Swap: disable the old version, enable the new one
            Unload();
            assembly = newAssembly;
            everLoaded = true;
            loadedWriteTime = writeTime;
            loadedLength = length;

            int enabled = 0;
            foreach (IPuckPlugin plugin in newPlugins)
            {
                // Kept in the list even if OnEnable fails, so OnDisable still gets a chance to clean up
                plugins.Add(plugin);
                try
                {
                    if (plugin.OnEnable()) enabled++;
                    else Log.Warn(Name + ": " + plugin.GetType().FullName + ".OnEnable() returned false");
                }
                catch (Exception e)
                {
                    Log.Error(Name + ": " + plugin.GetType().FullName + ".OnEnable() threw: " + e);
                }
            }

            Log.Info("Loaded " + assemblyName + " as " + uniqueName + " (" + reason + "), " +
                     enabled + "/" + newPlugins.Count + " plugin(s) enabled");
        }

        public void Unload()
        {
            if (assembly == null && plugins.Count == 0) return;

            foreach (IPuckPlugin plugin in plugins)
            {
                try
                {
                    if (!plugin.OnDisable())
                        Log.Warn(Name + ": " + plugin.GetType().FullName + ".OnDisable() returned false");
                }
                catch (Exception e)
                {
                    Log.Error(Name + ": " + plugin.GetType().FullName + ".OnDisable() threw: " + e);
                }
            }

            plugins.Clear();
            assembly = null;
            Log.Info(Name + ": previous version disabled");
            // Note: .NET/Mono can't unload an assembly, so the old code stays in memory
            // (inactive) until the game closes. That is normal for hot reloading.
        }

        void MarkFailed(DateTime writeTime, long length)
        {
            failedWriteTime = writeTime;
            failedLength = length;
        }

        static List<Type> FindPluginTypes(Assembly asm)
        {
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t != null).ToArray();
                foreach (Exception le in e.LoaderExceptions.Where(x => x != null).Take(5))
                    Log.Warn("Type load problem: " + le.Message);
            }

            return types
                .Where(t => t.IsClass && !t.IsAbstract && typeof(IPuckPlugin).IsAssignableFrom(t))
                .ToList();
        }

        // True if the game itself loaded an assembly with this name from a file (its Plugins folder).
        // Our own hot-loaded copies are loaded from bytes and have no Location (and a renamed name), so they don't count.
        static bool IsAlsoInstalledInGame(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string location;
                try { location = a.Location; }
                catch (Exception) { location = null; }
                if (!string.IsNullOrEmpty(location) && a.GetName().Name == name) return true;
            }
            return false;
        }
    }
}
