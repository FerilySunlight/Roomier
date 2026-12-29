using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Roomier.Core;

namespace Roomier.Tests;

public sealed class UpdateInstallerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "RoomierTests", Guid.NewGuid().ToString("N"));
    readonly string _exe;
    public UpdateInstallerTests()
    {
        Directory.CreateDirectory(_dir);
        _exe = Path.Combine(_dir, "My Roomier.exe");
        File.WriteAllText(_exe, "old version");
    }
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    sealed class Answer(byte[] body, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new ByteArrayContent(body) });
    }

    const string Url = "https://github.com/FerilySunlight/Roomier/releases/download/v1.2.3/Roomier-portable.exe";
    static readonly byte[] Body = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    static Release For(byte[] b, string? sha = null, long? size = null) => new(new(1, 2, 3), Url, size ?? b.Length, sha ?? Sha(b));

    void NothingChanged()
    {
        Assert.Equal("old version", File.ReadAllText(_exe));
        Assert.Equal([_exe], Directory.GetFiles(_dir));
    }

    // ---------- GitHub's answer ----------

    static string Json(string url = Url, string? digest = null, string size = "1000", string name = "Roomier-portable.exe") =>
        $$"""{"tag_name":"v1.2.3","assets":[{"name":"Roomier-Setup.exe","size":5},{"name":"{{name}}","size":{{size}},"browser_download_url":"{{url}}","digest":{{(digest is null ? "null" : $"\"{digest}\"")}}}]}""";
    static readonly string Digest = "sha256:" + new string('A', 64);

    [Fact]
    public void AReleaseWithAChecksumCanBeInstalled() =>
        Assert.Equal(new Release(new(1, 2, 3), Url, 1000, new string('a', 64)), UpdateCheck.Parse(Json(digest: Digest)));

    [Fact]
    public void AnythingDoubtfulOnlyLeadsToTheReleasePage()
    {
        foreach (var json in new[]
                 {
                     Json(), Json(digest: "md5:123"), Json(digest: "sha256:" + new string('z', 64)), Json(digest: Digest, size: "0"), Json(digest: Digest, size: "99999999999"),
                     Json(digest: Digest, name: "other.exe"), Json("https://github.com/somebody/else/releases/download/v1/Roomier-portable.exe", Digest),
                     Json("http://github.com/FerilySunlight/Roomier/releases/download/v1.2.3/Roomier-portable.exe", Digest), """{"tag_name":"v1.2.3"}""",
                 })
            Assert.False(Assert.IsType<Release>(UpdateCheck.Parse(json)).CanInstall, json);
        Assert.Null(UpdateCheck.Parse("""{"message":"Not Found"}"""));
    }

    // ---------- download ----------

    [Fact]
    public async Task ACompleteDownloadIsAccepted()
    {
        var file = Path.Combine(_dir, "new.exe");
        double last = 0;
        await UpdateInstaller.DownloadAsync(For(Body), file, new HttpClient(new Answer(Body)), new Sync(p => last = p), default);
        Assert.Equal(Body, File.ReadAllBytes(file));
        Assert.Equal(1, last);
    }

    sealed class Sync(Action<double> report) : IProgress<double> { public void Report(double v) => report(v); }

    [Fact]
    public async Task DamagedDownloadsChangeNothing()
    {
        var changed = Body.ToArray();
        changed[1000] ^= 1;
        foreach (var (release, body, code) in new[]
                 {
                     (For(Body), changed, HttpStatusCode.OK), (For(Body), Body[..^1], HttpStatusCode.OK), (For(Body), [.. Body, 0], HttpStatusCode.OK),
                     (For(Body), Body, HttpStatusCode.NotFound), (new Release(new(1, 2, 3), null, 0, null), Body, HttpStatusCode.OK),
                 })
        {
            var ex = await Record.ExceptionAsync(() => UpdateInstaller.InstallAsync(release, _exe, new HttpClient(new Answer(body, code)), starts: _ => Task.FromResult(true)));
            Assert.True(ex is UpdateException or HttpRequestException, ex?.ToString() ?? "it was accepted");
            NothingChanged();
        }
    }

    [Fact]
    public async Task AFileThatIsNotTheAnnouncedRoomierIsRefused()
    {
        bool started = false;
        await Assert.ThrowsAsync<UpdateException>(() => UpdateInstaller.InstallAsync(For(Body), _exe, new HttpClient(new Answer(Body)), starts: _ => { started = true; return Task.FromResult(true); }));
        Assert.False(started); // not even tried
        NothingChanged();
    }

    // ---------- replacing ----------

    [Fact]
    public void SwappingKeepsTheOldVersionUntilTheNextStart()
    {
        var next = Path.Combine(_dir, "next.exe");
        File.WriteAllText(next, "new version");
        File.WriteAllText(_exe + ".old", "from an earlier update");
        UpdateInstaller.Swap(_exe, next);
        Assert.Equal("new version", File.ReadAllText(_exe));
        Assert.Equal("old version", File.ReadAllText(_exe + ".old"));
        UpdateInstaller.CleanUp(_exe);
        Assert.Equal([_exe], Directory.GetFiles(_dir));
    }

    [Fact]
    public void AFailedSwapPutsTheOldVersionBack()
    {
        Assert.ThrowsAny<IOException>(() => UpdateInstaller.Swap(_exe, Path.Combine(_dir, "missing.exe")));
        NothingChanged();
    }

    [Fact]
    public async Task WaitingForAProcessThatIsGoneReturnsAtOnce()
    {
        await UpdateInstaller.WaitForOldAsync("not a number");
        await UpdateInstaller.WaitForOldAsync(null);
        await UpdateInstaller.WaitForOldAsync(int.MaxValue.ToString());
    }
}
