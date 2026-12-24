using System.Globalization;
using Base.Core;
using Base.Ui;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// The question before all system packages of a machine are installed: how many, how many of them close a security hole, that all go together, whether the machine needs a restart afterwards, and, with docker or containerd among them,
/// that what runs on the machine is away for a moment. Only the post of this question's own form starts anything; it works without script.
/// </summary>
[Page("/updates/{id}/install", RechnerPermissions.Update)]
public sealed class SystemInstallPage(ReadUpdate read, StartSystemUpdate start, NoteRunPackages note, TextCatalog texts) : Page
{
    private UpdateDetail _detail = null!;
    private Words _words;
    private string _id = "";
    private bool _changed;

    public static string Address(string id) => "/updates/" + id + "/install";

    /// <summary>Why the button is missing on a machine that answered, as a warning; null when there is nothing to add.</summary>
    public static IComponent? Blocked(UpdateDetail detail, string system, Words w) =>
        detail.Program is { } program ? Notice.Warn(Seen(program)) : detail.Wait ? Notice.Warn("err.sys.wait") : Blocked(detail.Host!, system, w);

    // which program holds the lock, and since when when the list says it
    internal static Say Seen(PackageProgram p) => new((p.Name == PackagePrograms.Script ? "sys.script" : "sys.program") + (p.Minutes is null ? "" : "_since"),
        ("name", p.Name), ("n", (p.Minutes ?? 0).ToString(CultureInfo.InvariantCulture)));

    private static IComponent? Blocked(HostUpdates host, string system, Words w) =>
        SystemRunRules.Why(host) switch
        {
            "removals" => Notice.Warn(new Say(host.Removals == 1 ? "sys.removals_one" : "sys.removals", ("n", host.Removals.ToString(CultureInfo.InvariantCulture)))),
            "all_kept" or "space" or "space_boot" => Notice.Warn("err.sys." + SystemRunRules.Why(host)),
            "lists_old" => null,      // the page says since when

            _ => null,
        };

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        if (!_id.StartsWith("system:", StringComparison.Ordinal)) { c.Fail(Error.NotFound()); return; }
        _changed = c.Query("changed") == "1";
        _words = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage));
        var result = await c.Run(read, new UpdateDetailQuery(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (!id.StartsWith("system:", StringComparison.Ordinal)) return PageResult.Fail(Error.NotFound());
        // a post that is not this question's own form starts nothing: it leads to the question
        if (form.Get("confirm") != "1") return PageResult.Redirect(Address(id));
        var shown = form.Get("shown").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        // what the machine says about its packages now, before the order: it is what the run's page shows of them later
        var now = await c.Run(read, new UpdateDetailQuery(id));
        var one = await c.Run(start, new SystemStart(id["system:".Length..], shown, form.Get("restart") == "1", form.Get("containers") == "1"));
        if (one.Ok)
        {
            // what the page read a moment ago: the table and size of the run stay when the packages are gone
            if (now is { Ok: true, Value.Whole: { } whole }) await c.Run(note, new RunNote(id["system:".Length..], whole.Packages));
            return PageResult.Redirect("/updates/" + id);
        }
        // what waits is not what was shown: the question again, made of what waits now
        // over the list (the script's dialog) the card comes back with its problem; a redirect there would close the dialog without a word
        return one.Error!.Code == "sys.changed" && !c.Request.Headers.ContainsKey("X-Base-Dialog") ? PageResult.Redirect(Address(id) + "?changed=1") : UpdatesPage.Answer(one.Error!);
    }

    public override void Define(PageBody page)
    {
        var row = _detail.Row;
        var host = _detail.Host;
        if (row is null || host is null || !BoardRules.CanTry(row))
        {
            page.Back("/updates");
            page.Title("upd.system");
            if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
            else if (row is null) page.Add(_detail.Problem != HostProblem.None ? ProblemView.For(_detail.Problem, false) : BoardView.SourceNotice(_detail.Source));
            else if (row.State != UpdateStates.Running && host is not null && Blocked(_detail, row.Name, _words) is { } blocked) page.Add(blocked);
            else page.Add(Notice.Info(new Say(_words.Key(row?.Name, "err.sys." + (row?.State == UpdateStates.Running ? "running" : (host is null ? null : SystemRunRules.Why(host)) ?? "nothing")))));
            return;
        }
        var goes = SystemRunRules.Goes(host).ToList();
        var kept = host.Packages.Where(p => p.Kept).Select(p => p.Name).ToList();
        var security = goes.Count(p => p.Kind == PackageKind.Security);
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        var question = new List<IComponent>
        {
            new Muted(new Say(_words.Key(row.Name, goes.Count == 1 ? "sys.q_count_one" : "sys.q_count"), ("n", N(goes.Count)), ("name", host.Name))),
            new Muted(new Say(security == 0 ? "sys.q_security_none" : security == 1 ? "sys.q_security_one" : "sys.q_security", ("n", N(security)))),
            new Muted(_words.Key(row.Name, "sys.q_together")),
            new Muted(_detail.RebootExpected ? "sys.q_reboot" : "sys.q_maybe_reboot"),
        };
        if (host.Guests) question.Insert(0, Notice.Warn("sys.q_guests"));
        if (kept.Count > 0)
            question.Insert(host.Guests ? 2 : 1, new Muted(new Say(kept.Count == 1 ? "sys.q_kept_one" : "sys.q_kept", ("n", N(kept.Count)), ("names", string.Join(", ", kept.Take(8)) + (kept.Count > 8 ? ", \u2026" : "")))));
        if (_detail.Blind) question.Add(new Muted(_words.Key(row.Name, "sys.blind")));
        var containers = SystemRunRules.TouchesContainers(goes);
        if (containers) question.Add(new Muted("sys.q_containers"));
        page.Title(_words.Key(row.Name, "sys.confirm_title")).AddDialog(new ConfirmDialog(_words.Key(row.Name, "sys.confirm_title"), [.. question], "sys.confirm_go", Address(_id), "/updates/" + _id, danger: false, icon: "refresh", problem: Form.Problem ?? (_changed ? StartSystemUpdate.Refused("changed") : null))
        {
            // what the question showed travels with the answer
            Fields =
            [
                new HiddenField("confirm", "1"), new HiddenField("shown", string.Join(",", goes.Select(SystemRunRules.Seen))),
                new HiddenField("restart", _detail.RebootExpected ? "1" : "0"), new HiddenField("containers", containers ? "1" : "0"),
            ],
        });
    }
}

