// Made from the base (templates/app/tests/AppKit.cs): the app as a real server in memory on a test database, and a signed-in person.
using System.Net;
using Base.Accounts;
using Base.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Rechner.Tests;

/// <summary>
/// The app started in memory (its own migrations and the base's run at the start, in a schema of its own in the test database) and a person with a real session.
/// The database comes from BASE_TEST_DB (<c>base/tools/check.sh</c> and the CI workflow set it); without it a test is skipped on a developer's machine and fails in CI (TEST-01).
/// </summary>
internal sealed class AppKit : IAsyncDisposable
{
    /// <summary>The one name of the test database's setting. A test of its own that needs the database calls <see cref="Database"/> instead of reading a variable of its own.</summary>
    public const string DatabaseVariable = "BASE_TEST_DB";

    /// <summary>The connection string of the test database; skips the test without one on a developer's machine and fails it in CI (TEST-01).</summary>
    public static string Database() => TestDbGuard.Require(DatabaseVariable);

    /// <summary>
    /// The app's hosted services that are background work (a scheduler, an importer, a poller: anything that does something by itself while the app runs). The app lists their classes here;
    /// <c>AppKit.StartAsync(background: false)</c> starts the app without them, so a test of a page or a service is not disturbed by work that nobody asked for. The base's own hosted services are not
    /// background work in this sense and always run. A service registered by its class (<c>AddHostedService&lt;T&gt;()</c>) or by a factory (<c>AddHostedService(sp =&gt; new T(...))</c>, found by the type the factory returns) can be named; a factory that returns the interface (<c>Func&lt;IServiceProvider, IHostedService&gt;</c>) hides its class, so it cannot.
    /// </summary>
    private static readonly Type[] BackgroundWork = [typeof(Hosts.Sampler)];

