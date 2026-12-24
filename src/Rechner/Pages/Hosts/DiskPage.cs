using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Rechner.Hosts;

/// <summary>A full disk in plain words: how full it is, what happens when it is full and what helps. The agent does not know the largest folders, so nothing is said about them.</summary>
[Page("/machines/{id}/disk", RechnerPermissions.Read)]
public sealed class DiskPage(ReadDisk read, TextCatalog texts) : Page
{
    private DiskView _view = null!;
    private string _id = "", _title = "";

    public static string Address(string hostId, string mount) => "/machines/" + Uri.EscapeDataString(hostId) + "/disk?m=" + Uri.EscapeDataString(mount);

    private (string, string)[] Values => [("host", _view.HostName), ("name", DiskRules.Name(_view.Disk.Mount))];
    private string TitleKey => "disk.title_" + DiskRules.Word(_view.Disk.Mount);

    public override async ValueTask Load(PageContext c)
    {
        _id = c.Route("id") ?? "";
        var mount = c.Query("m") ?? "";
        if (mount.Length is 0 or > 200) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(read, new DiskRef(_id, mount));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        // on a phone the bar shows it
        _title = new Words(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage)).With(TitleKey, Values);
    }

    public override void Define(PageBody page)
    {
        var disk = _view.Disk;
        var word = DiskRules.Word(disk.Mount);
        page.TitleOf(_title);
        IComponent meter = new Markup((ref Html h) => new Meter(disk.UsedGb, disk.TotalGb)
        {
            // the limits of the need that led here
            LabelKey = "disk.used", Tone = disk.Percent >= NeedsRules.DiskNowPercent ? "danger" : disk.Percent >= NeedsRules.DiskSoonPercent ? "warn" : "",
            Text = h.Plain("disk.free").Replace("{free}", Fmt.Gb(ref h, disk.FreeGb), StringComparison.Ordinal).Replace("{total}", Fmt.Gb(ref h, disk.TotalGb), StringComparison.Ordinal),
        }.Write(ref h));
        page.AddDialog(new DialogCard(TitleKey, "/",
            [new El(Tag.Div, meter, new El(Tag.P, new T(_view.Proxmox && word != "boot" ? "disk.full_proxmox" : "disk.full_" + word)), new El(Tag.P, new T("disk.help_" + word)), new Muted(new Say("disk.place", ("mount", disk.Mount)))).Class("stack")],
            [],
            [
                new LinkButton("/performance?host=" + Uri.EscapeDataString(_id) + "&tile=disk" + _view.Index.ToString(CultureInfo.InvariantCulture), "disk.history", ButtonKind.Outline) { IconName = "activity" },
                new LinkButton("/", "common.close", ButtonKind.Primary) { IconName = Ic.Check },
            ]) { TitleValues = Values });
    }
}
