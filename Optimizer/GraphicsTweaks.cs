using System.Globalization;
using System.Text;
using TwistyFPS.Config;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TwistyFPS.Optimizer;

/// <summary>
/// Applies a <see cref="Profile"/> to the active URP asset and <see cref="QualitySettings"/>, and puts the
/// game's own values back on <see cref="Restore"/>. The originals are captured the first time an asset is
/// touched, so turning the mod off (or a preset change) always starts from the game's settings.
/// </summary>
/// <remarks>
/// Everything here changes only how this client draws the frame. Nothing is removed from view: no LOD,
/// culling distance, fog, post-processing or camera clip plane is touched, so there is nothing to see
/// through. Physics, frame cap and timing are left to the game (it derives them from the headset's
/// refresh rate), and nothing reaches the network.
/// Render scale is the one that works in VR: URP pushes <c>asset.renderScale</c> into the XR display every
/// frame, so <c>XRSettings.eyeTextureResolutionScale</c> (which the game sets) is overwritten anyway.
/// Changing it, MSAA or HDR re-creates the eye textures, so callers change them rarely.
/// </remarks>
internal static class GraphicsTweaks
{
    private const int ParticleRaycastBudget = 64;
    private const float ReducedShadowDistance = 25f;
    private const int ReducedShadowmapResolution = 1024;

    private struct Original
    {
        public float RenderScale;
        public int Msaa;
        public bool Hdr;
        public bool MainShadows;
        public bool AdditionalShadows;
        public bool SoftShadows;
        public float ShadowDistance;
        public int ShadowCascades;
        public int ShadowmapResolution;
        public int LightsPerObject;
        public int TextureMipLimit;
        public AnisotropicFiltering Anisotropic;
        public SkinWeights SkinWeights;
        public bool RealtimeReflectionProbes;
        public int ParticleRaycastBudget;
    }

    private static UniversalRenderPipelineAsset? s_asset;
    private static Original s_orig;
    private static float s_scaleCeiling = 1f;
    private static bool s_warnedNoAsset;

    /// <summary>The pipeline asset currently rendering, or null before URP is up.</summary>
    public static UniversalRenderPipelineAsset? CurrentAsset => GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;

    /// <summary>True while a profile is applied to <see cref="CurrentAsset"/>.</summary>
    public static bool Applied => s_asset != null && s_asset == CurrentAsset;

    /// <summary>The render scale the applied profile allows (adaptive mode stays at or below it).</summary>
    public static float ScaleCeiling => s_scaleCeiling;

    public static float RenderScale => CurrentAsset is { } a ? a.renderScale : 1f;

    /// <summary>The game's own render scale (before any profile), or the current one when nothing is applied.</summary>
    public static float GameRenderScale => Applied ? s_orig.RenderScale : RenderScale;

    public static void Apply(in Profile p)
    {
        var asset = CurrentAsset;
        if (asset == null)
        {
            if (!s_warnedNoAsset)
                Log.Warn("No URP asset is active yet; will retry.");
            s_warnedNoAsset = true;
            return;
        }

        // A different asset (should not happen in this game, but custom content could swap it): give the
        // old one back before taking over the new one.
        if (s_asset != null && s_asset != asset)
            Restore();
        if (s_asset == null)
        {
            s_asset = asset;
            s_orig = Capture(asset);
        }

        var o = s_orig;
        s_scaleCeiling = Mathf.Min(o.RenderScale, p.RenderScale);
        asset.renderScale = s_scaleCeiling;
        asset.msaaSampleCount = Mathf.Min(o.Msaa, Mathf.Max(1, p.Msaa));
        asset.supportsHDR = o.Hdr && p.Hdr;
        asset.maxAdditionalLightsCount = Mathf.Min(o.LightsPerObject, Mathf.Max(0, p.LightsPerObject));

        // Shadows: restore first, so switching from Off to Reduced brings the sun shadows back.
        RestoreShadows(asset, o);
        switch (p.Shadows)
        {
            case ShadowLevel.Reduced:
                asset.supportsSoftShadows = false;
                asset.supportsAdditionalLightShadows = false;
                asset.shadowDistance = Mathf.Min(o.ShadowDistance, ReducedShadowDistance);
                asset.shadowCascadeCount = 1;
                asset.mainLightShadowmapResolution = Mathf.Min(o.ShadowmapResolution, ReducedShadowmapResolution);
                break;
            case ShadowLevel.Off:
                asset.supportsMainLightShadows = false;
                asset.supportsAdditionalLightShadows = false;
                asset.supportsSoftShadows = false;
                break;
        }

        QualitySettings.globalTextureMipmapLimit = Mathf.Max(o.TextureMipLimit, Mathf.Clamp(p.TextureReduction, 0, 3));
        QualitySettings.anisotropicFiltering = p.Anisotropic ? o.Anisotropic : AnisotropicFiltering.Disable;
        if (p.TwoBoneSkinning && (o.SkinWeights == SkinWeights.FourBones || o.SkinWeights == SkinWeights.Unlimited))
            QualitySettings.skinWeights = SkinWeights.TwoBones;
        else
            QualitySettings.skinWeights = o.SkinWeights;
        // Realtime reflection probes re-render the scene into cubemaps; baked probes keep working.
        QualitySettings.realtimeReflectionProbes = false;
        QualitySettings.particleRaycastBudget = Mathf.Min(o.ParticleRaycastBudget, ParticleRaycastBudget);

        Log.Info(Describe(asset, o));
    }