    private static readonly string Key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
    private const string Ip = "192.0.2.7";

    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    private NpgsqlDataSource _data = null!;
    public WebApplication App { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;

    public static Task<AppKit> StartAsync(bool background = true) => StartAsync(background, null);

    /// <summary>The role of a person who may look at the machines but not act on them (the only role of the app is the administrator, who holds every permission): its key.</summary>
    public const string Viewer = "viewer";

    /// <summary>The app's definition with one more role, <see cref="Viewer"/>, that holds only <c>rechner.read</c> (for a test of the permission to act).</summary>
    public static Base.Web.BaseAppOptions WithViewer(Base.Web.BaseAppOptions o) => o with { Roles = [.. o.Roles, new Base.Accounts.AppRole(Viewer, new Base.Core.Localized("Viewer", "Betrachter"), [Rechner.Hosts.RechnerPermissions.Read])] };

    /// <summary>
    /// <paramref name="services"/> puts a test's own services in before the app's (a made-up JulOS: <see cref="IHubLink"/>, <see cref="IHubPerson"/>, and <see cref="FakeAllowed"/>). Without it the made-up machines stand in, as in development.
    /// </summary>
    public static async Task<AppKit> StartAsync(bool background, Action<IServiceCollection>? services, Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions>? options = null)
    {
        var admin = Database();
        var kit = new AppKit();
        await using (var source = NpgsqlDataSource.Create(admin)) await using (var cmd = source.CreateCommand($"create schema {kit._schema}")) await cmd.ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(admin) { SearchPath = kit._schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        kit._data = NpgsqlDataSource.Create(connection);
        kit.App = RechnerHost.Build([], b =>
        {
            b.Configuration["BASE_DB"] = connection;
            b.Configuration["BASE_SECRET_KEY"] = Key;
            b.Configuration["BASE_SETUP_CODE"] = "TEST-CODE-0000";
            b.WebHost.UseTestServer();
            b.Services.AddSingleton(new FakeAllowed(true));
            services?.Invoke(b.Services);
            // the test server knows no client address: every request comes from the same made-up one, as it would from one browser
            b.Services.AddTransient<IStartupFilter, ClientFilter>();
            if (!background && BackgroundWork.Length > 0) b.Host.UseServiceProviderFactory(new WithoutBackgroundWork(BackgroundWork));
        }, options);
        await RechnerHost.StartAsync(kit.App);
        kit.Client = kit.App.GetTestClient();
        return kit;
    }

    /// <summary>Takes the listed hosted services out of the registrations at the moment the container is made, after the app has registered everything (so the app's own Build need not know).</summary>
    private sealed class WithoutBackgroundWork(Type[] types) : IServiceProviderFactory<IServiceCollection>
    {
        public IServiceCollection CreateBuilder(IServiceCollection services) => services;

        public IServiceProvider CreateServiceProvider(IServiceCollection services)
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService) && MadeType(d) is { } t && types.Any(x => x.IsAssignableFrom(t))).ToList()) services.Remove(d);
            return new DefaultServiceProviderFactory().CreateServiceProvider(services);
        }

        /// <summary>The class a registration makes: its implementation type, or, for a factory, the type the factory returns (<c>AddHostedService(sp => new T())</c> stores a <c>Func&lt;IServiceProvider, T&gt;</c>).</summary>
        internal static Type? MadeType(ServiceDescriptor d) =>
            d.ImplementationType ?? (d.ImplementationFactory?.GetType() is { IsGenericType: true } f && f.GetGenericTypeDefinition() == typeof(Func<,>) ? f.GetGenericArguments()[1] : null);
    }

    private sealed class ClientFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Parse(Ip); return n(ctx); });
            next(app);
        };
    }

    /// <summary>A person with a made-up password hash that no password matches (nobody can sign in with it) and a session; returns the id and the cookie value.</summary>
    public async Task<(Guid Id, string Token)> AddPersonAsync(string name, string role)
    {
        var users = App.Services.GetRequiredService<UserStore>();
        var sessions = App.Services.GetRequiredService<SessionStore>();
        var user = await users.CreateAsync(name, "!no-password-matches-this", "made-up-secret", confirmed: true, [], [role], replacePending: false);
        return (user.Id, await sessions.CreateAsync(user.Id, Ip, "test agent"));
    }

    /// <summary>How many rows of the history table the test's schema holds, optionally with a condition.</summary>
    public async Task<long> CountSamplesAsync(string? where = null)
    {
        await using var cmd = _data.CreateCommand("select count(*) from samples" + (where is null ? "" : " where " + where));
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>Writes rows into the history table through the app's own logic.</summary>
    public async Task WriteSamplesAsync(IReadOnlyList<Rechner.Hosts.Sample> rows)
    {
        await using var tx = await Base.Data.SqlTx.BeginAsync(_data, default);
        await Rechner.Hosts.SampleLog.Write(tx, rows, default);
        await tx.CommitAsync(default);
    }

    /// <summary>Writes one line of a person's history through the app's own logic.</summary>
    public async Task WriteActionAsync(Guid owner, string hostId, string hostName, Rechner.Hosts.ActionKind kind, string target, string result)
    {
        await using var tx = await Base.Data.SqlTx.BeginAsync(_data, default);
        await Rechner.Hosts.ActionLog.Write(tx, owner, hostId, hostName, kind, target, DateTimeOffset.UtcNow, result, default);
        await tx.CommitAsync(default);
    }

    /// <summary>The lines of a person's history (the newest first), read through the app's own logic.</summary>
    public async Task<IReadOnlyList<Rechner.Hosts.ActionRow>> ActionsAsync(Guid owner, int limit = 50)
    {
        await using var scope = new Base.Data.SqlScope(_data);
        return await Rechner.Hosts.ActionLog.Recent(scope, owner, limit, default);
    }

    /// <summary>Runs one statement of a script of this test project (a file next to the test binary) with the person's id as $1.</summary>
    public async Task SeedAsync(string file, Guid person)
    {
        await using var cmd = _data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, file)));
        cmd.Parameters.Add(new NpgsqlParameter { Value = person });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>The cookie header of a signed-in person.</summary>
    public static string SessionCookie(string token) => Cookies.SessionName(new AppId(RechnerHost.AppIdValue), https: false) + "=" + token;

    public HttpRequestMessage Get(string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(RechnerHost.AppIdValue), https: false) + "=" + token);
        return request;
    }

    /// <summary>A post of a form as the browser sends it (SEC-04): the own origin, the session's cookie and the form token that the page of <paramref name="formPage"/> carries; <paramref name="fields"/> are added to the form.</summary>
    public async Task<HttpResponseMessage> PostAsync(string url, string token, string formPage, params (string Name, string Value)[] fields)
    {
        var html = await (await Client.SendAsync(Get(formPage, token))).Content.ReadAsStringAsync();
        var form = System.Text.RegularExpressions.Regex.Match(html, "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
        return await PostRawAsync(url, token, [("_token", form), .. fields]);
    }

    /// <summary>A post with exactly these fields (no token unless they bring one), from the own origin.</summary>
    public async Task<HttpResponseMessage> PostRawAsync(string url, string token, (string Name, string Value)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value))) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(RechnerHost.AppIdValue), https: false) + "=" + token);
        request.Headers.Add("Origin", "http://localhost");
        return await Client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (App is not null) await App.DisposeAsync();
        await _data.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(Database());
        await using var cmd = admin.CreateCommand($"drop schema {_schema} cascade");
        await cmd.ExecuteNonQueryAsync();
    }
}
