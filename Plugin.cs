using System;
using UnityEngine;

namespace AutoModLoader
{
    // Entry point the game finds and enables. All the real work happens in LoaderBehaviour,
    // because a MonoBehaviour gives us Update() on Unity's main thread.
    public class Plugin : IPuckPlugin
    {
        static GameObject host;

        public bool OnEnable()
        {
            try
            {
                host = new GameObject("AutoModLoader");
                UnityEngine.Object.DontDestroyOnLoad(host);
                host.AddComponent<LoaderBehaviour>(); // Awake() runs right here
                Log.Info("Enabled");
                return true;
            }
            catch (Exception e)
            {
                Log.Error("Failed to enable: " + e);
                return false;
            }
        }

        public bool OnDisable()
        {
            if (host != null)
            {
                LoaderBehaviour behaviour = host.GetComponent<LoaderBehaviour>();
                if (behaviour != null) behaviour.UnloadAll(); // run the dev mods' OnDisable right away
                UnityEngine.Object.Destroy(host);
                host = null;
            }
            Log.Info("Disabled");
            return true;
        }
    }

    internal static class Log
    {
        const string Prefix = "[AutoModLoader] ";
        public static void Info(string msg) => Debug.Log(Prefix + msg);
        public static void Warn(string msg) => Debug.LogWarning(Prefix + msg);
        public static void Error(string msg) => Debug.LogError(Prefix + msg);
    }
}
