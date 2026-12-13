using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace TwistyFPS.Upscaler;

/// <summary>
/// Enqueued on the headset camera while the upscaler runs. Asking for <see cref="ScriptableRenderPassInput.Motion"/>
/// makes URP render motion vectors; this pass copies them into a persistent texture (so the helper gets a stable
/// native pointer without a per-frame render-thread sync) and then sends the frame's inputs to the helper through
/// a plugin event. Both run on the render thread in order, before the frame's eye textures are submitted.
/// </summary>
internal sealed class UpscalerPass : ScriptableRenderPass
{
    /// <summary>Must match <c>FrameInputs</c> in <c>Native/upscaler.c</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInputs
    {
        public IntPtr MotionTex;
        public float JitterX;
        public float JitterY;
        public float Scale;
        public float Sharpness;
        public int Flags;
        public int Pad;
    }

    private sealed class PassData
    {
        public TextureHandle Motion;
        public bool HasMotion;
        public UpscalerPass Owner = null!;
    }

    private const int Slots = 8;
    private static readonly int s_slotSize = Marshal.SizeOf<FrameInputs>();

    private readonly IntPtr _ring = Marshal.AllocHGlobal(s_slotSize * Slots);
    private int _slot;
    private RenderTexture? _motionCopy;
    private IntPtr _motionCopyPtr;

    /// <summary>Set by <see cref="TemporalUpscaler"/> before rendering.</summary>
    public IntPtr EventFunc;
    public float Sharpness;
    public bool ResetHistory;

    public UpscalerPass()
    {
        renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
        ConfigureInput(ScriptableRenderPassInput.Motion);
    }

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        var resources = frameData.Get<UniversalResourceData>();
        using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass<PassData>("TwistyFPS upscaler inputs", out var data);
        data.Owner = this;
        data.Motion = resources.motionVectorColor;
        data.HasMotion = data.Motion.IsValid();
        if (data.HasMotion)
            builder.UseTexture(data.Motion, AccessFlags.Read);
        builder.AllowPassCulling(false);
        builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) => d.Owner.Execute(d, ctx));
    }

    private unsafe void Execute(PassData d, UnsafeGraphContext ctx)
    {
        CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
        bool motionOk = false;
        if (d.HasMotion)
        {
            RTHandle handle = d.Motion;
            RenderTexture? src = handle.rt;
            if (src != null && EnsureMotionCopy(src))
            {
                cmd.CopyTexture(src, _motionCopy);
                motionOk = true;
            }
        }

        var inputs = new FrameInputs
        {
            MotionTex = motionOk ? _motionCopyPtr : IntPtr.Zero,
            JitterX = Jitter.TextureX,
            JitterY = Jitter.TextureY,
            Scale = SizeRatio(),
            Sharpness = Sharpness,
            Flags = (ResetHistory ? 1 : 0) | (motionOk ? 2 : 0),
        };
        ResetHistory = false;

        IntPtr slot = _ring + s_slotSize * _slot;
        _slot = (_slot + 1) % Slots;
        *(FrameInputs*)slot = inputs;
        cmd.IssuePluginEventAndData(EventFunc, 1, slot);
    }

    /// <summary>
    /// Input size / output size for the helper: this frame's eye scale over the game's own unmodded one, so the
    /// rebuilt picture is never bigger than the game would draw without TwistyFPS (and the VR runtime never needs a
    /// bigger swapchain than it would for the unmodded game).
    /// </summary>
    private static float SizeRatio()
    {
        float ratio = EyeScale(Optimizer.GraphicsTweaks.RenderScale) / EyeScale(Optimizer.GraphicsTweaks.GameRenderScale);
        return Mathf.Clamp(ratio, 0.25f, 1f);
    }

    /// <summary>The scale the eye textures really have: URP treats a render scale within 0.05 of 1 as 1.</summary>
    private static float EyeScale(float s) => Mathf.Abs(1f - s) < 0.05f ? 1f : s;

    private bool EnsureMotionCopy(RenderTexture src)
    {
        RenderTextureDescriptor want = src.descriptor;
        if (_motionCopy != null)
        {
            RenderTextureDescriptor have = _motionCopy.descriptor;
            if (have.width == want.width && have.height == want.height && have.volumeDepth == want.volumeDepth
                && have.graphicsFormat == want.graphicsFormat && have.dimension == want.dimension)
                return _motionCopyPtr != IntPtr.Zero;
            ReleaseMotionCopy();
        }

        want.msaaSamples = 1;
        want.depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None;
        want.useDynamicScale = false;
        want.enableRandomWrite = false;
        want.autoGenerateMips = false;
        want.useMipMap = false;
        _motionCopy = new RenderTexture(want) { name = "TwistyFPS motion vectors", hideFlags = HideFlags.HideAndDontSave };
        if (!_motionCopy.Create())
        {
            ReleaseMotionCopy();
            return false;
        }
        _motionCopyPtr = _motionCopy.GetNativeTexturePtr();
        return _motionCopyPtr != IntPtr.Zero;
    }

    private void ReleaseMotionCopy()
    {
        if (_motionCopy != null)
        {
            _motionCopy.Release();
            UnityEngine.Object.Destroy(_motionCopy);
        }
        _motionCopy = null;
        _motionCopyPtr = IntPtr.Zero;
    }

    /// <summary>
    /// Releases the motion copy (the helper's view keeps its own reference). The 256-byte event ring is kept for
    /// the life of the process: a plugin event queued on the render thread may still read it.
    /// </summary>
    public void Release() => ReleaseMotionCopy();
}
