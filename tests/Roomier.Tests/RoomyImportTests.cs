using Roomier.Core;

namespace Roomier.Tests;

public sealed class RoomyImportTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "RoomierTests", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [Fact]
    public void SettingsAreCopiedOnceAndTheOldOnesStay()
    {
        string old = Path.Combine(_dir, "old"), now = Path.Combine(_dir, "new");
        Assert.False(RoomyImport.Run(old, now));
        Assert.False(Directory.Exists(now));

        Directory.CreateDirectory(Path.Combine(old, "history"));
        File.WriteAllText(Path.Combine(old, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(old, "history", "C_1.json.gz"), "x");
        File.WriteAllText(Path.Combine(old, "crash.log"), "x");
        Assert.True(RoomyImport.Run(old, now));
        Assert.True(File.Exists(Path.Combine(now, "settings.json")) && File.Exists(Path.Combine(now, "history", "C_1.json.gz")));
        Assert.False(File.Exists(Path.Combine(now, "crash.log")));
        Assert.True(File.Exists(Path.Combine(old, "settings.json")));

        File.WriteAllText(Path.Combine(old, "settings.json"), "changed");
        Assert.False(RoomyImport.Run(old, now));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(now, "settings.json")));
    }
}
