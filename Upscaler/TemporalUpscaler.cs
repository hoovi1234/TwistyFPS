using System;
using System.IO;
using TwistyFPS.Config;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TwistyFPS.Upscaler;

/// <summary>
/// Runs the temporal upscaler: loads the helper, hooks the compositor, enqueues <see cref="UpscalerPass"/> on the
/// headset camera, and watches the helper's counters. The render scale only drops to the quality's scale
/// (<see cref="InputScale"/>) and the camera only jitters while frames are confirmed upscaled, so if anything
/// goes wrong the game keeps its normal picture. Main thread; ticked by <c>FpsOptimizer</c>.
/// The input scale is a fraction of the preset's own (<see cref="InputScale"/>), so turning the upscaler on always
/// draws fewer pixels than the preset alone; the rebuilt picture has the game's own unmodded size.
/// </summary>
/// <remarks>
/// Crash guard: the helper runs inside the VR runtime's submit call, so a runtime that rejects what it submits can
/// take the whole game down (xrizer panicked on a linear colour space in 1.1.0). Before turning the helper on, a
/// marker file is written; it is removed after <see cref="StableSeconds"/> of upscaling or on a clean exit. If the
/// next start finds it, the upscaler stays off until the player presses Retry, so a crash can't repeat every launch.
/// </remarks>
internal sealed class TemporalUpscaler
{
    public enum Phase
    {
        /// <summary>Switched off, or no headset.</summary>
        Off,
        NotInstalled,
        Installing,
        /// <summary>Loading, hooking or the helper failed; see <see cref="Detail"/>.</summary>
        Error,
        /// <summary>Hooked, waiting for the first upscaled frames.</summary>
        Starting,
        Running,
        /// <summary>Hooked, but the helper passes frames through; see <see cref="Detail"/>.</summary>
        PassingThrough,
    }

    private const float PollInterval = 0.5f;
    private const float StallSeconds = 2f;
    private const float StableSeconds = 20f;
    private const float MinInputScale = 0.4f;

    private readonly int[] _stats = new int[23];
    private int _loggedMotion = -1;
    private int _loggedJitter = -1;
    private UpscalerPass? _pass;
    private Camera? _camera;
    private bool _initDone;
    private bool _hooked;
    private bool _subscribed;
    private string? _error;
    private RenderTexture? _probe;
    private float _poll;
    private float _sinceProgress;
    private int _lastUpscaled = -1;
    private int _lastPassed;
    private UpscaleQuality _quality;
    private bool _running;
    private bool _guardChecked;
    private bool _guardArmed;
    private float _stableFor;

    private static string GuardPath => Path.Combine(Helper.Folder, "upscaler-starting.txt");

    public Phase Current { get; private set; } = Phase.Off;
    public string Detail { get; private set; } = "";

    /// <summary>Raised when <see cref="Upscaling"/> changes, so the preset is re-applied.</summary>
    public event Action? ScaleChanged;

    /// <summary>True while frames are confirmed upscaled: render at <see cref="InputScale"/>, adaptive resolution paused.</summary>
    public bool Upscaling => _running;

    /// <summary>
    /// The render scale while upscaling: the quality's fraction of the scale the preset alone would use, so the
    /// upscaler never draws more pixels than the preset (1.1.2 replaced the preset's scale, which on Performance or
    /// Potato drew as many pixels or more and only added the upscaler's cost).
    /// </summary>
    public static float InputScale(float presetScale, UpscaleQuality q) => Mathf.Max(MinInputScale, presetScale * QualityScale(q));

    public int InputWidth => _stats[4];
    public int InputHeight => _stats[5];
    public int OutputWidth => _stats[6];
    public int OutputHeight => _stats[7];
    public int FramesUpscaled => _stats[1];

    /// <summary>
    /// What the helper has worked out from the frames (it compares how well each direction lines the history up with
    /// the new frame): how to follow the game's motion vectors, and whether the jitter's vertical direction is the
    /// reverse of what TwistyFPS reports. Empty until enough has moved.
    /// </summary>
    public string Directions => _stats[14] == 0 && _stats[15] == 0 ? ""
        : "Motion vectors: " + MotionWords(_stats[12]) + (_stats[14] == 0 ? " (nothing has moved yet)" : "")
          + ". Jitter: " + (_stats[13] != 0 ? "vertically reversed" : "as reported") + ".";

    private static string MotionWords(int h) => h switch
    {
        1 => "vertically reversed",
        2 => "horizontally reversed",
        3 => "reversed",
        4 => "ignored (they don't match the picture)",
        _ => "as reported",
    };

    public static float QualityScale(UpscaleQuality q) => q switch
    {
        UpscaleQuality.Quality => 0.77f,
        UpscaleQuality.Performance => 0.58f,
        UpscaleQuality.UltraPerformance => 0.5f,
        _ => 0.67f,
    };

