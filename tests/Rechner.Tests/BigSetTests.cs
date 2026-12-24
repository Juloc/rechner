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

    [Fact]
    public async Task The_columns_of_a_share_are_as_high_as_the_share_and_those_of_the_net_fill_to_its_highest()
    {
        await using var kit = await AppKit.StartAsync(background: false, services => services.AddSingleton(new FakeSet(false, Fleet: true)));
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var body = await (await kit.Client.SendAsync(kit.Get("/", admin.Token))).Content.ReadAsStringAsync();
        // processor, memory, disks, net: the heights of each graph beside the values its table says
        var graphs = Regex.Matches(body, "(?s)<div class=\"number-spark\">(.*?)</table>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(4, graphs.Count);
        foreach (var graph in graphs.Take(3))
        {
            var said = Regex.Matches(graph, "<td>([0-9.,]+)").Select(m => double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture)).ToList();
            var high = Regex.Matches(graph, "sp-v-([0-9]+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
            Assert.NotEmpty(said);
            Assert.Equal(said.Count, high.Count);
            for (var i = 0; i < said.Count; i++) Assert.InRange(high[i], said[i] - 1, said[i] + 1);
        }
        Assert.Contains("sp-v-100", graphs[3]);
    }
}
