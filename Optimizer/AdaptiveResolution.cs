using TwistyFPS.Config;
using UnityEngine;

namespace TwistyFPS.Optimizer;

/// <summary>
/// Moves the render scale between <see cref="Settings.MinRenderScale"/> and the preset's scale so frames keep
/// up with the refresh rate. Decisions are made once per second; a change re-creates the eye textures (a short
/// hitch), so changes are at least <see cref="MinChangeInterval"/> seconds apart.
/// </summary>
/// <remarks>
/// With GPU timings (<see cref="FrameTimingManager"/>, if the build exposes them) the controller follows GPU
/// time directly, and so never blurs the picture when the CPU is the bottleneck. Without them it counts missed
/// frames: it steps down while more than 10% miss, and probes one step up after a quiet stretch, waiting twice
/// as long before the next probe each time a probe fails.
/// The frame budget is the game's own physics step: GorillaTagger sets <c>Time.fixedDeltaTime</c> to one
/// refresh interval of the headset. This class only reads it.
/// </remarks>
internal sealed class AdaptiveResolution
{
    private const float WindowSeconds = 1f;
    private const float MinChangeInterval = 3f;
    private const float Step = 0.05f;
    private const float MissFactor = 1.25f;
    private const float LoadingHitch = 0.25f;
    private const float StepDownMissFraction = 0.10f;
    private const float QuietMissFraction = 0.01f;
    private const float GpuHigh = 0.92f;
    private const float GpuLow = 0.70f;
    private const float FirstProbeWait = 10f;
    private const float MaxProbeWait = 120f;
    private const float ProbeConfirm = 5f;

    private readonly FrameTiming[] _timing = new FrameTiming[1];

    private float _window;
    private int _frames;
    private int _misses;
    private double _gpuSum;
    private int _gpuCount;

    private float _sinceChange = MinChangeInterval;
    private float _quiet;
    private float _probeWait = FirstProbeWait;
    private bool _probing;

    /// <summary>Average GPU frame time over the last window in ms, or -1 when the game has no GPU timings.</summary>
    public float GpuMs { get; private set; } = -1f;

    /// <summary>Share of frames in the last window that took longer than the budget allows.</summary>
    public float MissFraction { get; private set; }

    public float BudgetMs => Budget() * 1000f;

    public void Reset()
    {
        _window = 0f;
        _frames = _misses = _gpuCount = 0;
        _gpuSum = 0;
        _quiet = 0f;
        _probing = false;
        _probeWait = FirstProbeWait;
        _sinceChange = MinChangeInterval;
        GpuMs = -1f;
        MissFraction = 0f;
    }

    public void Tick(float dt)
    {
        _sinceChange += dt;

        // A loading stall says nothing about render cost: drop the window.
        if (dt > LoadingHitch)
        {
            _window = 0f;
            _frames = _misses = _gpuCount = 0;
            _gpuSum = 0;
            return;
        }

        float budget = Budget();
        _frames++;
        if (dt > budget * MissFactor)
            _misses++;
        SampleGpu();

        _window += dt;
        if (_window < WindowSeconds)
            return;

        Evaluate(budget);
        _window = 0f;
        _frames = _misses = _gpuCount = 0;
        _gpuSum = 0;
    }

    private void SampleGpu()
    {
        if (!FrameTimingManager.IsFeatureEnabled())
            return;

        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, _timing) > 0 && _timing[0].gpuFrameTime > 0)
        {
            _gpuSum += _timing[0].gpuFrameTime;
            _gpuCount++;
        }
    }

    private void Evaluate(float budget)
    {
        MissFraction = _frames > 0 ? (float)_misses / _frames : 0f;
        bool gpuKnown = _gpuCount > _frames / 2;
        GpuMs = gpuKnown ? (float)(_gpuSum / _gpuCount) : -1f;

        int direction = gpuKnown ? FromGpu(budget * 1000f) : FromMisses();
        if (direction == 0 || _sinceChange < MinChangeInterval)
            return;

        float ceiling = GraphicsTweaks.ScaleCeiling;
        float floor = Mathf.Min(Settings.MinRenderScale.Value, ceiling);
        float current = GraphicsTweaks.RenderScale;
        float next = Mathf.Clamp(Mathf.Round((current + direction * Step) * 20f) / 20f, floor, ceiling);
        if (Mathf.Abs(next - current) < 0.001f)
            return;

        GraphicsTweaks.SetRenderScale(next);
        _sinceChange = 0f;
        if (direction > 0 && !gpuKnown)
        {
            _probing = true;
            _quiet = 0f;
        }
    }

    private int FromGpu(float budgetMs)
    {
        if (GpuMs > budgetMs * GpuHigh)
            return -1;
        return GpuMs < budgetMs * GpuLow ? 1 : 0;
    }

    private int FromMisses()
    {
        if (MissFraction > StepDownMissFraction)
        {
            if (_probing)
                _probeWait = Mathf.Min(_probeWait * 2f, MaxProbeWait);
            _probing = false;
            _quiet = 0f;
            return -1;
        }

        if (MissFraction > QuietMissFraction)
        {
            _quiet = 0f;
            return 0;
        }

        _quiet += WindowSeconds;
        if (_probing)
        {
            if (_quiet >= ProbeConfirm)
            {
                _probing = false;
                _probeWait = FirstProbeWait;
            }
            return 0;
        }

        return _quiet >= _probeWait ? 1 : 0;
    }

    private static float Budget() => Mathf.Clamp(Time.fixedDeltaTime, 1f / 144f, 1f / 30f);
}
