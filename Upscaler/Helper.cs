using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;

namespace TwistyFPS.Upscaler;

/// <summary>
/// Loads the native helper (<c>BepInEx/TwistyFPS/TwistyUpscaler.dll</c>, see <c>Native/upscaler.c</c>) and wraps its
/// exports. It lives outside <c>plugins</c> so BepInEx doesn't try to read it as a managed plugin.
/// </summary>
internal static class Helper
{
    /// <summary>The helper API this build speaks (<c>TU_ApiVersion</c>).</summary>
    public const int ApiVersion = 2;

    public static string Folder => Path.Combine(Paths.BepInExRootPath, Constants.Name);
    public static string DllPath => Path.Combine(Folder, "TwistyUpscaler.dll");
    /// <summary>Whether the helper file is there; checked on disk at most every 2 s (it's read every frame).</summary>
    public static bool Installed
    {
        get
        {
            if (s_installed || Loaded)
                return true;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now >= s_nextCheck)
            {
                s_nextCheck = now + 2f;
                s_installed = File.Exists(DllPath);
            }
            return s_installed;
        }
    }

    /// <summary>Forces the next <see cref="Installed"/> to look at the disk (after an install).</summary>
    public static void Recheck()
    {
        s_nextCheck = 0f;
        Outdated = false;
    }

    private static bool s_installed;
    private static float s_nextCheck;
    public static bool Loaded => s_module != IntPtr.Zero;

    /// <summary>The installed helper speaks another API version: it has to be replaced (Install updates it).</summary>
    public static bool Outdated { get; private set; }
    public static string Version { get; private set; } = "";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr PtrFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitFn(IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void VoidFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetEnabledFn(int enabled);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StatsFn([Out] int[] values, int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StatusFn(byte[] buffer, int length);

    private static IntPtr s_module;
    private static InitFn? s_init;
    private static IntFn? s_hook;
    private static VoidFn? s_unhook;
    private static SetEnabledFn? s_setEnabled;
    private static PtrFn? s_eventFunc;
    private static StatsFn? s_stats;
    private static StatusFn? s_status;
    private static readonly byte[] s_statusBuffer = new byte[1024];

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, [MarshalAs(UnmanagedType.LPStr)] string name);

    [DllImport("kernel32")]
    private static extern bool FreeLibrary(IntPtr module);

    /// <summary>Loads the helper and checks its API version. Returns null on success, else why it failed.</summary>
    public static string? Load()
    {
        if (Loaded)
            return null;
        if (!Installed)
            return "The helper isn't installed.";

        IntPtr module = LoadLibraryW(DllPath);
        if (module == IntPtr.Zero)
            return "Windows could not load " + DllPath + " (error " + Marshal.GetLastWin32Error() + ").";

        try
        {
            int api = Get<IntFn>(module, "TU_ApiVersion")();
            if (api != ApiVersion)
            {
                FreeLibrary(module);
                Outdated = true;
                return "The installed helper is out of date (API " + api + "; this TwistyFPS needs " + ApiVersion + ").";
            }
            Version = Marshal.PtrToStringAnsi(Get<PtrFn>(module, "TU_Version")()) ?? "";
            s_init = Get<InitFn>(module, "TU_Init");
            s_hook = Get<IntFn>(module, "TU_Hook");
            s_unhook = Get<VoidFn>(module, "TU_Unhook");
            s_setEnabled = Get<SetEnabledFn>(module, "TU_SetEnabled");
            s_eventFunc = Get<PtrFn>(module, "TU_GetEventFunc");
            s_stats = Get<StatsFn>(module, "TU_GetStats");
            s_status = Get<StatusFn>(module, "TU_GetStatus");
        }
        catch (Exception ex)
        {
            FreeLibrary(module);
            return "The helper is missing an export: " + ex.Message;
        }

        s_module = module;
        Log.Info("Loaded TwistyUpscaler " + Version + " from " + DllPath);
        return null;
    }

    private static T Get<T>(IntPtr module, string name) where T : Delegate
    {
        IntPtr p = GetProcAddress(module, name);
        if (p == IntPtr.Zero)
            throw new EntryPointNotFoundException(name);
        return Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    /// <summary>Compiles the shader on the game's device (found from <paramref name="anyTexture"/>). 0 = ok.</summary>
    public static int Init(IntPtr anyTexture) => s_init!(anyTexture);
    public static int Hook() => s_hook!();
    public static void Unhook() => s_unhook?.Invoke();
    public static void SetEnabled(bool enabled) => s_setEnabled?.Invoke(enabled ? 1 : 0);
    public static IntPtr EventFunc => s_eventFunc!();

    /// <summary>[0] hooked, [1] frames upscaled, [2] passed through, [3] last pass-through reason, [4..7] in/out size,
    /// [8] input DXGI format, [9] input array size, [10] free video memory at the last check (MB, -1 unknown),
    /// [11] what that check needed (MB).</summary>
    public static void Stats(int[] into) => s_stats?.Invoke(into, into.Length);

    public static string Status()
    {
        if (s_status == null)
            return "";
        int n = s_status(s_statusBuffer, s_statusBuffer.Length);
        return Encoding.ASCII.GetString(s_statusBuffer, 0, Math.Max(0, n));
    }

    /// <summary>Words for <c>TU_GetStats</c>'s pass-through reason.</summary>
    public static string Reason(int code) => code switch
    {
        0 => "upscaling",
        1 => "switched off",
        2 => "not initialized",
        3 => "the game submitted a non-D3D11 frame",
        4 => "the game submitted with unsupported flags",
        5 => "the frame is multisampled",
        6 => "the frame's bounds are unusual",
        7 => "an unsupported eye-texture format",
        8 => "creating its textures failed",
        9 => "no frame data from TwistyFPS",
        10 => "an unknown eye",
        11 => "there isn't enough free video memory",
        _ => "reason " + code,
    };
}
