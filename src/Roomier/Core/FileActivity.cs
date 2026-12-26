using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Roomier.Core;

public sealed record FileWrite(string Process, string Path, long Bytes);

/// <summary>
/// Which program writes which file, from Windows' event tracing. That needs admin rights, so a second Roomier with those
/// rights listens and sends one line per second through a pipe. It only reports: it takes no commands and changes nothing.
/// </summary>
public static class FileActivity
{
    public const string Argument = "--file-activity";
    const int MaxPerSecond = 400;

    /// <summary>Reports until cancelled. False when the admin prompt was turned down.</summary>
    public static async Task<bool> WatchAsync(Action<IReadOnlyList<FileWrite>> report, CancellationToken ct)
    {
        var name = "Roomier-" + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process? helper;
        try
        {
            helper = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = Admin.IsElevated ? "" : "runas", Arguments = $"{Argument} {name}",
            }), ct);
        }
        catch (Win32Exception) { return false; }
        if (helper is null) return false;
        using (helper)
        {
            var exited = helper.WaitForExitAsync(ct);
            if (await Task.WhenAny(pipe.WaitForConnectionAsync(ct), exited) == exited) { ct.ThrowIfCancellationRequested(); throw new IOException("The helper stopped."); }
            using var reader = new StreamReader(pipe);
            // Closing the pipe is what tells the helper to stop.
            while (await reader.ReadLineAsync(ct) is { } line)
                if (JsonSerializer.Deserialize<List<FileWrite>>(line) is { } writes) report(writes);
            throw new IOException("The helper stopped.");
        }
    }

    /// <summary>The elevated side.</summary>
    public static int RunHelper(string pipeName)
    {
        if (!Admin.IsElevated) return -1;
        // Anonymous: whoever is on the other end can't act with this process's rights.
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Anonymous);
        pipe.Connect(5000);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        using var session = new TraceEventSession("Roomier-file-activity") { StopOnDispose = true };
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.FileIOInit | KernelTraceEventParser.Keywords.DiskFileIO | KernelTraceEventParser.Keywords.Process);

        var gate = new object();
        var sums = new Dictionary<(string, string), long>();
        session.Source.Kernel.FileIOWrite += e =>
        {
            if (!IsInteresting(e.FileName) || e.ProcessID == Environment.ProcessId) return;
            var key = (e.ProcessName is { Length: > 0 } n ? n : $"PID {e.ProcessID}", e.FileName);
            lock (gate) sums[key] = sums.GetValueOrDefault(key) + e.IoSize;
        };
        using var timer = new Timer(_ =>
        {
            List<FileWrite> batch;
            lock (gate)
            {
                batch = sums.OrderByDescending(s => s.Value).Take(MaxPerSecond).Select(s => new FileWrite(s.Key.Item1, s.Key.Item2, s.Value)).ToList();
                sums.Clear();
            }
            // An empty line's worth is sent too: failing to send it is how a closed Roomier is noticed.
            try { lock (writer) writer.WriteLine(JsonSerializer.Serialize(batch)); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { session.Stop(noThrow: true); }
        }, null, 1000, 1000);
        session.Source.Process();
        return 0;
    }

    /// <summary>Not the file system's own bookkeeping ($LogFile, $Mft) or writes Windows can't name.</summary>
    internal static bool IsInteresting(string? path) =>
        path is { Length: > 3 } && path[1] == ':' && path[3] != '$' && !path.EndsWith('\\');
}
