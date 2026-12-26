using System.Globalization;
using System.Text.RegularExpressions;
using EverythingSearchClient;
using Microsoft.Win32;

namespace Roomier.Core;

public enum SearchProblem { None, NotInstalled, NotRunning, NotResponding }

public sealed class SearchUnavailableException(SearchProblem problem, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public SearchProblem Problem { get; } = problem;
}

public enum SearchSort { Name, Path, Size, Modified }

public sealed record SearchQuery(string Text, bool Regex = false, bool MatchPath = false, bool MatchCase = false,
    SearchSort Sort = SearchSort.Name, bool Descending = false)
{
    /// <summary>Leave out files dated tomorrow or later: a wrong clock put them there, and they sit on top of the newest files.</summary>
    public bool HideFuture { get; init; }
}

public sealed record FoundItem(string Name, string Folder, bool IsFolder, long? Size, DateTime? Modified)
{
    /// <summary>
    /// Joined by hand: Everything reports the top of a drive as "C:", and Path.Combine would turn that into "C:name",
    /// which means "name in the current folder of C:" and not C:\name.
    /// </summary>
    public string FullPath => Folder.Length > 0 ? Folder.TrimEnd('\\') + "\\" + Name
        : Name.EndsWith(':') ? Name + "\\" : Name;
}

/// <param name="Total">All matches, not only the ones in <paramref name="Items"/>.</param>
public sealed record SearchPage(IReadOnlyList<FoundItem> Items, long Total);

/// <summary>Where search results come from: Everything, or made-up files in demo mode and checks. Called off the UI thread.</summary>
public interface ISearchBackend
{
    /// <exception cref="SearchUnavailableException" />
    SearchPage Search(SearchQuery query, int offset, int count);
    SearchProblem Check();
}

/// <summary>
/// Asks the Everything app (voidtools.com) through its window messages. Everything keeps the index; Roomier only reads answers.
/// A call can block for as long as Everything's window is busy, whatever timeout is passed, so callers need their own.
/// </summary>
public sealed class EverythingBackend : ISearchBackend
{
    public const string DownloadPage = "https://www.voidtools.com/downloads/";
    const uint TimeoutMs = 5000;

    public SearchProblem Check() =>
        SearchClient.IsEverythingAvailable() ? SearchProblem.None : ExePath() is null ? SearchProblem.NotInstalled : SearchProblem.NotRunning;

    public SearchPage Search(SearchQuery q, int offset, int count)
    {
        // Zero would mean "everything" and could tie up Everything for minutes with millions of results.
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        try
        {
            if (Check() is var problem and not SearchProblem.None) throw new SearchUnavailableException(problem);
            var r = new SearchClient().Search(Text(q, DateTime.Today), Flags(q), (uint)count, (uint)offset, SearchClient.BehaviorWhenBusy.WaitOrError, TimeoutMs,
                q.Sort switch
                {
                    SearchSort.Path => SearchClient.SortBy.Path,
                    SearchSort.Size => SearchClient.SortBy.Size,
                    SearchSort.Modified => SearchClient.SortBy.DateModified,
                    _ => SearchClient.SortBy.Name,
                },
                q.Descending ? SearchClient.SortDirection.Decending : SearchClient.SortDirection.Ascending);
            return new(r.Items.Select(Convert).ToList(), r.TotalItems);
        }
        catch (SearchUnavailableException) { throw; }
        catch (Exception ex)
        {
            // It may have been closed halfway through.
            throw new SearchUnavailableException(SearchClient.IsEverythingAvailable() ? SearchProblem.NotResponding : Check(), ex);
        }
    }

    /// <summary>
    /// What to type into Everything. Files without a known date stay. With the RegEx flag the whole text would be one
    /// expression, date filter included, so then the expression goes in quotes after "regex:" and the flag stays off.
    /// </summary>
    internal static string Text(SearchQuery q, DateTime today)
    {
        if (!q.HideFuture) return q.Text;
        var filter = "!dm:>=" + today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (q.Text.Length == 0) return filter;
        if (!q.Regex) return filter + " " + q.Text;
        // A quote would end the quoted part, so it's written as its code. Other escaped characters are left as they are.
        var pattern = Regex.Replace(q.Text, @"\\.|""", m => m.Value is "\"" or "\\\"" ? @"\x22" : m.Value);
        return $"{filter} regex:\"{pattern}\"";
    }

    internal static SearchClient.SearchFlags Flags(SearchQuery q) =>
        (q.Regex && !q.HideFuture ? SearchClient.SearchFlags.RegEx : 0) | (q.MatchPath ? SearchClient.SearchFlags.MatchPath : 0) |
        (q.MatchCase ? SearchClient.SearchFlags.MatchCase : 0);

    internal static FoundItem Convert(Result.Item i)
    {
        bool folder = (i.Flags & (Result.ItemFlags.Folder | Result.ItemFlags.Drive)) != 0;
        // Everything answers 0 for folders unless it indexes folder sizes.
        long? size = folder && i.Size == 0 ? null : (long?)i.Size;
        return new(i.Name, i.Path ?? "", folder, size, i.LastWriteTime);
    }

    /// <summary>Everything.exe, if it's installed.</summary>
    public static string? ExePath()
    {
        var found = new List<string>();
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Everything");
            if (service?.GetValue("ImagePath") is string image && image.Split('"') is [_, var quoted, ..]) found.Add(quoted);
        }
        catch { }
        foreach (var root in new[] { Env.ProgramFiles, Env.ProgramFilesX86 })
        {
            found.Add(Path.Combine(root, "Everything", "Everything.exe"));
            found.Add(Path.Combine(root, "Everything 1.5a", "Everything64.exe"));
        }
        return found.FirstOrDefault(File.Exists);
    }
}

/// <summary>Searches the made-up files of demo mode.</summary>
public sealed class DemoSearch : ISearchBackend
{
    readonly Lazy<List<FoundItem>> _all = new(() =>
    {
        var list = new List<FoundItem>();
        void Add(SpaceNode n)
        {
            var folder = n.FullPath.TrimEnd('\\');
            foreach (var c in n.Children) { list.Add(new(c.Name, folder, true, null, When())); Add(c); }
            foreach (var f in n.Files) list.Add(new(f.Name, folder, false, f.Size, When()));
        }
        DateTime When() => new DateTime(2026, 9, 1, 12, 0, 0).AddMinutes(-list.Count * 977);
        Add(DemoData.SpaceTree());
        return list;
    });

    public SearchProblem Check() => SearchProblem.None;

    public SearchPage Search(SearchQuery q, int offset, int count)
    {
        var how = q.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var words = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _all.Value.Where(i => words.All(w => (q.MatchPath ? i.FullPath : i.Name).Contains(w, how)));
        if (q.HideFuture) hits = hits.Where(i => !(i.Modified >= DateTime.Today.AddDays(1)));
        Func<FoundItem, object?> key = q.Sort switch
        {
            SearchSort.Path => i => i.Folder, SearchSort.Size => i => i.Size ?? 0, SearchSort.Modified => i => i.Modified, _ => i => i.Name,
        };
        var sorted = (q.Descending ? hits.OrderByDescending(key) : hits.OrderBy(key)).ToList();
        return new(sorted.Skip(offset).Take(count).ToList(), sorted.Count);
    }
}
