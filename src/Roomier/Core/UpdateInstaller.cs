using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Roomier.Core;

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Replaces the running Roomier.exe with a newer release. The old file stays in place until the new one was downloaded in
/// full, matched GitHub's checksum and proved that it starts. Windows lets a running program be renamed, so no helper is needed.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Starts the whole app with made-up data and an invisible window, then exits with 0.</summary>
    public const string SelfTest = "--self-test";
    /// <summary>Followed by the id of the old process, to wait for.</summary>
    public const string AfterUpdate = "--after-update";

    static string New(string exe) => Path.Combine(Path.GetDirectoryName(exe)!, Path.GetFileNameWithoutExtension(exe) + ".update.exe");
    static string Old(string exe) => exe + ".old";

    /// <summary>This process's .exe, if it's the kind a release can replace: a single file and not a developer's build folder.</summary>
    public static string? ReplaceableExe()
    {
#pragma warning disable IL3000 // empty in a single-file app, which is the question here
        return typeof(UpdateInstaller).Assembly.Location.Length == 0 && Environment.ProcessPath is { } exe && File.Exists(exe) ? exe : null;
#pragma warning restore IL3000
    }

    public static async Task InstallAsync(Release release, string exe, HttpClient http, IProgress<double>? progress = null,
        Func<string, Task<bool>>? starts = null, CancellationToken ct = default)
    {
        var file = New(exe);
        try
        {
            await DownloadAsync(release, file, http, progress, ct);
            var info = FileVersionInfo.GetVersionInfo(file);
            if (info.ProductName?.Trim() != "Roomier" || info.FileMajorPart != release.Version.Major || info.FileMinorPart != release.Version.Minor || info.FileBuildPart != release.Version.Build)
                throw new UpdateException("The downloaded file isn't the expected version.");
            if (!await (starts ?? StartsAsync)(file)) throw new UpdateException("The new version didn't start.");
            Swap(exe, file);
        }
        finally { TryDelete(file); }
    }

    internal static async Task DownloadAsync(Release release, string file, HttpClient http, IProgress<double>? progress, CancellationToken ct)
    {
        if (release.Url is null || release.Sha256 is null) throw new UpdateException("This release can't be installed from here.");
        using var answer = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        answer.EnsureSuccessStatusCode();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        await using (var from = await answer.Content.ReadAsStreamAsync(ct))
        await using (var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            while (true)
            {
                // The client's own timeout only covers the start of an answer. A stalled connection shouldn't wait forever.
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(TimeSpan.FromSeconds(30));
                int n;
                try { n = await from.ReadAsync(buffer, stall.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("The download stalled."); }
                if (n == 0) break;
                if ((done += n) > release.Size) throw new UpdateException("The download is bigger than announced.");
                sha.AppendData(buffer, 0, n);
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                progress?.Report((double)done / release.Size);
            }
        }
        if (done != release.Size) throw new UpdateException("The download is incomplete.");
        if (Convert.ToHexStringLower(sha.GetHashAndReset()) != release.Sha256) throw new UpdateException("The checksum doesn't match.");
    }

    static async Task<bool> StartsAsync(string file)
    {
        using var p = Process.Start(new ProcessStartInfo(file, SelfTest) { UseShellExecute = false });
        if (p is null) return false;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90)); // unpacking the first time, with a virus scan
        try { await p.WaitForExitAsync(limit.Token); return p.ExitCode == 0; }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            await p.WaitForExitAsync(CancellationToken.None);
            return false;
        }
    }

    internal static void Swap(string exe, string file)
    {
        var old = Old(exe);
        File.Delete(old);
        File.Move(exe, old);
        try { File.Move(file, exe); }
        catch { File.Move(old, exe); throw; }
    }

    /// <summary>Starts the new version. It waits for this process to end before it opens.</summary>
    public static void Restart(string exe) =>
        Process.Start(new ProcessStartInfo(exe, $"{AfterUpdate} {Environment.ProcessId}") { UseShellExecute = false })?.Dispose();

    /// <summary>On the first start after an update: lets the old version finish, so it isn't taken for a second Roomier.</summary>
    public static async Task WaitForOldAsync(string? processId)
    {
        if (!int.TryParse(processId, out var id)) return;
        try
        {
            using var old = Process.GetProcessById(id);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await old.WaitForExitAsync(limit.Token);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Removes the previous version. Runs at every start, in case it was still in use the last time.</summary>
    public static void CleanUp(string? exe)
    {
        if (exe is null) return;
        TryDelete(Old(exe));
        TryDelete(New(exe));
    }

    /// <summary>Windows' list of installed apps should show the new version. Only for the copy the installer put there.</summary>
    public static void UpdateInstalledVersion(string exe, Version version)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in root?.GetSubKeyNames() ?? [])
            {
                using var key = root!.OpenSubKey(name);
                if (key?.GetValue("InstallLocation") is not string folder || folder.Length == 0 || key.GetValue("Publisher") as string is not ("Ferily" or "GrazySmash") ||
                    !string.Equals(folder.TrimEnd('\\'), Path.GetDirectoryName(exe), StringComparison.OrdinalIgnoreCase)) continue;
                using var write = root.OpenSubKey(name, writable: true);
                write?.SetValue("DisplayVersion", version.ToString(3));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
