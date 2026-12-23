using System.Text.RegularExpressions;

namespace Rechner.Updates;

/// <summary>A container of a machine as its agent lists it: the Compose project it belongs to and the image it was made from.</summary>
public sealed record HostContainer(string Project, string Image);

/// <summary>
/// Checks the list of app updates against what really runs. The store notes the version it installed itself; an app that was rolled out past the store runs a newer one, and the list would offer a step BACK (seen 23 Dec: "0.2.1 to 1.0.0" while 1.0.1-dev.4 ran).
/// The running version is the tag of the app's own image. An image without a tag (the store pins a fingerprint) is one the store installed: its note is right. Pure.
/// </summary>
public static partial class RunningVersions
{
    [GeneratedRegex(@"^(?:[a-z0-9.:-]+/)*(?<name>[a-z0-9._-]+):(?<tag>v?\d+(?:\.\d+){0,3}(?:-[0-9A-Za-z.-]+)?)(?:@sha256:[0-9a-f]+)?\z")]
    private static partial Regex Tagged();

    [GeneratedRegex(@"^v?(\d+(?:\.\d+){0,3})(?:-([0-9A-Za-z.-]+))?\z")]
    private static partial Regex Shape();

    /// <summary>Why an app's row has no key (<c>upd.why_not.by_hand</c>).</summary>
    public const string NotFromStore = "by_hand";

    /// <summary>The version the containers of an app run, or null when no image says it (or two say different ones).</summary>
    public static string? Of(string app, IEnumerable<HostContainer> containers)
    {
        var tags = containers.Where(c => c.Project == app).Select(c => Tagged().Match(c.Image)).Where(m => m.Success && m.Groups["name"].Value == app).Select(m => m.Groups["tag"].Value).Distinct(StringComparer.Ordinal).ToList();
        return tags is [var one] ? one : null;
    }

    /// <summary>The list as it may be shown and started: a waiting app update that is not newer than what runs is left out; one that is says the version that really runs and has no key, because the store did not put it in.</summary>
    public static IReadOnlyList<UpdateItem> Check(IReadOnlyList<UpdateItem> items, IReadOnlyList<HostContainer> containers)
    {
        var kept = new List<UpdateItem>(items.Count);
        foreach (var item in items)
        {
            var app = Checked(item) ? item.Id == "julos" ? "julos" : item.Id["app:".Length..] : null;
            var runs = app is null ? null : Of(app, containers);
            if (runs is null) { kept.Add(item); continue; }
            if (Compare(item.To, runs) is not > 0) continue;
            // the store pins a fingerprint, so a tag means: rolled out past the store. A reinstall would write the store's recipe over that file and lose what only this machine has
            kept.Add(item with { From = runs, Startable = false, ByHand = true });
        }
        return kept;
    }

    /// <summary>Only what waits is checked: a running or finished one tells of its own job.</summary>
    public static bool Checked(UpdateItem item) => item.State == UpdateStates.Ready && (item.Id == "julos" || item.Id.StartsWith("app:", StringComparison.Ordinal));

    /// <summary>The semantic order of two versions (<c>1.0.1-dev.28</c> below <c>1.0.1</c>, <c>dev.9</c> below <c>dev.10</c>); null when either is no version.</summary>
    public static int? Compare(string? a, string? b)
    {
        if (a is not { Length: <= 64 } || b is not { Length: <= 64 }) return null;
        var (x, y) = (Shape().Match(a), Shape().Match(b));
        if (!x.Success || !y.Success) return null;
        var (na, nb) = (x.Groups[1].Value.Split('.'), y.Groups[1].Value.Split('.'));
        for (var i = 0; i < 4; i++)
            if (Digits(i < na.Length ? na[i] : "0", i < nb.Length ? nb[i] : "0") is var c && c != 0) return c;
        var (pa, pb) = (x.Groups[2].Success, y.Groups[2].Success);
        if (!pa || !pb) return pa == pb ? 0 : pa ? -1 : 1;
        var (ia, ib) = (x.Groups[2].Value.Split('.'), y.Groups[2].Value.Split('.'));
        for (var i = 0; i < Math.Min(ia.Length, ib.Length); i++)
        {
            var (da, dB) = (ia[i].Length > 0 && ia[i].All(char.IsAsciiDigit), ib[i].Length > 0 && ib[i].All(char.IsAsciiDigit));
            var c = da && dB ? Digits(ia[i], ib[i]) : da ? -1 : dB ? 1 : Math.Sign(string.CompareOrdinal(ia[i], ib[i]));
            if (c != 0) return c;
        }
        return Math.Sign(ia.Length.CompareTo(ib.Length));
    }

    // digits of any length
    private static int Digits(string a, string b)
    {
        (a, b) = (a.TrimStart('0'), b.TrimStart('0'));
        return a.Length != b.Length ? Math.Sign(a.Length.CompareTo(b.Length)) : Math.Sign(string.CompareOrdinal(a, b));
    }
}
