using System.Net;
using System.Text.RegularExpressions;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>The made-up case of a waiting kernel (<c>?case=kernel</c> of the fleet set): what the pages show, and nothing of it after its restart.</summary>
public sealed class KernelCaseTests
{
    [Fact]
    public async Task The_case_shows_one_entry_and_nothing_after_its_restart()
    {
        await using var kit = await AppKit.StartAsync(background: false, services => services.AddSingleton(new FakeSet(false, Fleet: true)));
        var token = (await kit.AddPersonAsync("Test Admin", "admin")).Token;
        async Task<string> Get(string url)
        {
            var request = kit.Get(url, token);
            request.Headers.Add("Accept-Language", "en");
            return await (await kit.Client.SendAsync(request)).Content.ReadAsStringAsync();
        }

        var first = await Get("/?case=kernel&all=1");
        Assert.Contains("New system kernel", first);
        Assert.Contains("Disk “sandisk-dev” is almost full", WebUtility.HtmlDecode(first));
        Assert.Contains(">on Homeserver<", first);
        Assert.Contains("href=\"/machines/pve/restart\"", first);
        var list = await Get("/updates");
        Assert.Contains("new system kernel", list);
        Assert.Contains("/machines/pve/restart?from=updates", list);
        var question = await Get("/machines/heim/restart");
        Assert.Contains("Installs the new system kernel first (2 packages).", question);

        var found = Regex.Match(question, "name=\"" + RequestChecks.TokenField + "\" value=\"([^\"]+)\"");
        var post = kit.Get("/machines/heim/restart", token);
        post.Method = HttpMethod.Post;
        post.Headers.Add("Origin", "http://localhost");
        post.Content = new FormUrlEncodedContent([new("confirm", "1"), new(RequestChecks.TokenField, found.Groups[1].Value)]);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(post)).StatusCode);
        await Task.Delay(TimeSpan.FromSeconds(FakeHosts.RestartSeconds + 1), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("New system kernel", await Get("/"));
        Assert.DoesNotContain("/updates/system:heim/restart", await Get("/updates"));      // the Proxmox host still has its own
    }
}
