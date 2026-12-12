using System;
using TwistyFPS.Config;
using TwistyFPS.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TwistyFPS.Optimizer;

/// <summary>
/// Applies the chosen preset, keeps it applied, and runs the per-frame parts (shoulder camera, adaptive
/// resolution, hotkeys). Lives on the plugin's DontDestroyOnLoad root; destroying it restores the game's settings.
/// </summary>
internal sealed class FpsOptimizer : MonoBehaviour
{
    private const float RetryInterval = 2f;

    private readonly ShoulderCamera _shoulder = new();
    private readonly AdaptiveResolution _adaptive = new();
    private StatsOverlay? _overlay;
    private bool _dirty = true;
    private float _retry;

    public AdaptiveResolution Adaptive => _adaptive;
    public bool ShoulderCameraOff => _shoulder.Suppressed;

    private void Awake()
    {
        Settings.Changed += MarkDirty;
        _overlay = gameObject.AddComponent<StatsOverlay>();
        _overlay.Owner = this;
        _overlay.enabled = false;
    }

    private void OnDestroy()
    {
        Settings.Changed -= MarkDirty;
        Run(_shoulder.Release, "optimizer.destroy.camera");
        Run(GraphicsTweaks.Restore, "optimizer.destroy.restore");
    }

    private void MarkDirty() => _dirty = true;

    private void Update()
    {
        Run(ReadKeys, "optimizer.keys");

        bool on = Settings.Enabled.Value;
        try
        {
            // Re-apply after a settings change, or retry while the pipeline asset isn't there (or was swapped).
            _retry -= Time.unscaledDeltaTime;
            if (_dirty || (on && !GraphicsTweaks.Applied && _retry <= 0f))
            {
                _dirty = false;
                _retry = RetryInterval;
                _adaptive.Reset();
                if (on)
                    GraphicsTweaks.Apply(Profile.For(Settings.Profile.Value));
                else
                    GraphicsTweaks.Restore();
            }
        }
        catch (Exception ex)
        {
            Log.Once("optimizer.apply", ex);
        }

        try
        {
            _shoulder.Tick(on && !Settings.ThirdPersonView.Value);
        }
        catch (Exception ex)
        {
            Log.Once("optimizer.camera", ex);
        }

        try
        {
            if (on && Settings.Adaptive.Value && GraphicsTweaks.Applied)
                _adaptive.Tick(Time.unscaledDeltaTime);
        }
        catch (Exception ex)
        {
            Log.Once("optimizer.adaptive", ex);
        }
    }

    private void ReadKeys()
    {
        var keyboard = Keyboard.current;
        if (keyboard == null || !Application.isFocused)
            return;

        if (Pressed(keyboard, Settings.ToggleKey.Value))
        {
            Settings.Enabled.Value = !Settings.Enabled.Value;
            Log.Info(Settings.Enabled.Value ? "Optimizations on." : "Optimizations off (game settings).");
        }

        if (_overlay != null && Pressed(keyboard, Settings.StatsKey.Value))
            _overlay.enabled = !_overlay.enabled;
    }

    private static bool Pressed(Keyboard keyboard, Key key) =>
        key != Key.None && keyboard[key].wasPressedThisFrame;

    private static void Run(Action action, string key)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Once(key, ex);
        }
    }
}
