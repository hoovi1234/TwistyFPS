using System;
using BepInEx.Configuration;
using UnityEngine.InputSystem;

namespace TwistyFPS.Config;

public enum Preset
{
    /// <summary>Small cuts that are hard to notice.</summary>
    Balanced,
    /// <summary>The default: clear savings, still looks like the game.</summary>
    Performance,
    /// <summary>Everything the mod can cut, for very weak PCs.</summary>
    Potato,
    /// <summary>Use the values in the [Custom] section.</summary>
    Custom,
}

public enum UpscaleQuality
{
    /// <summary>Renders at 77% per axis.</summary>
    Quality,
    /// <summary>Renders at 67% per axis (the default).</summary>
    Balanced,
    /// <summary>Renders at 58% per axis.</summary>
    Performance,
    /// <summary>Renders at 50% per axis.</summary>
    UltraPerformance,
}

public enum ShadowLevel
{
    /// <summary>Leave the game's shadows alone.</summary>
    Game,
    /// <summary>Hard shadows from the sun only, one cascade, shorter distance, smaller shadow map.</summary>
    Reduced,
    /// <summary>No realtime shadows.</summary>
    Off,
}

/// <summary>
/// Persisted settings (BepInEx/config/com.hoovi1234.twistyfps.cfg). Bound once in <see cref="Init"/>;
/// every entry is non-null afterwards. <see cref="Changed"/> fires when any entry that affects
/// the applied profile changes (for example through a configuration manager).
/// </summary>
public static class Settings
{
    private const string General = "General";
    private const string Resolution = "Resolution";
    private const string Desktop = "Desktop";
    private const string Custom = "Custom";
    private const string Upscaler = "Upscaler";

    public static ConfigEntry<bool> Enabled = null!;
    public static ConfigEntry<Preset> Profile = null!;
    public static ConfigEntry<Key> ToggleKey = null!;
    public static ConfigEntry<Key> StatsKey = null!;
    public static ConfigEntry<Key> MenuKey = null!;

    public static ConfigEntry<bool> Adaptive = null!;
    public static ConfigEntry<float> MinRenderScale = null!;

    public static ConfigEntry<bool> ThirdPersonView = null!;

    public static ConfigEntry<bool> UpscalerEnabled = null!;
    public static ConfigEntry<UpscaleQuality> UpscalerQuality = null!;
    public static ConfigEntry<float> UpscalerSharpness = null!;
    public static ConfigEntry<bool> UpscalerSetupPrompt = null!;
    public static ConfigEntry<bool> UpscalerFlipJitterY = null!;

    public static ConfigEntry<float> CustomRenderScale = null!;
    public static ConfigEntry<int> CustomMsaa = null!;
    public static ConfigEntry<ShadowLevel> CustomShadows = null!;
    public static ConfigEntry<int> CustomLightsPerObject = null!;
    public static ConfigEntry<int> CustomTextureReduction = null!;
    public static ConfigEntry<bool> CustomHdr = null!;
    public static ConfigEntry<bool> CustomAnisotropic = null!;
    public static ConfigEntry<bool> CustomTwoBoneSkinning = null!;

    public static event Action? Changed;