    /// <summary>Clears a sticky error so the next tick tries again (the menu's Retry).</summary>
    public void Retry()
    {
        _error = null;
        _lastUpscaled = -1;
        _guardChecked = true; // the player chose to try again this session
        DeleteGuard();
    }

    public void Tick(float dt)
    {
        bool want = Settings.Enabled.Value && Settings.UpscalerEnabled.Value && XrActive();
        if (s_freshInstall)
        {
            s_freshInstall = false;
            Retry();
        }

        if (HelperInstaller.Busy)
        {
            Stop();
            Set(Phase.Installing, "");
            return;
        }
        if (Helper.Installed && !Helper.Loaded && !Helper.Outdated)
        {
            string? why = Helper.Load();
            if (why != null && !Helper.Outdated && _error == null)
                _error = why;
        }
        if (!Helper.Installed || Helper.Outdated)
        {
            Stop();
            string detail = HelperInstaller.Current == HelperInstaller.State.Failed ? HelperInstaller.Error ?? ""
                : Helper.Outdated ? "The installed helper is out of date; Install updates it." : "";
            Set(Phase.NotInstalled, detail);
            return;
        }
        if (!want)
        {
            Stop();
            Set(Phase.Off, "");
            return;
        }
        if (_error != null)
        {
            Stop();
            Set(Phase.Error, _error);
            return;
        }
        if (!Start())
            return;

        _pass!.Sharpness = Settings.UpscalerSharpness.Value;
        if (_quality != Settings.UpscalerQuality.Value)
        {
            _quality = Settings.UpscalerQuality.Value;
            _pass.ResetHistory = true;
        }

        _poll -= dt;
        _sinceProgress += dt;
        if (_poll > 0f)
            return;
        _poll = PollInterval;

        Helper.Stats(_stats);
        int upscaled = _stats[1] - _lastUpscaled, passed = _stats[2] - _lastPassed;
        bool firstPoll = _lastUpscaled < 0;
        _lastUpscaled = _stats[1];
        _lastPassed = _stats[2];
        if (firstPoll)
            return;
        if (upscaled > 0)
            _sinceProgress = 0f;
        LogDirections();

        // Healthy: frames keep being upscaled, and nearly all of this window's were. Jitter is only invisible in an
        // upscaled frame: a passed-through one shows it raw, and with one eye upscaled and the other passed through
        // (1.1.2 counted that as running) the picture shakes. A few passed frames are normal around a size change.
        bool running = _sinceProgress < StallSeconds && upscaled > 0 && passed * 10 <= upscaled;
        _stableFor = running ? _stableFor + PollInterval : 0f;
        if (_guardArmed && _stableFor >= StableSeconds)
        {
            DeleteGuard();
            Log.Info("Upscaler stable; crash guard cleared.");
        }
        if (running)
            Set(Phase.Running, "");
        else if (_stats[1] == 0 && _sinceProgress < StallSeconds * 2f)
            Set(Phase.Starting, "");
        else if (_stats[3] == 11)
            Set(Phase.PassingThrough, "Not upscaling: there isn't enough free video memory (" + _stats[10] + " MB free, about "
                + _stats[11] + " MB needed). Closing other programs that use the graphics card (browser, Discord, streaming) frees some. It checks again every few seconds.");
        else
            Set(Phase.PassingThrough, "The helper is passing frames through: " + Helper.Reason(_stats[3])
                + " (eye texture format " + _stats[8] + ", " + _stats[9] + " slice(s)).");
        SetRunning(running);
    }

    /// <summary>Logs the helper's direction findings when they change: they tell how the game really reports them.</summary>
    private void LogDirections()
    {
        int motion = _stats[14] > 0 ? _stats[12] : -1, jitter = _stats[15] > 0 ? _stats[13] : -1;
        if (motion == _loggedMotion && jitter == _loggedJitter)
            return;
        _loggedMotion = motion;
        _loggedJitter = jitter;
        Log.Info("Upscaler directions: " + Directions + " (scores x10000: motion " + _stats[16] + " / " + _stats[17] + " / "
            + _stats[18] + " / " + _stats[19] + " / " + _stats[20] + ", jitter " + _stats[21] + " / " + _stats[22] + ")");
    }