    /// <summary>Sets the render scale, capped at the profile's ceiling. Re-creates render targets: call rarely.</summary>
    public static void SetRenderScale(float scale)
    {
        if (!Applied)
            return;

        float s = Mathf.Min(scale, s_scaleCeiling);
        if (Mathf.Abs(s_asset!.renderScale - s) > 0.001f)
            s_asset.renderScale = s;
    }

    public static void Restore()
    {
        if (s_asset == null)
            return;

        var a = s_asset;
        var o = s_orig;
        s_asset = null;
        s_scaleCeiling = 1f;

        if (a != null)
        {
            a.renderScale = o.RenderScale;
            a.msaaSampleCount = o.Msaa;
            a.supportsHDR = o.Hdr;
            a.maxAdditionalLightsCount = o.LightsPerObject;
            RestoreShadows(a, o);
        }

        QualitySettings.globalTextureMipmapLimit = o.TextureMipLimit;
        QualitySettings.anisotropicFiltering = o.Anisotropic;
        QualitySettings.skinWeights = o.SkinWeights;
        QualitySettings.realtimeReflectionProbes = o.RealtimeReflectionProbes;
        QualitySettings.particleRaycastBudget = o.ParticleRaycastBudget;
        Log.Info("Restored the game's graphics settings.");
    }

    private static Original Capture(UniversalRenderPipelineAsset a) => new()
    {
        RenderScale = a.renderScale,
        Msaa = a.msaaSampleCount,
        Hdr = a.supportsHDR,
        MainShadows = a.supportsMainLightShadows,
        AdditionalShadows = a.supportsAdditionalLightShadows,
        SoftShadows = a.supportsSoftShadows,
        ShadowDistance = a.shadowDistance,
        ShadowCascades = a.shadowCascadeCount,
        ShadowmapResolution = a.mainLightShadowmapResolution,
        LightsPerObject = a.maxAdditionalLightsCount,
        TextureMipLimit = QualitySettings.globalTextureMipmapLimit,
        Anisotropic = QualitySettings.anisotropicFiltering,
        SkinWeights = QualitySettings.skinWeights,
        RealtimeReflectionProbes = QualitySettings.realtimeReflectionProbes,
        ParticleRaycastBudget = QualitySettings.particleRaycastBudget,
    };

    private static void RestoreShadows(UniversalRenderPipelineAsset a, in Original o)
    {
        a.supportsMainLightShadows = o.MainShadows;
        a.supportsAdditionalLightShadows = o.AdditionalShadows;
        a.supportsSoftShadows = o.SoftShadows;
        a.shadowDistance = o.ShadowDistance;
        a.shadowCascadeCount = Mathf.Clamp(o.ShadowCascades, 1, 4);
        a.mainLightShadowmapResolution = o.ShadowmapResolution;
    }

    private static string Describe(UniversalRenderPipelineAsset a, in Original o)
    {
        var sb = new StringBuilder(256);
        sb.Append("Applied ").Append(Settings.Profile.Value).Append(" (game -> now): ");
        sb.Append("render scale ").Append(o.RenderScale.ToString("0.00", CultureInfo.InvariantCulture)).Append(" -> ").Append(a.renderScale.ToString("0.00", CultureInfo.InvariantCulture));
        sb.Append(", MSAA ").Append(o.Msaa).Append(" -> ").Append(a.msaaSampleCount);
        sb.Append(", HDR ").Append(o.Hdr).Append(" -> ").Append(a.supportsHDR);
        sb.Append(", sun shadows ").Append(o.MainShadows).Append(" -> ").Append(a.supportsMainLightShadows);
        sb.Append(" (").Append(o.ShadowDistance.ToString("0", CultureInfo.InvariantCulture)).Append(" m -> ").Append(a.shadowDistance.ToString("0", CultureInfo.InvariantCulture)).Append(" m)");
        sb.Append(", lights per object ").Append(o.LightsPerObject).Append(" -> ").Append(a.maxAdditionalLightsCount);
        sb.Append(", texture mip limit ").Append(o.TextureMipLimit).Append(" -> ").Append(QualitySettings.globalTextureMipmapLimit);
        sb.Append(", skin weights ").Append(o.SkinWeights).Append(" -> ").Append(QualitySettings.skinWeights);
        sb.Append(", realtime reflection probes ").Append(o.RealtimeReflectionProbes).Append(" -> false");
        return sb.ToString();
    }
}
