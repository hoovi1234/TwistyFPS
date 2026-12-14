using System;
using System.Globalization;
using TwistyFPS.Config;
using TwistyFPS.Optimizer;
using TwistyFPS.Upscaler;
using UnityEngine;

namespace TwistyFPS.UI;

/// <summary>
/// The F8 settings window in the desktop game window (IMGUI, like Twisty's desktop window). Every control writes
/// the same config entry the .cfg file holds, so changes apply at once and are saved. Disabled while closed, so it
/// costs nothing then.
/// </summary>
internal sealed class SettingsMenu : MonoBehaviour
{
    private const int WindowId = 0x7F5_0F08;
    private const string Title = Constants.Name + " " + Constants.Version + "  (F8 to close)";

    private static readonly string[] s_presets = { "Balanced", "Performance", "Potato", "Custom" };
    private static readonly string[] s_qualities = { "Quality", "Balanced", "Perf", "Ultra" };

    private Rect _rect = new(40f, 40f, 460f, 10f);
    private GUIStyle? _wrap;
    private GUIStyle? _heading;

    public FpsOptimizer? Owner;

    private void OnGUI()
    {
        try
        {
            _wrap ??= new GUIStyle(GUI.skin.label) { wordWrap = true };
            _heading ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            _rect = GUILayout.Window(WindowId, _rect, Draw, Title);
        }
        catch (Exception ex)
        {
            Log.Once("menu.gui", ex);
        }
    }

    private void Draw(int id)
    {
        Toggle(Settings.Enabled, "Optimizations on (F9 compares)");

        GUILayout.Label("Preset", _heading);
        int preset = GUILayout.Toolbar((int)Settings.Profile.Value, s_presets);
        if (preset != (int)Settings.Profile.Value)
            Settings.Profile.Value = (Preset)preset;

        GUILayout.Space(6f);
        GUILayout.Label("Resolution", _heading);
        Toggle(Settings.Adaptive, "Adaptive resolution");
        Slider(Settings.MinRenderScale, "Lowest render scale", 0.4f, 1f);
        GUILayout.Label("Render scale now: " + GraphicsTweaks.RenderScale.ToString("0.00", CultureInfo.InvariantCulture), _wrap);

        GUILayout.Space(6f);
        GUILayout.Label("Temporal upscaler (VR)", _heading);
        DrawUpscaler();

        GUILayout.Space(6f);
        GUILayout.Label("Desktop", _heading);
        Toggle(Settings.ThirdPersonView, "Third-person view in the window (costs a second render)");
        if (Owner != null)
        {
            bool stats = GUILayout.Toggle(Owner.StatsVisible, "Frame-time readout (F10)");
            if (stats != Owner.StatsVisible)
                Owner.StatsVisible = stats;
        }

        GUILayout.Space(6f);
        if (GUILayout.Button("Close"))
            enabled = false;
        GUI.DragWindow();
    }

    private void DrawUpscaler()
    {
        TemporalUpscaler? up = Owner?.Upscaler;
        if (up == null)
            return;

        switch (up.Current)
        {
            case TemporalUpscaler.Phase.NotInstalled:
                if (Helper.Outdated)
                    GUILayout.Label("The installed helper (TwistyUpscaler.dll) is out of date for this TwistyFPS.", _wrap);
                else
                    GUILayout.Label("The helper (TwistyUpscaler.dll) isn't installed.", _wrap);
                if (HelperInstaller.Current == HelperInstaller.State.Failed && up.Detail.Length > 0)
                    GUILayout.Label("Last install failed: " + up.Detail, _wrap);
                if (GUILayout.Button((Helper.Outdated ? "Update helper (" : "Install helper (") + HelperInstaller.SizeText + " from github.com/hoovi1234/TwistyFPS)"))
                    HelperInstaller.Begin(this);
                break;
            case TemporalUpscaler.Phase.Installing:
                GUILayout.Label("Downloading and checking the helper...", _wrap);
                break;
            case TemporalUpscaler.Phase.Off:
                GUILayout.Label(Settings.UpscalerEnabled.Value && Settings.Enabled.Value ? "Waiting for a headset." : "Off.", _wrap);
                break;
            case TemporalUpscaler.Phase.Error:
                GUILayout.Label("Not running: " + up.Detail, _wrap);
                if (GUILayout.Button("Retry"))
                    up.Retry();
                break;
            case TemporalUpscaler.Phase.Starting:
                GUILayout.Label("Starting...", _wrap);
                break;
            case TemporalUpscaler.Phase.Running:
                GUILayout.Label("Running: " + up.InputWidth + "x" + up.InputHeight + " -> " + up.OutputWidth + "x" + up.OutputHeight + " per eye.", _wrap);
                if (up.Directions.Length > 0)
                    GUILayout.Label(up.Directions, _wrap);
                break;
            case TemporalUpscaler.Phase.PassingThrough:
                GUILayout.Label(up.Detail, _wrap);
                break;
        }

        Toggle(Settings.UpscalerEnabled, "Upscale");
        int q = GUILayout.Toolbar((int)Settings.UpscalerQuality.Value, s_qualities);
        if (q != (int)Settings.UpscalerQuality.Value)
            Settings.UpscalerQuality.Value = (UpscaleQuality)q;
        Profile preset = Profile.For(Settings.Profile.Value);
        GUILayout.Label("Draws " + Percent(FpsOptimizer.UpscalerInputScale(preset)) + " per axis while upscaling (the preset alone: "
            + Percent(Mathf.Min(preset.RenderScale, GraphicsTweaks.GameRenderScale)) + "); the headset gets the game's full size. Adaptive resolution pauses meanwhile.", _wrap);
        Slider(Settings.UpscalerSharpness, "Sharpness", 0f, 1f);
    }

    private static string Percent(float scale) => Mathf.RoundToInt(scale * 100f).ToString(CultureInfo.InvariantCulture) + "%";

    private static void Toggle(BepInEx.Configuration.ConfigEntry<bool> entry, string label)
    {
        bool v = GUILayout.Toggle(entry.Value, label);
        if (v != entry.Value)
            entry.Value = v;
    }

    /// <summary>A slider in 0.05 steps, so dragging writes the config only when the value really changes.</summary>
    private static void Slider(BepInEx.Configuration.ConfigEntry<float> entry, string label, float min, float max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label + " " + entry.Value.ToString("0.00", CultureInfo.InvariantCulture), GUILayout.Width(190f));
        float v = Mathf.Round(GUILayout.HorizontalSlider(entry.Value, min, max) * 20f) / 20f;
        GUILayout.EndHorizontal();
        if (Mathf.Abs(v - entry.Value) > 0.001f)
            entry.Value = v;
    }
}
