using System;
using System.Collections;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TwistyFPS.Upscaler;

/// <summary>
/// Downloads the helper this TwistyFPS was built with from its GitHub release and checks it against a fixed SHA-256
/// before putting it in <see cref="Helper.DllPath"/>. Only the file is requested; nothing about the player or the game
/// is sent. Runs only when the player presses Install. Update <see cref="Url"/> and <see cref="Sha256"/> together.
/// </summary>
internal static class HelperInstaller
{
    private const string Url = "https://github.com/hoovi1234/TwistyFPS/releases/download/v1.1.4/TwistyUpscaler.dll";
    private const string Sha256 = "1203c56a3eaa3443955a2fc175b5c902f8b9b070fe38052dd957d0a67c91b78e";
    internal const string SizeText = "27 KB";

    internal enum State { Idle, Downloading, Verifying, Done, Failed }

    internal static State Current { get; private set; } = State.Idle;
    internal static string? Error { get; private set; }
    internal static bool Busy => Current is State.Downloading or State.Verifying;

    /// <summary>Starts the download on <paramref name="host"/> unless one is running.</summary>
    internal static void Begin(MonoBehaviour host)
    {
        if (Busy)
            return;
        Current = State.Downloading;
        Error = null;
        host.StartCoroutine(Run());
    }

    private static IEnumerator Run()
    {
        string part = Helper.DllPath + ".download";
        try
        {
            Directory.CreateDirectory(Helper.Folder);
        }
        catch (Exception ex)
        {
            Fail("cannot create " + Helper.Folder + ": " + ex.Message);
            yield break;
        }

        Log.Info("Downloading the upscaler helper from " + Url);
        using (var req = new UnityWebRequest(Url, UnityWebRequest.kHttpVerbGET))
        {
            req.downloadHandler = new DownloadHandlerFile(part) { removeFileOnAbort = true };
            req.timeout = 120;
            UnityWebRequestAsyncOperation op = req.SendWebRequest();
            while (!op.isDone)
                yield return null;
            if (req.result != UnityWebRequest.Result.Success)
            {
                Fail("download failed: " + req.error);
                yield break;
            }
        }

        Current = State.Verifying;
        Task check = Task.Run(() => VerifyAndMove(part, Helper.DllPath));
        while (!check.IsCompleted)
            yield return null;
        if (check.IsFaulted)
        {
            Fail(check.Exception?.GetBaseException().Message ?? "verification failed");
            yield break;
        }

        Current = State.Done;
        Helper.Recheck();
        TemporalUpscaler.ClearCrashGuard(); // a new helper gets a fresh start
        Log.Info("Upscaler helper installed at " + Helper.DllPath);
    }

    /// <summary>Background thread: checks the SHA-256, then replaces <paramref name="target"/>.</summary>
    private static void VerifyAndMove(string part, string target)
    {
        try
        {
            string hex;
            using (FileStream fs = File.OpenRead(part))
            using (var sha = SHA256.Create())
                hex = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
            if (!string.Equals(hex, Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("the download's checksum doesn't match (got " + hex + ")");
            if (File.Exists(target))
                File.Delete(target);
            File.Move(part, target);
        }
        finally
        {
            if (File.Exists(part))
                File.Delete(part);
        }
    }

    private static void Fail(string why)
    {
        Error = why;
        Current = State.Failed;
        Log.Warn("Upscaler helper install failed: " + why);
    }
}
