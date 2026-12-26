using System.IO.Enumeration;

namespace Roomier.Core;

/// <param name="Project">Null for a shared cache, otherwise the project folder it belongs to.</param>
/// <param name="IsModels">Big downloads somebody picked by hand, rather than files a tool fetches again by itself.</param>
public sealed record DevItem(string Name, string Path, long Size, string? Project = null, DateTime? Touched = null, bool IsModels = false);

/// <summary>Space taken by developer tools: shared download caches, and files a build makes again.</summary>
public static class DevCaches
{
    static string Home(params string[] parts) => Path.Combine([Env.UserProfile, .. parts]);

    static IEnumerable<(string Name, string Path, bool Models)> Shared() =>
    [
        ("Unity", Env.L("Unity", "cache"), false), ("Unity", Home("AppData", "LocalLow", "Unity", "Caches"), false),
        ("Unreal Engine", Env.L("UnrealEngine", "Common", "DerivedDataCache"), false),
        ("uv", Env.L("uv", "cache"), false), ("pip", Env.L("pip", "Cache"), false),
        ("conda", Home("Miniconda3", "pkgs"), false), ("conda", Home("Anaconda3", "pkgs"), false),
        ("npm", Env.L("npm-cache", "_cacache"), false), ("pnpm", Env.L("pnpm", "store"), false), ("Yarn", Env.L("Yarn", "Cache"), false),
        ("Playwright", Env.L("ms-playwright"), false), ("NuGet", Home(".nuget", "packages"), false),
        ("Gradle", Home(".gradle", "caches"), false), ("Maven", Home(".m2", "repository"), false),
        ("Cargo", Home(".cargo", "registry"), false), ("Go", Env.L("go-build"), false),
        ("Ollama", Home(".ollama", "models"), true), ("Hugging Face", Home(".cache", "huggingface"), true), ("PyTorch", Home(".cache", "torch"), true),
    ];

    public static List<DevItem> FindShared(CancellationToken ct = default) => Shared()
        .Select(s => { ct.ThrowIfCancellationRequested(); return new DevItem(s.Name, s.Path, FileOps.Measure(s.Path, null, ct).Bytes, IsModels: s.Models); })
        .Where(i => i.Size > 0).OrderByDescending(i => i.Size).ToList();

    /// <summary>The folders a build recreates, if the folder is a project. Each needs the project file that proves it.</summary>
    public static IEnumerable<string> BuildFolders(string dir)
    {
        bool File_(string pattern) { try { return Directory.EnumerateFiles(dir, pattern).Any(); } catch { return false; } }
        bool Has(string name) => Directory.Exists(Path.Combine(dir, name));
        IEnumerable<string> names = [];
        if (File_("package.json")) names = names.Append("node_modules");
        if (File_("*.csproj") || File_("*.fsproj") || File_("*.vbproj")) names = names.Append("bin").Append("obj");
        if (Has("Assets") && Has("ProjectSettings")) names = names.Append("Library").Append("Temp");
        if (File_("*.uproject")) names = names.Append("Intermediate").Append("DerivedDataCache");
        if (File_("Cargo.toml")) names = names.Append("target");
        return names.Distinct().Where(Has).Select(n => Path.Combine(dir, n));
    }

    public static List<DevItem> FindProjects(string root, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var found = new List<DevItem>();
        if (SafeFs.TrustedPath(root) is not { } real) return found;
        var todo = new Stack<string>([real]);
        while (todo.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = todo.Pop();
            var built = BuildFolders(dir).ToList();
            foreach (var b in built)
            {
                progress?.Report(b);
                var size = FileOps.Measure(b, null, ct).Bytes;
                if (size >= 1024 * 1024) found.Add(new(Path.GetFileName(b), b, size, dir, LastWork(dir, built)));
            }
            try
            {
                foreach (var sub in new FileSystemEnumerable<string>(dir, (ref FileSystemEntry e) => e.ToFullPath(),
                             new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System })
                         { ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory })
                    if (!built.Contains(sub) && Path.GetFileName(sub) is not ("node_modules" or ".git" or "AppData" or "Windows")) todo.Push(sub);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderByDescending(i => i.Size).ToList();
    }

    /// <summary>The project is being worked on: Unity keeps a lock file while it's open, others hold files in the folder.</summary>
    public static bool IsOpen(string project, string buildFolder)
    {
        if (File.Exists(Path.Combine(project, "Temp", "UnityLockfile"))) return true;
        try { return FileLocks.WhoUses(buildFolder).Count > 0; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { return true; }
    }

    /// <summary>When somebody last changed the project, going by its own files and folders and not by what builds write.</summary>
    static DateTime LastWork(string project, List<string> built)
    {
        try { return new DirectoryInfo(project).EnumerateFileSystemInfos().Where(i => !built.Contains(i.FullName)).Max(i => (DateTime?)i.LastWriteTime) ?? Directory.GetLastWriteTime(project); }
        catch { return DateTime.Now; }
    }
}
