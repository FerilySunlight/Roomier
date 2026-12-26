namespace Roomier.Core;

/// <summary>
/// Roomier started as a fork of Roomy. On the first start, settings, the all-time total and scan history are copied over.
/// Roomy's own files stay as they are, so both apps can be used side by side.
/// </summary>
public static class RoomyImport
{
    public static string OldFolder => Env.L("Roomy");
    public static string NewFolder => Env.L("Roomier");

    public static bool Run(string from, string to)
    {
        try
        {
            if (Directory.Exists(to) || !Directory.Exists(from)) return false;
            Directory.CreateDirectory(to);
            foreach (var name in new[] { "settings.json", "stats.json" })
                if (File.Exists(Path.Combine(from, name))) File.Copy(Path.Combine(from, name), Path.Combine(to, name));
            var history = Path.Combine(from, "history");
            if (!Directory.Exists(history)) return true;
            Directory.CreateDirectory(Path.Combine(to, "history"));
            foreach (var f in Directory.GetFiles(history, "*.json.gz")) File.Copy(f, Path.Combine(to, "history", Path.GetFileName(f)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
