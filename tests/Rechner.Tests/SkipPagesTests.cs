using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>"Skip this version" on the pages: what leaves the count, the badge and "Update all", what comes back, who may do it; and the notes of a version, in both languages.</summary>
public sealed class SkipPagesTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    AppKit _kit = null!;
    FakePerson _person = null!;
    string _token = "";

    const string Todo = "app:todo";
    static string System => "system:" + FakeJulos.Heim;

    public async ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _person = new FakePerson();
        var link = new FakeLink(_julos) { Scopes = [HubDoor.Hosts, HubDoor.Agent, HubDoor.Updates] };
        _kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(link);
            services.AddSingleton<IHubPerson>(_person);
        }, o => o with { Roles = [.. o.Roles, new AppRole("viewer", new Localized("Viewer", "Ansehen"), ["rechner.read"])] });
        _token = (await _kit.AddPersonAsync("Test Admin", "admin")).Token;
    }

    public async ValueTask DisposeAsync()
    {
        await _kit.DisposeAsync();
        await _julos.DisposeAsync();
    }

    async Task<string> Page(string url, string? token = null, string language = "en")
    {
        var request = _kit.Get(url, token ?? _token);
        request.Headers.Add("Accept-Language", language);
        var response = await _kit.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    async Task<HttpResponseMessage> Post(string url, string token, params (string Name, string Value)[] fields)
    {
        var html = await Page("/updates", token);
        var found = Regex.Match(html, "name=\"" + RequestChecks.TokenField + "\" value=\"([^\"]+)\"");
        var all = found.Success ? fields.Append((RequestChecks.TokenField, found.Groups[1].Value)) : fields;
        var request = _kit.Get(url, token);
        request.Method = HttpMethod.Post;
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        request.Content = new FormUrlEncodedContent(all.Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
        return await _kit.Client.SendAsync(request);
    }

    // what the page's skip form of a row carries
    static string Mark(string html, string id) => Regex.Match(html, "name=\"skip\" value=\"" + Regex.Escape(id) + "\"[^>]*>\\s*<input[^>]*name=\"mark\" value=\"([^\"]*)\"").Groups[1].Value;

    async Task Skip(string id)
    {
        var mark = Mark(await Page("/updates"), id);
        Assert.NotEqual("", mark);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/updates", _token, ("skip", id), ("mark", mark))).StatusCode);
    }

    [Fact]
    public async Task A_skipped_update_leaves_the_count_the_badge_and_update_all_and_stands_apart()
    {
        await Skip(Todo);
        var html = await Page("/updates");
        Assert.Contains("Skipped", html);
        Assert.Contains("Update all agents", html);
        Assert.Contains("name=\"unskip\" value=\"app:todo\"", html);
        Assert.DoesNotContain("name=\"id\" value=\"app:todo\"", html);
        Assert.Matches("class=\"nav-badge count nv-(amber|accent)\"[^>]*>(<[^>]+>)*4<", html);
        Assert.Contains("Übersprungen", await Page("/updates", language: "de"));
        Assert.Contains("Die nächste Version erscheint wieder von selbst", await Page("/updates", language: "de"));
        await Post("/updates", _token, ("all", "1"));
        Assert.DoesNotContain(Todo, _julos.Started);
        Assert.NotEmpty(_julos.Started);
    }

    [Fact]
    public async Task A_page_drawn_before_the_skip_starts_nothing_but_the_page_that_knows_does()
    {
        await Skip(Todo);
        var stale = await Post("/updates", _token, ("id", Todo));
        Assert.Contains("You skipped this update", await stale.Content.ReadAsStringAsync());
        Assert.Empty(_julos.Started);
        var detail = await Page("/updates/app:todo");
        Assert.Contains("Show it again", detail);
        Assert.Contains("name=\"skipped\" value=\"1\"", detail);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/updates/app:todo", _token, ("skipped", "1"))).StatusCode);
        Assert.Equal([Todo], _julos.Started);
    }

    [Fact]
    public async Task Showing_it_again_and_a_newer_version_bring_it_back()
    {
        await Skip(Todo);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post("/updates", _token, ("unskip", Todo))).StatusCode);
        Assert.Contains("name=\"id\" value=\"app:todo\"", await Page("/updates"));
        await Skip(Todo);
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"to\":\"1.3.1\"", "\"to\":\"1.4.0\"");
        var html = await Page("/updates");
        Assert.Contains("name=\"id\" value=\"app:todo\"", html);
        Assert.DoesNotContain("Skipped", html);
    }

    [Fact]
    public async Task A_skip_on_the_page_of_an_update_stays_there_so_its_keys_change()
    {
        var mark = Mark(await Page("/updates"), Todo);
        var answer = await Post("/updates/" + Todo, _token, ("skip", "1"), ("mark", mark));
        Assert.Equal("/updates/" + Todo, answer.Headers.Location!.OriginalString);
        Assert.Contains("Show it again", await Page("/updates/" + Todo));
    }

    [Fact]
    public async Task A_version_that_is_no_longer_the_one_seen_is_not_skipped()
    {
        var answer = await Post("/updates", _token, ("skip", Todo), ("mark", "1.3.0"));
        Assert.Contains("Another version waits now", await answer.Content.ReadAsStringAsync());
        Assert.DoesNotContain("Skipped", await Page("/updates"));
    }

    [Fact]
    public async Task The_system_packages_are_skipped_as_a_set_and_another_set_shows_again()
    {
        await Skip(System);
        Assert.DoesNotContain("value=\"" + System + "\" data-", await Page("/updates"));
        Assert.Contains("name=\"unskip\" value=\"" + System + "\"", await Page("/updates"));
        Assert.Contains("Show it again", await Page("/updates/" + System));
        _julos.SetAgent(FakeJulos.Heim, "/v1/host/updates", 200, FakeJulos.UpdatesJson.Replace("8.14.1-3", "8.14.1-4"));
        await _kit.App.Services.GetRequiredService<IHostSource>().ReadPackages(FakeJulos.Sub, FakeJulos.Heim);
        Assert.DoesNotContain("name=\"unskip\"", await Page("/updates"));
    }

    [Fact]
    public async Task Skipping_needs_the_right_and_an_update_of_the_own_list()
    {
        var viewer = await _kit.AddPersonAsync("Viewer", "viewer");
        var html = await Page("/updates", viewer.Token);
        Assert.DoesNotContain("name=\"skip\"", html);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/updates", viewer.Token, ("skip", Todo), ("mark", "1.3.1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/updates", viewer.Token, ("unskip", Todo))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/updates", _token, ("skip", "app:other"), ("mark", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/updates", _token, ("skip", "system:00000000-0000-7000-8000-00000000ffff"), ("mark", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/updates", _token, ("unskip", "app:other"))).StatusCode);
        // another person has skips of their own
        await Skip(Todo);
        var second = await _kit.AddPersonAsync("Second Person", "admin");
        Assert.DoesNotContain("name=\"unskip\"", await Page("/updates", second.Token));
    }

    [Theory]
    [InlineData("en", "New in 2.1.0", "Fixed")]
    [InlineData("de", "Neu in 2.1.0", "Behoben")]
    public async Task The_notes_are_first_on_the_page_of_an_update_and_behind_a_key_in_the_list(string language, string title, string kind)
    {
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"id\":\"app:notes\",", "\"id\":\"app:notes\",\"notes\":[\"fix: <b>bold</b> | A sentence.\",\"just a line\"],\"notesDate\":\"2026-12-21\",");
        var detail = await Page("/updates/app:notes", language: language);
        foreach (var words in new[] { title, kind, "&lt;b&gt;bold&lt;/b&gt;", "A sentence.", "just a line" }) Assert.Contains(words, detail);
        Assert.DoesNotContain("<b>bold</b>", detail);
        Assert.True(detail.IndexOf("nt-card", StringComparison.Ordinal) < detail.IndexOf(language == "de" ? ">Ablauf<" : ">Steps<", StringComparison.Ordinal));
        var list = await Page("/updates", language: language);
        Assert.Contains("class=\"nt-key\"", list);
        Assert.Contains("#notes", list);
        // without notes: no card and no key
        Assert.DoesNotContain("nt-card", await Page("/updates/app:todo"));
    }
}
