using EverythingSearchClient;
using Roomier.Core;

namespace Roomier.Tests;

/// <summary>Everything itself isn't needed here: these pin how its answers are read.</summary>
public sealed class FastSearchTests
{
    static FoundItem Read(string name, string path, Result.ItemFlags flags, ulong? size)
    {
        var item = new Result.Item(); // only the library can fill it in
        void Set(string property, object? value) => typeof(Result.Item).GetProperty(property)!.SetValue(item, value);
        Set("Name", name);
        Set("Path", path);
        Set("Flags", flags);
        Set("Size", size);
        return EverythingBackend.Convert(item);
    }

    [Theory]
    [InlineData("a.txt", @"C:\Users\me", @"C:\Users\me\a.txt")]
    [InlineData("a.txt", "C:", @"C:\a.txt")]         // not "C:a.txt", which is relative
    [InlineData("a.txt", @"C:\", @"C:\a.txt")]
    [InlineData("C:", "", @"C:\")]
    [InlineData("a.txt", @"\\server\share", @"\\server\share\a.txt")]
    public void FullPathsAreNeverRelative(string name, string folder, string expected) =>
        Assert.Equal(expected, new FoundItem(name, folder, false, 1, null).FullPath);

    [Fact]
    public void DrivesFromSearchResultsCannotBeRecycled() =>
        Assert.False(FileOps.CanRecycle(Read("C:", "", Result.ItemFlags.Folder | Result.ItemFlags.Drive, 4096).FullPath));

    [Fact]
    public void FoldersShowASizeOnlyWhenEverythingKnowsIt()
    {
        Assert.Null(Read("dir", "C:", Result.ItemFlags.Folder, 0).Size);
        Assert.Equal(5, Read("dir", "C:", Result.ItemFlags.Folder, 5).Size);
        Assert.Equal(0, Read("empty.txt", "C:", Result.ItemFlags.None, 0).Size);
        Assert.Null(Read("unknown.txt", "C:", Result.ItemFlags.None, null).Size);
    }

    [Fact]
    public void FiltersMapToEverythingFlags()
    {
        Assert.Equal(SearchClient.SearchFlags.None, EverythingBackend.Flags(new("x")));
        Assert.Equal(SearchClient.SearchFlags.RegEx | SearchClient.SearchFlags.MatchPath | SearchClient.SearchFlags.MatchCase,
            EverythingBackend.Flags(new("x", Regex: true, MatchPath: true, MatchCase: true)));
    }

    [Theory]
    [InlineData("", false, "!dm:>=2027-01-01")]
    [InlineData("a|b", false, "!dm:>=2027-01-01 a|b")]
    [InlineData("^a b$", true, "!dm:>=2027-01-01 regex:\"^a b$\"")]
    [InlineData("a\"b", true, @"!dm:>=2027-01-01 regex:""a\x22b""")]
    [InlineData("a\\\"b", true, @"!dm:>=2027-01-01 regex:""a\x22b""")]           // a\"b
    [InlineData("a\\\\\"b", true, @"!dm:>=2027-01-01 regex:""a\\\x22b""")]       // a\\"b: a real backslash, then a quote
    public void HidingFutureDatesStartsTomorrowAndWorksWithRegex(string text, bool regex, string expected)
    {
        var q = new SearchQuery(text, regex) { HideFuture = true };
        Assert.Equal(expected, EverythingBackend.Text(q, new DateTime(2026, 12, 31, 23, 59, 0)));
        Assert.Equal(SearchClient.SearchFlags.None, EverythingBackend.Flags(q));
        Assert.Equal(text, EverythingBackend.Text(q with { HideFuture = false }, DateTime.Today));
    }

    [Fact]
    public void AnUnlimitedSearchIsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new EverythingBackend().Search(new("x"), 0, 0));
}
