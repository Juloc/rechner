using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace Rechner.Tests;

/// <summary>The updates pages with amounts as on a real home server (the development-only set <see cref="FakeSet"/>): they stand, say what is so and keep their budgets.</summary>
public sealed class BigSetTests
{
    [Fact]
    public async Task Sixteen_apps_120_packages_and_five_machines_keep_the_budgets()
    {
        await using var kit = await AppKit.StartAsync(background: false, services => services.AddSingleton(new FakeSet(true)));
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        foreach (var url in new[] { "/updates", "/updates/system:heim", "/updates/app:finance", "/updates/system:old" })
        {
            var request = kit.Get(url, admin.Token);
            request.Headers.Add("Accept-Language", "de");
            var response = await kit.Client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bytes = int.Parse(Regex.Match(response.Headers.GetValues("X-Base-Counts").Single(), @"bytes=(\d+)").Groups[1].Value);
            var budget = int.Parse(Regex.Match(response.Headers.GetValues("X-Base-Budget").Single(), @"kb=(\d+)").Groups[1].Value);
            Assert.True(bytes <= budget * 1000, $"{url}: {bytes} bytes, budget {budget} kB");
            if (url != "/updates") continue;
            Assert.Equal(3, Regex.Matches(body, "name=\"unskip\"").Count);
            foreach (var words in new[] { "120 Pakete", "Workshop computer under the stairs", "Proxmox", "Laptop" }) Assert.Contains(words, body);
        }
    }
}
