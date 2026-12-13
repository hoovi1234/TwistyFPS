using TwistyFPS.Config;

namespace TwistyFPS.Optimizer;

/// <summary>
/// One set of rendering limits. Every value is a ceiling: <see cref="GraphicsTweaks"/> only ever
/// lowers the game's own settings toward it, never raises them.
/// </summary>
public readonly struct Profile
{
    public readonly float RenderScale;
    public readonly int Msaa;
    public readonly ShadowLevel Shadows;
    public readonly int LightsPerObject;
    public readonly int TextureReduction;
    public readonly bool Hdr;
    public readonly bool Anisotropic;
    public readonly bool TwoBoneSkinning;

    public Profile(float renderScale, int msaa, ShadowLevel shadows, int lightsPerObject,
        int textureReduction, bool hdr, bool anisotropic, bool twoBoneSkinning)
    {
        RenderScale = renderScale;
        Msaa = msaa;
        Shadows = shadows;
        LightsPerObject = lightsPerObject;
        TextureReduction = textureReduction;
        Hdr = hdr;
        Anisotropic = anisotropic;
        TwoBoneSkinning = twoBoneSkinning;
    }

    /// <summary>The same limits with a different render scale (the upscaler's input scale).</summary>
    public Profile WithRenderScale(float renderScale) =>
        new(renderScale, Msaa, Shadows, LightsPerObject, TextureReduction, Hdr, Anisotropic, TwoBoneSkinning);

    public static Profile For(Preset preset) => preset switch
    {
        Preset.Balanced => new Profile(0.9f, 2, ShadowLevel.Reduced, 4, 0, hdr: true, anisotropic: true, twoBoneSkinning: false),
        Preset.Potato => new Profile(0.65f, 1, ShadowLevel.Off, 1, 2, hdr: false, anisotropic: false, twoBoneSkinning: true),
        Preset.Custom => new Profile(
            Settings.CustomRenderScale.Value,
            Settings.CustomMsaa.Value,
            Settings.CustomShadows.Value,
            Settings.CustomLightsPerObject.Value,
            Settings.CustomTextureReduction.Value,
            Settings.CustomHdr.Value,
            Settings.CustomAnisotropic.Value,
            Settings.CustomTwoBoneSkinning.Value),
        _ => new Profile(0.8f, 2, ShadowLevel.Off, 2, 1, hdr: true, anisotropic: false, twoBoneSkinning: true),
    };
}