    public static void Init(ConfigFile cfg)
    {
        Enabled = cfg.Bind(General, "Enabled", true,
            "Apply the optimizations. The toggle key switches this live, so you can compare.");
        Profile = cfg.Bind(General, "Preset", Preset.Performance,
            "Balanced: small cuts. Performance: clear savings, still looks like the game. Potato: everything the mod can cut. Custom: use the [Custom] section.");
        ToggleKey = cfg.Bind(General, "ToggleKey", Key.F9,
            "Desktop key (game window focused) that turns the optimizations on and off.");
        StatsKey = cfg.Bind(General, "StatsKey", Key.F10,
            "Desktop key that shows or hides the frame-time readout in the game window.");

        MenuKey = cfg.Bind(General, "MenuKey", Key.F8,
            "Desktop key that opens the settings menu in the game window.");

        Adaptive = cfg.Bind(Resolution, "Adaptive", true,
            "Lower the render resolution while frames miss the headset's refresh rate, and raise it again (up to the preset's scale) when there is headroom. Changes are spaced a few seconds apart.");
        MinRenderScale = cfg.Bind(Resolution, "MinRenderScale", 0.6f, new ConfigDescription(
            "The lowest render scale the adaptive mode goes to.", new AcceptableValueRange<float>(0.4f, 1f)));

        ThirdPersonView = cfg.Bind(Desktop, "ThirdPersonView", false,
            "Keep rendering the game's third-person camera to the desktop window while in VR. Off: the window shows your VR view instead, which saves drawing the whole scene a second time every frame. It is always kept on while the game itself needs it (the LCK camera tablet, the account/age-check screens) and when no headset is active.");

        UpscalerEnabled = cfg.Bind(Upscaler, "Enabled", true,
            "Temporal upscaling in VR: render fewer pixels and rebuild a full-resolution picture from several frames. Needs the TwistyUpscaler helper (the setup screen or the F8 menu installs it).");
        UpscalerQuality = cfg.Bind(Upscaler, "Quality", UpscaleQuality.Balanced,
            "How much smaller than the preset alone the game renders before upscaling: Quality 77%, Balanced 67%, Performance 58%, UltraPerformance 50% of the preset's render scale (per axis, never below 0.4). The picture is rebuilt at the game's own resolution. Adaptive resolution pauses while the upscaler runs.");
        UpscalerSharpness = cfg.Bind(Upscaler, "Sharpness", 0.25f, new ConfigDescription(
            "Edge sharpening of the upscaled picture.", new AcceptableValueRange<float>(0f, 1f)));
        UpscalerSetupPrompt = cfg.Bind(Upscaler, "SetupPrompt", true,
            "Show the setup screen in VR when the upscaler helper isn't installed.");
        UpscalerFlipJitterY = cfg.Bind(Upscaler, "FlipJitterY", false,
            "Troubleshooting only: reverses the vertical direction of the jitter TwistyFPS reports to the helper. The helper works out the right direction from the frames itself (since 1.1.4), so this only changes its starting guess.");

        CustomRenderScale = cfg.Bind(Custom, "RenderScale", 0.8f, new ConfigDescription(
            "Fraction of the game's render resolution (per axis).", new AcceptableValueRange<float>(0.4f, 1f)));
        CustomMsaa = cfg.Bind(Custom, "Msaa", 1, new ConfigDescription(
            "Most MSAA samples to use: 1 (off), 2, 4 or 8. Never raised above the game's own setting.", new AcceptableValueList<int>(1, 2, 4, 8)));
        CustomShadows = cfg.Bind(Custom, "Shadows", ShadowLevel.Off,
            "Game: unchanged. Reduced: hard sun shadows only, one cascade, at most 25 m. Off: no realtime shadows.");
        CustomLightsPerObject = cfg.Bind(Custom, "LightsPerObject", 2, new ConfigDescription(
            "Most extra (non-sun) lights shading one object. Never raised above the game's own setting.", new AcceptableValueRange<int>(0, 8)));
        CustomTextureReduction = cfg.Bind(Custom, "TextureReduction", 1, new ConfigDescription(
            "Texture mip levels to skip: 0 full size, 1 half, 2 quarter, 3 eighth. Saves video memory on cards that run out of it.", new AcceptableValueRange<int>(0, 3)));
        CustomHdr = cfg.Bind(Custom, "Hdr", true,
            "Keep HDR rendering. Off uses a lighter colour buffer; bright highlights can look a little flatter.");
        CustomAnisotropic = cfg.Bind(Custom, "AnisotropicFiltering", false,
            "Keep anisotropic texture filtering (sharper floors at an angle).");
        CustomTwoBoneSkinning = cfg.Bind(Custom, "TwoBoneSkinning", true,
            "Skin animated meshes with at most two bones per vertex.");

        // Keys and the upscaler's per-frame values are read every frame; everything else changes the applied profile.
        cfg.SettingChanged += (_, e) =>
        {
            if (e.ChangedSetting != ToggleKey && e.ChangedSetting != StatsKey && e.ChangedSetting != MenuKey
                && e.ChangedSetting != UpscalerSharpness && e.ChangedSetting != UpscalerSetupPrompt && e.ChangedSetting != UpscalerFlipJitterY)
                Changed?.Invoke();
        };
    }
}
