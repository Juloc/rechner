using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rechner.Hosts;

namespace Rechner;

/// <summary>
/// The app's definition (id, name, roles with their permissions) and the four calls of the base. Everything else (the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// The machines come from an <see cref="IHostSource"/>; the only table is the history of their curves (<c>samples</c>, kept by the <see cref="Sampler"/>).
/// </summary>
public static class RechnerHost
{
    public const string AppIdValue = "rechner";

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => new(AppIdValue, "Machines", typeof(RechnerHost).Assembly)
    {
        Description = new Localized("How your machines are doing: load, processes, services and system updates.", "Wie es deinen Rechnern geht: Auslastung, Prozesse, Dienste und Systemupdates."),
        LocalName = new Localized("Machines", "Rechner"),          // the owner: English to the outside, German in German
        Icon = "cpu",
        AppIcon = "hosts",                     // the designed icon set (Directory.Build.props names it)
        AppPictures = true,                    // the family's pictures of the apps on the updates pages
        AccentHue = 286,                       // the same number as --accent-hue in Assets/app.css (COLOR-01, CONTRACT-02)
        Migrations = [MigrationSet.FromAssembly(typeof(RechnerHost).Assembly, "rechner")],
        // the rights this app asks of JulOS next to the built-in ones (decision 416): the list of the machines, the requests to their agents, and the updates (the app works without the last one)
        HubScopes = [HubDoor.Hosts, HubDoor.Agent, HubDoor.Updates],
        // this app has no use for the AI of the centre: its pages and cards stay out
        BaseApp = BasePageSet.All & ~BasePageSet.Ai,
        // the steps of an update as JSON, for the timeline of its page (a door behind the session and the permission)
        RawDoors = [new RawDoor("GET", "/updates/{id}/steps", DoorProof.Session)],
        // the menu in the order of the agreed mockup; the settings at the foot (and in the person menu)
        Places =
        [
            new("/", "nav.overview", "home", RechnerPermissions.Read),
            new("/performance", "nav.performance", "activity", RechnerPermissions.Read),
            new("/processes", "nav.processes", "list", RechnerPermissions.Read),
            new("/services", "nav.services", "bolt", RechnerPermissions.Read),
            new("/updates", "nav.updates", "refresh", RechnerPermissions.Read),
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
        ],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            // Only administrators use the app for now (owner, 10 Dec); a role for others comes when someone else has machines.
        ],
    };

    private static readonly (string Old, string Page)[] OldAddresses = [("/leistung", "/performance"), ("/prozesse", "/processes"), ("/dienste", "/services")];

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        // the machines (docs/DESIGN.md, slice 3): those JulOS knows when the hub connection has the rights hosts and agent, else made-up ones in development, else none (every page says so).
        // A test puts its own IHubLink, IHubPerson or FakeAllowed in before Build runs: TryAdd keeps it.
        builder.Services.TryAddSingleton(sp => FakeAllowed.Of(sp.GetRequiredService<IHostEnvironment>()));
        builder.Services.TryAddSingleton(sp => FakeSet.Of(sp.GetRequiredService<IConfiguration>()));
        builder.Services.TryAddSingleton<IHubLink>(sp => new BaseHubLink(sp.GetRequiredService<AppConnections>(), sp.GetRequiredService<IHubKeySource>(), sp.GetRequiredService<TimeProvider>()));
        builder.Services.TryAddSingleton<IHubPerson, HubPeople>();
        builder.Services.AddSingleton<FakeHosts>(sp => new FakeHosts(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<FakeSet>()));
        builder.Services.AddSingleton<JulosHosts>(sp => new JulosHosts(sp.GetRequiredService<IHubLink>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<JulosHosts>>()));
        builder.Services.AddSingleton<IHostSource, ChosenHosts>();
        // the updates of apps, agents and JulOS (docs/UPDATES-DOOR.md of JulOS): through JulOS when the connection has the right updates, else made up in development
        builder.Services.AddSingleton<FakeUpdates>(sp => new FakeUpdates(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<FakeSet>()));
        builder.Services.AddSingleton<JulosUpdates>(sp => new JulosUpdates(sp.GetRequiredService<IHubLink>()));
        builder.Services.AddSingleton<IUpdateSource, ChosenUpdates>();
        builder.Services.AddSingleton<Updates.UpdatesTicker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updates.UpdatesTicker>());
        // system packages: the open installs are followed, and every machine's package lists are refreshed daily
        builder.Services.AddSingleton<Updates.MachineLocks>();
        builder.Services.AddSingleton<Updates.BrokenWatch>();
        builder.Services.AddSingleton<Updates.SystemUpdateFollower>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updates.SystemUpdateFollower>());
        builder.Services.AddSingleton<Updates.RestartFollower>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updates.RestartFollower>());
        builder.Services.AddSingleton<Updates.ListRefresher>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updates.ListRefresher>());
        // the history of the curves: who looks (the page's service tells it) and the worker that reads the machines and keeps the table
        builder.Services.AddSingleton<ViewTracker>();
        // the pages of the machines change by themselves while somebody looks; the processes keep their places per open view
        builder.Services.TryAddSingleton<HostsTicker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<HostsTicker>());
        builder.Services.AddSingleton<ProcessOrders>();
        builder.Services.AddSingleton<MachineMemory>();
        builder.Services.AddSingleton<JobMemory>();
        builder.Services.AddSingleton<Sampler>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Sampler>());
        builder.Services.AddSingleton<Updates.WaitingCounts>();
        builder.Services.AddSingleton<Updates.FirstCounts>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updates.FirstCounts>());
        builder.Services.AddSingleton<Updates.StartedUpdates>();
        builder.Services.AddSingleton<IMenuBadges, RechnerBadges>();
        builder.AddBase(options is null ? Options : options(Options));
        var app = builder.Build();
        app.UseBase();
        app.MapBase();
        app.MapLiveStream(Updates.UpdatesTicker.Stream, RechnerPermissions.Read, caller => Updates.UpdatesTicker.Topic(caller.UserId));
        app.MapLiveStream(HostsTicker.Stream, RechnerPermissions.Read, caller => HostsTicker.Topic(caller.UserId));
        app.MapGet("/updates/{id}/steps", (Func<HttpContext, string, Task<IResult>>)Updates.StepsDoor.Answer);
        // the addresses up to 0.2.0-dev.5 were German words: a bookmark still finds its page
        foreach (var (old, page) in OldAddresses) app.MapGet(old, (HttpContext c) => Results.LocalRedirect(page + c.Request.QueryString, permanent: true));
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class RechnerProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await RechnerTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(RechnerTools.CodeNow(key)); return; }

        var app = RechnerHost.Build(args);
        await RechnerHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class RechnerTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = RechnerHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
