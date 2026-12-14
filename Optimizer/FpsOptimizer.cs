using System;
using TwistyFPS.Config;
using TwistyFPS.UI;
using TwistyFPS.Upscaler;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TwistyFPS.Optimizer;

/// <summary>
/// Applies the chosen preset, keeps it applied, and runs the per-frame parts (shoulder camera, adaptive
/// resolution, temporal upscaler, hotkeys, menus). Lives on the plugin's DontDestroyOnLoad root; destroying it
/// restores the game's settings.
/// </summary>
internal sealed class FpsOptimizer : MonoBehaviour
{
    private const float RetryInterval = 2f;

    private readonly ShoulderCamera _shoulder = new();
    private readonly AdaptiveResolution _adaptive = new();
    private readonly TemporalUpscaler _upscaler = new();
    private StatsOverlay? _overlay;
    private SettingsMenu? _menu;
    private SetupPanel? _setup;
    private bool _dirty = true;
    private float _retry;

    public AdaptiveResolution Adaptive => _adaptive;
    public bool ShoulderCameraOff => _shoulder.Suppressed;
    public TemporalUpscaler Upscaler => _upscaler;

    /// <summary>Whether the F10 readout is showing (the F8 menu toggles it too).</summary>
    public bool StatsVisible
    {
        get => _overlay != null && _overlay.enabled;
        set
        {
            if (_overlay != null)
                _overlay.enabled = value;
        }
    }

    private void Awake()
    {
        Settings.Changed += MarkDirty;
        _upscaler.ScaleChanged += MarkDirty;
        _overlay = gameObject.AddComponent<StatsOverlay>();
        _overlay.Owner = this;
        _overlay.enabled = false;
        _menu = gameObject.AddComponent<SettingsMenu>();
        _menu.Owner = this;
        _menu.enabled = false;
        _setup = gameObject.AddComponent<SetupPanel>();
        _setup.Owner = this;
    }

    private void OnDestroy()
    {
        Settings.Changed -= MarkDirty;
        _upscaler.ScaleChanged -= MarkDirty;
        Run(_upscaler.Shutdown, "optimizer.destroy.upscaler");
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
                {
                    Profile profile = Profile.For(Settings.Profile.Value);
                    if (_upscaler.Upscaling)
                        profile = profile.WithRenderScale(UpscalerInputScale(profile));
                    GraphicsTweaks.Apply(profile);
                }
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
            // Paused while upscaling: every step re-creates the eye textures and restarts the upscaler's history.
            if (on && Settings.Adaptive.Value && GraphicsTweaks.Applied && !_upscaler.Upscaling)
                _adaptive.Tick(Time.unscaledDeltaTime);
        }
        catch (Exception ex)
        {
            Log.Once("optimizer.adaptive", ex);
        }

        try
        {
            _upscaler.Tick(Time.unscaledDeltaTime);
        }
        catch (Exception ex)
        {
            Log.Once("optimizer.upscaler", ex);
        }
    }

    /// <summary>The render scale while upscaling: a fraction of what the preset alone would draw.</summary>
    public static float UpscalerInputScale(in Profile preset) =>
        TemporalUpscaler.InputScale(Mathf.Min(preset.RenderScale, GraphicsTweaks.GameRenderScale), Settings.UpscalerQuality.Value);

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

        if (_menu != null && Pressed(keyboard, Settings.MenuKey.Value))
            _menu.enabled = !_menu.enabled;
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