/// <summary>
/// The question before the half set up packages of a machine are repaired: which ones, that apt may fetch or remove packages for it, and, with docker or containerd among them, that the apps are away. Only the post of this form starts anything.
/// </summary>
[Page("/updates/{id}/repair", RechnerPermissions.Update)]
public sealed class SystemRepairPage(ReadUpdate read, RepairSystemPackages repair) : Page
{
    private UpdateDetail _detail = null!;
    private string _id = "";

    public static string Address(string id) => "/updates/" + id + "/repair";

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        if (!_id.StartsWith("system:", StringComparison.Ordinal)) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(read, new UpdateDetailQuery(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Route("id") ?? "";
        if (!id.StartsWith("system:", StringComparison.Ordinal)) return PageResult.Fail(Error.NotFound());
        if (form.Get("confirm") != "1") return PageResult.Redirect(Address(id));
        var one = await c.Run(repair, id["system:".Length..]);
        return one.Ok ? PageResult.Redirect("/updates/" + id) : UpdatesPage.Answer(one.Error!);
    }

    public override void Define(PageBody page)
    {
        var row = _detail.Row;
        var host = _detail.Host;
        if (row is null || host is null || row.State == UpdateStates.Running || _detail.Wait || SystemRunRules.WhyNotRepair(host) is not null)
        {
            page.Back("/updates");
            page.Title("upd.system");
            if (Form.Problem is { } problem) page.Add(Notice.Danger(new ProblemText(problem)));
            else if (row is null || host is null) page.Add(_detail.Problem != HostProblem.None ? ProblemView.For(_detail.Problem, false) : BoardView.SourceNotice(_detail.Source));
            else if (row.State != UpdateStates.Running && _detail.Program is { } seen) page.Add(Notice.Warn(SystemInstallPage.Seen(seen)));
            else page.Add(Notice.Info(new Say("err.sys." + (row.State == UpdateStates.Running ? "running" : _detail.Wait ? "wait" : SystemRunRules.WhyNotRepair(host)!))));
            return;
        }
        var names = host.BrokenNames ?? [];
        var question = new List<IComponent>();
        if (names.Count > 0) question.Add(new Muted(new Say("sys.r_names", ("name", host.Name), ("names", string.Join(", ", names.Take(8)) + (names.Count > 8 ? ", \u2026" : "")))));
        question.Add(new Muted("sys.r_what"));
        question.Add(new Muted("sys.r_apt"));
        if (_detail.Blind) question.Add(new Muted("sys.blind"));
        if (SystemRunRules.TouchesContainers(names.Select(n => new PackageUpdate(n, "", "", PackageKind.Normal, 0, "")))) question.Add(new Muted("sys.q_containers"));
        page.Title("sys.r_title").AddDialog(new ConfirmDialog("sys.r_title", [.. question], "sys.repair", Address(_id), "/updates/" + _id, danger: false, icon: "refresh", problem: Form.Problem)
        {
            Fields = [new HiddenField("confirm", "1")],
        });
    }
}