    /// <summary>Loads, initializes and hooks as needed, then turns the helper on. False on failure (sticky error).</summary>
    private bool Start()
    {
        if (!Helper.Loaded)
        {
            string? why = Helper.Load();
            if (why != null)
                return Fail(why);
        }

        if (!_initDone)
        {
            _probe ??= new RenderTexture(4, 4, 0) { name = "TwistyFPS device probe", hideFlags = HideFlags.HideAndDontSave };
            if (!_probe.IsCreated())
                _probe.Create();
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                return Fail("The upscaler needs Direct3D 11; the game is running on " + SystemInfo.graphicsDeviceType + ".");
            if (Helper.Init(_probe.GetNativeTexturePtr()) != 0)
                return Fail(Helper.Status());
            _initDone = true;
        }

        if (!_hooked)
        {
            if (Helper.Hook() != 0)
                return Fail(Helper.Status());
            _hooked = true;
        }

        _camera = MainCamera();
        if (_camera == null)
            return false;

        if (!_guardChecked)
        {
            _guardChecked = true;
            if (File.Exists(GuardPath))
                return Fail("The game closed unexpectedly the last time the upscaler started, so it stays off. Press Retry to try again (BepInEx/LogOutput.log and your VR runtime's log may say why).");
        }
        if (!_guardArmed && !_running)
            ArmGuard();
        Jitter.Target = _camera;

        if (_pass == null)
        {
            _pass = new UpscalerPass { EventFunc = Helper.EventFunc, ResetHistory = true };
            _quality = Settings.UpscalerQuality.Value;
        }
        if (!_subscribed)
        {
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            _subscribed = true;
            Set(Phase.Starting, "");
            _sinceProgress = 0f;
            _lastUpscaled = -1;
            _pass.ResetHistory = true;
        }
        Helper.SetEnabled(true);
        return true;
    }

    private void ArmGuard()
    {
        try
        {
            Directory.CreateDirectory(Helper.Folder);
            File.WriteAllText(GuardPath, "TwistyFPS writes this file while the upscaler starts and removes it once it runs stably or the game exits cleanly. If it is here at launch, the last start crashed.\n");
            _guardArmed = true;
            // Closing the game normally isn't a crash, even when plugin objects aren't destroyed on the way out.
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
            _stableFor = 0f;
        }
        catch (Exception ex)
        {
            Log.Once("upscaler.guard.write", ex);
        }
    }

    private static bool s_freshInstall;

    private static void OnQuitting()
    {
        try
        {
            if (File.Exists(GuardPath))
                File.Delete(GuardPath);
        }
        catch (Exception)
        {
            // Quitting: nothing left to report to.
        }
    }

    /// <summary>Removes the crash marker and any sticky error: a freshly installed helper gets a fresh start.</summary>
    public static void ClearCrashGuard()
    {
        s_freshInstall = true;
        try
        {
            if (File.Exists(GuardPath))
                File.Delete(GuardPath);
        }
        catch (Exception ex)
        {
            Log.Once("upscaler.guard.clear", ex);
        }
    }

    private void DeleteGuard()
    {
        _guardArmed = false;
        try
        {
            if (File.Exists(GuardPath))
                File.Delete(GuardPath);
        }
        catch (Exception ex)
        {
            Log.Once("upscaler.guard.delete", ex);
        }
    }

    private bool Fail(string why)
    {
        _error = string.IsNullOrEmpty(why) ? "The helper failed without saying why." : why;
        Stop();
        Set(Phase.Error, _error);
        return false;
    }

    /// <summary>Back to the normal picture: no pass, no jitter, helper passing through.</summary>
    private void Stop()
    {
        if (_subscribed)
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            _subscribed = false;
        }
        if (Helper.Loaded)
            Helper.SetEnabled(false);
        SetRunning(false);
    }

    private void SetRunning(bool running)
    {
        Jitter.Active = running;
        if (!running)
            Jitter.Clear();
        if (running == _running)
            return;
        _running = running;
        if (_pass != null)
            _pass.ResetHistory = true;
        Log.Info(running ? "Upscaler running." : "Upscaler stopped; normal rendering.");
        ScaleChanged?.Invoke();
    }

    private void Set(Phase phase, string detail)
    {
        if (phase == Current && detail == Detail)
            return;
        Current = phase;
        Detail = detail;
        if (phase is Phase.Error or Phase.PassingThrough)
            Log.Warn("Upscaler: " + detail);
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera camera)
    {
        try
        {
            if (camera != _camera || _pass == null)
                return;
            camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(_pass);
        }
        catch (Exception ex)
        {
            Log.Once("upscaler.enqueue", ex);
        }
    }

    private static Camera? MainCamera()
    {
        var tagger = GorillaTagger.Instance;
        return tagger != null && tagger.mainCamera != null ? tagger.mainCamera.GetComponent<Camera>() : null;
    }

    private static bool XrActive()
    {
        var tagger = GorillaTagger.Instance;
        return tagger != null && tagger.xrSubsystemIsActive;
    }

    /// <summary>Unhooks and frees what this owns (plugin teardown).</summary>
    public void Shutdown()
    {
        Stop();
        DeleteGuard(); // a clean exit is not a crash
        if (_hooked)
            Helper.Unhook();
        _hooked = false;
        _pass?.Release();
        _pass = null;
        if (_probe != null)
        {
            _probe.Release();
            UnityEngine.Object.Destroy(_probe);
            _probe = null;
        }
    }
}
