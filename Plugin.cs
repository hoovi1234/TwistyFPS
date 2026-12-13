using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using TwistyFPS.Config;
using TwistyFPS.Optimizer;
using TwistyFPS.Patches;
using UnityEngine;

namespace TwistyFPS;

[BepInPlugin(Constants.Guid, Constants.Name, Constants.Version)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;

    private GameObject? _root;

    private void Awake()
    {
        Log = Logger;
        Settings.Init(Config);
        HarmonyPatches.Patch();
        GorillaTagger.OnPlayerSpawned(Init);
    }

    private void Init()
    {
        if (_root != null)
            return;

        try
        {
            _root = new GameObject(Constants.Name);
            DontDestroyOnLoad(_root);
            _root.AddComponent<FpsOptimizer>();
            TwistyFPS.Log.Info($"{Constants.Name} {Constants.Version} initialized.");
        }
        catch (Exception ex)
        {
            TwistyFPS.Log.Once("plugin.init", ex);
        }
    }

    private void OnDestroy()
    {
        HarmonyPatches.Unpatch();
        if (_root != null)
            Destroy(_root);
    }
}

/// <summary>
/// Logging facade over the plugin's BepInEx logger.
/// <see cref="Once"/> reports an exception the first time a given site fails and stays
/// silent afterwards, so a broken per-frame callback can never spam the log.
/// Main-thread only.
/// </summary>
public static class Log
{
    private static readonly HashSet<string> s_reported = new(StringComparer.Ordinal);

    /// <summary>Logs <paramref name="ex"/> as an error the first time <paramref name="key"/> is seen.</summary>
    public static void Once(string key, Exception ex)
    {
        if (!s_reported.Add(key ?? string.Empty))
            return;

        Error($"[{key}] {ex}");
    }

    public static void Info(string msg)
    {
        if (Plugin.Log != null) Plugin.Log.LogInfo(msg);
        else Debug.Log($"[{Constants.Name}] {msg}");
    }

    public static void Warn(string msg)
    {
        if (Plugin.Log != null) Plugin.Log.LogWarning(msg);
        else Debug.LogWarning($"[{Constants.Name}] {msg}");
    }

    public static void Error(string msg)
    {
        if (Plugin.Log != null) Plugin.Log.LogError(msg);
        else Debug.LogError($"[{Constants.Name}] {msg}");
    }
}
