using HarmonyLib;
using TwistyFPS.Config;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace TwistyFPS.Upscaler;

/// <summary>
/// Moves the headset camera by a different sub-pixel amount each frame (a 16-step Halton sequence), so successive
/// low-resolution frames sample different points and the helper can rebuild detail from them.
/// </summary>
/// <remarks>
/// URP multiplies every projection by the matrix <c>TemporalAA.CalculateJitterMatrix</c> returns (identity unless
/// URP's own TAA runs, whose shaders this game's build doesn't include). In single-pass VR it applies the jitter
/// before the render-into-texture Y flip (<c>XRBuiltinShaderConstants.UpdateBuiltinShaderConstants</c>), so the
/// vertical direction in the texture depends on that flip; <see cref="TextureY"/> accounts for it. Motion vectors
/// are unaffected: URP renders them with the unjittered matrices.
/// Only the jitter is changed, only for the camera <see cref="Target"/>, only while <see cref="Active"/>.
/// </remarks>
[HarmonyPatch(typeof(TemporalAA), nameof(TemporalAA.CalculateJitterMatrix))]
internal static class Jitter
{
    private const int Phases = 16;

    public static bool Active;
    public static Camera? Target;

    /// <summary>This frame's sample offset in texture space (input pixels), as the helper expects it.</summary>
    public static float TextureX;
    public static float TextureY;

    public static void Clear()
    {
        Active = false;
        TextureX = TextureY = 0f;
    }

    [HarmonyPostfix]
    private static void Postfix(UniversalCameraData cameraData, ref Matrix4x4 __result)
    {
        if (!Active || Target == null || cameraData.camera != Target || !cameraData.xr.enabled)
            return;

        int index = Time.frameCount % Phases + 1;
        float jx = Halton(index, 2) - 0.5f;
        float jy = Halton(index, 3) - 0.5f;
        RenderTextureDescriptor desc = cameraData.cameraTargetDescriptor;
        if (desc.width <= 0 || desc.height <= 0)
            return;
        __result = Matrix4x4.Translate(new Vector3(jx * 2f / desc.width, jy * 2f / desc.height, 0f));

        // Texel (i, j) now holds the scene at (i + 0.5 - TextureX, j + 0.5 - TextureY). A jitter applied after the
        // projection moves the picture down the texture by -jy rows on D3D; a Y flip after it reverses that.
        bool flippedAfterJitter = cameraData.xr.singlePassEnabled && cameraData.IsCameraProjectionMatrixFlipped();
        if (Settings.UpscalerFlipJitterY.Value)
            flippedAfterJitter = !flippedAfterJitter;
        TextureX = jx;
        TextureY = flippedAfterJitter ? jy : -jy;
    }

    private static float Halton(int index, int radix)
    {
        float result = 0f;
        float fraction = 1f / radix;
        while (index > 0)
        {
            result += index % radix * fraction;
            index /= radix;
            fraction /= radix;
        }
        return result;
    }
}
