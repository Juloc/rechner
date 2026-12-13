using Microsoft.Extensions.DependencyInjection;
using Rechner.Hosts;
using Xunit;

namespace Rechner.Tests;

/// <summary>The rules of the history: the ranges, the folding of rows (pure), and the sampler against the real table.</summary>
public sealed class HistoryTests
{
    static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 34, 20, TimeSpan.Zero);

    static Sample Row(string host, DateTimeOffset at, double cpu, int step = 1, double? temp = null) => new(host, at, step, cpu, cpu / 2, cpu / 10, cpu / 20, 1, 0.5, temp);

    [Theory]
    [InlineData("live", HistoryRange.Live)]
    [InlineData("1h", HistoryRange.Hour)]
    [InlineData("24h", HistoryRange.Day)]
    [InlineData("7d", HistoryRange.Week)]
    public void A_range_has_its_name(string text, HistoryRange range)
    {
        Assert.Equal(range, SampleMath.ParseRange(text));
        Assert.Equal(text, SampleMath.RangeKey(range));
    }

    [Fact]
    public void An_unknown_range_is_none_and_the_spans_are_what_the_switch_says()
    {
        Assert.Null(SampleMath.ParseRange("30d"));
        Assert.Null(SampleMath.ParseRange(null));
        Assert.Equal(TimeSpan.FromHours(1), SampleMath.Span(HistoryRange.Hour));
        Assert.Equal(TimeSpan.FromDays(7), SampleMath.Span(HistoryRange.Week));
    }

    [Fact]
    public void Every_range_has_a_modest_number_of_places()
    {
        foreach (var range in new[] { HistoryRange.Hour, HistoryRange.Day, HistoryRange.Week })
        {
            var places = SampleMath.Span(range).TotalMinutes / SampleMath.BucketMinutes(range);
            Assert.InRange(places, 60, 200);
        }
    }

    [Fact]
    public void A_range_starts_on_the_edge_of_a_bucket_at_or_before_its_span()
    {
        var from = SampleMath.From(HistoryRange.Day, Now);
        Assert.Equal(0, from.Minute % 10);
        Assert.Equal(0, from.Second);
        Assert.InRange(Now - from, TimeSpan.FromHours(24), TimeSpan.FromHours(24) + TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void The_fold_cutoff_is_24_hours_back_on_a_five_minute_edge_and_the_delete_cutoff_7_days()
    {
        var cutoff = SampleMath.FoldCutoff(Now);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 12, 30, 0, TimeSpan.Zero), cutoff);
        Assert.Equal(Now - TimeSpan.FromDays(7), SampleMath.DeleteCutoff(Now));
    }

    [Fact]
    public void Five_minute_rows_are_the_mean_of_their_minutes_per_machine()
    {
        var t = new DateTimeOffset(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        var rows = Enumerable.Range(0, 10).Select(i => Row("a", t.AddMinutes(i), 10 + i)).Concat([Row("b", t.AddMinutes(1), 50)]).ToList();
        var folded = SampleMath.Bucket(rows, 5);
        Assert.Equal(3, folded.Count);
        var first = folded.Single(r => r.HostId == "a" && r.Minute == t);
        Assert.Equal(12, first.Cpu, 6);          // 10..14
        Assert.Equal(6, first.Mem, 6);
        Assert.Equal(5, first.Step);
        Assert.Equal(17, folded.Single(r => r.HostId == "a" && r.Minute == t.AddMinutes(5)).Cpu, 6);   // 15..19
        Assert.Equal(50, folded.Single(r => r.HostId == "b").Cpu, 6);
    }

    [Fact]
    public void A_folded_row_counts_as_many_minutes_as_it_covers()
    {
        var t = new DateTimeOffset(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        var folded = SampleMath.Bucket([Row("a", t, 10, step: 5), Row("a", t.AddMinutes(5), 40, step: 1)], 10);
        var one = Assert.Single(folded);
        Assert.Equal((5 * 10 + 40) / 6.0, one.Cpu, 6);
        Assert.Equal(10, one.Step);
    }

    [Fact]
    public void A_partial_row_weighs_by_the_minutes_it_really_holds()
    {
        var t = new DateTimeOffset(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        var partial = Row("a", t, 10, step: 5) with { Minutes = 2 };       // a 5-minute row made of two minutes only
        var full = Row("a", t.AddMinutes(5), 40, step: 5);
        var hour = Assert.Single(SampleMath.Bucket([partial, full], 60));
        Assert.Equal((2 * 10 + 5 * 40) / 7.0, hour.Cpu, 6);              // not (5 * 10 + 5 * 40) / 10
        Assert.Equal(7, hour.Minutes);

        var five = Assert.Single(SampleMath.Bucket([Row("a", t, 10), Row("a", t.AddMinutes(1), 20), Row("a", t.AddMinutes(2), 30)], 5));
        Assert.Equal(3, five.Minutes);                                      // three minutes of five were there
        Assert.Equal(5, five.Step);
        Assert.Equal(1, SampleMath.Bucket([Row("a", t, 10), Row("a", t, 20)], 1).Single().Minutes);   // readings of one minute are one minute
    }

    [Fact]
    public void Folding_twice_gives_what_folding_once_gives()
    {
        var t = new DateTimeOffset(2026, 3, 9, 0, 0, 0, TimeSpan.Zero);
        var minutes = Enumerable.Range(0, 120).Select(i => Row("a", t.AddMinutes(i), Math.Sin(i) * 20 + 30)).ToList();
        var once = SampleMath.Bucket(minutes, 30);
        var twice = SampleMath.Bucket(SampleMath.Bucket(minutes, 5), 30);
        Assert.Equal(once.Select(r => r.Cpu), twice.Select(r => r.Cpu).ToList(), new Near());
    }

    sealed class Near : IEqualityComparer<double> { public bool Equals(double a, double b) => Math.Abs(a - b) < 1e-9; public int GetHashCode(double d) => 0; }

    [Fact]
    public void The_temperature_is_the_mean_of_the_rows_that_have_one_and_none_when_no_row_has()
    {
        var t = new DateTimeOffset(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(60, SampleMath.Bucket([Row("a", t, 1, temp: 50), Row("a", t.AddMinutes(1), 1), Row("a", t.AddMinutes(2), 1, temp: 70)], 5).Single().Temp);
        Assert.Null(SampleMath.Bucket([Row("a", t, 1), Row("a", t.AddMinutes(1), 1)], 5).Single().Temp);
    }

    [Fact]
    public void Nothing_in_nothing_out_and_the_order_is_by_time()
    {
        Assert.Empty(SampleMath.Bucket([], 5));
        var t = new DateTimeOffset(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        var rows = SampleMath.Bucket([Row("a", t.AddMinutes(20), 1), Row("a", t, 2), Row("a", t.AddMinutes(10), 3)], 5);
        Assert.Equal([t, t.AddMinutes(10), t.AddMinutes(20)], rows.Select(r => r.Minute));
    }

    [Fact]
    public void Labels_are_in_the_zone_of_the_person_and_a_week_names_the_day()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var at = new DateTimeOffset(2026, 3, 9, 23, 30, 0, TimeSpan.Zero);          // 00:30 on the 10th in Berlin
        Assert.Equal("00:30", SampleMath.Label(at, berlin, HistoryRange.Day, "de", false));
        Assert.Equal("10.03. 00:30", SampleMath.Label(at, berlin, HistoryRange.Week, "de", false));
        Assert.Equal("03/10 00:30", SampleMath.Label(at, berlin, HistoryRange.Week, "en", false));
        Assert.Equal("10.03. 00:30", SampleMath.Label(at, berlin, HistoryRange.Hour, "de", true));
    }

    [Fact]
    public void The_stand_in_machines_give_the_same_reading_for_a_minute_and_a_believable_course()
    {
        var m = Now.ToUnixTimeSeconds() / 60;
        Assert.Equal(FakeHosts.SampleAt(FakeHosts.Heim, m), FakeHosts.SampleAt(FakeHosts.Heim, m));
        Assert.Null(FakeHosts.SampleAt(FakeHosts.Win, m));
        var day = Enumerable.Range(0, 1440).Select(i => FakeHosts.SampleAt(FakeHosts.Heim, m - i)!).ToList();
        Assert.All(day, s => Assert.InRange(s.Cpu, 0.5, 100));
        Assert.All(day, s => Assert.InRange(s.Mem, 1, 99));
        Assert.True(day.Max(s => s.Cpu) - day.Min(s => s.Cpu) > 10, "the curve should move");
        Assert.True(day.Select(s => s.Cpu).Distinct().Count() > 300, "the curve should not be flat or stepped");
    }

    // ---- against the table -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_sampler_keeps_the_minute_in_memory_writes_it_when_it_is_over_and_the_page_service_reads_it_back()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var t = new DateTimeOffset(2026, 3, 10, 12, 0, 5, TimeSpan.Zero);

        Assert.Equal(0, await sampler.TickAsync(t, default));
        Assert.Equal(0, await sampler.TickAsync(t.AddSeconds(5), default));
        Assert.Equal(2, sampler.LiveMinute(FakeHosts.Heim).Count);           // still in memory
        Assert.Empty(sampler.LiveMinute(FakeHosts.Win));                       // a machine that is off has no reading
        Assert.Equal(0, await kit.CountSamplesAsync());

        Assert.Equal(3, await sampler.TickAsync(t.AddSeconds(60), default));  // the minute is over: one row for each of the three machines that are on
        Assert.Equal(3, await kit.CountSamplesAsync());
        Assert.Single(sampler.LiveMinute(FakeHosts.Heim));                     // the next minute has begun
    }

    [Theory]
    [InlineData(12, 0, 0, 0, 5)]        // on an edge: the whole interval
    [InlineData(12, 0, 1, 0, 4)]
    [InlineData(12, 0, 4, 900, 0.1)]
    [InlineData(12, 0, 4, 960, 5.04)]   // woke just before the edge: that edge is reached, wait for the next
    [InlineData(12, 0, 4, 949, 0.051)]
    [InlineData(12, 0, 59, 0, 1)]
    public void The_wait_ends_on_the_next_edge_of_the_interval(int hour, int minute, int second, int millisecond, double seconds)
    {
        var now = new DateTimeOffset(2026, 3, 10, hour, minute, second, millisecond, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(seconds), Sampler.UntilEdge(now, Sampler.Fast));
    }

    [Fact]
    public void A_slow_round_waits_only_for_the_rest_of_the_minute()
    {
        var late = new DateTimeOffset(2026, 3, 10, 12, 0, 47, 500, TimeSpan.Zero);          // the round began on the edge and took 47.5 s
        Assert.Equal(TimeSpan.FromSeconds(12.5), Sampler.UntilEdge(late, Sampler.Slow));
        Assert.Equal(Sampler.Slow, Sampler.UntilEdge(new DateTimeOffset(2026, 3, 10, 12, 1, 0, TimeSpan.Zero), Sampler.Slow));
    }

    [Fact]
    public async Task A_first_look_wakes_the_wait_but_a_second_one_does_not()
    {
        var view = new ViewTracker(TimeProvider.System);
        var wait = view.WaitAsync(TimeSpan.FromMinutes(1), default);
        await Task.Delay(50);
        Assert.False(wait.IsCompleted);
        view.Touch();
        await wait.WaitAsync(TimeSpan.FromSeconds(10));               // woken at once, not after a minute

        using var end = new CancellationTokenSource();
        var again = view.WaitAsync(TimeSpan.FromMinutes(1), end.Token);
        view.Touch();                                                  // somebody was looking already: no wake
        await Task.Delay(100);
        Assert.False(again.IsCompleted);
        await end.CancelAsync();                                       // no timer is left running
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => again);
        using var cancel = new CancellationTokenSource();
        var stopped = view.WaitAsync(TimeSpan.FromMinutes(1), cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
    }

    static async Task Exec(AppKit kit, string sql)
    {
        await using var cmd = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>().CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_write_that_fails_keeps_the_finished_minutes_and_the_next_round_writes_them()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var t = new DateTimeOffset(2026, 3, 10, 12, 0, 5, TimeSpan.Zero);
        await sampler.TickAsync(t, default);

        await Exec(kit, "alter table samples rename to samples_away");
        try { await Assert.ThrowsAnyAsync<Exception>(() => sampler.TickAsync(t.AddSeconds(60), default)); }
        finally { await Exec(kit, "alter table samples_away rename to samples"); }
        Assert.Equal(3, sampler.Pending);                                       // the minute is over and not written, but not lost
        Assert.Equal(0, await kit.CountSamplesAsync());

        Assert.Equal(3, await sampler.TickAsync(t.AddSeconds(65), default));    // the next round writes it
        Assert.Equal(3, await kit.CountSamplesAsync());
        Assert.Equal(0, sampler.Pending);
        Assert.Equal(0, await sampler.TickAsync(t.AddSeconds(70), default));    // and only once
    }

    [Fact]
    public async Task A_minute_that_was_finished_twice_after_a_clock_step_is_written_once()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var t = new DateTimeOffset(2026, 3, 10, 12, 0, 5, TimeSpan.Zero);
        await sampler.TickAsync(t, default);
        await Exec(kit, "alter table samples rename to samples_away");
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => sampler.TickAsync(t.AddSeconds(60), default));     // 12:00 finished, not written
            await Assert.ThrowsAnyAsync<Exception>(() => sampler.TickAsync(t, default));                    // the clock went back: 12:01 finished, 12:00 begins again
            await Assert.ThrowsAnyAsync<Exception>(() => sampler.TickAsync(t.AddSeconds(60), default));     // 12:00 finished a second time
        }
        finally { await Exec(kit, "alter table samples_away rename to samples"); }
        Assert.Equal(9, sampler.Pending);

        Assert.Equal(6, await sampler.TickAsync(t.AddSeconds(125), default));      // three machines, two minutes: the doubled minute once
        Assert.Equal(0, sampler.Pending);
        Assert.Equal(1, await kit.CountSamplesAsync("host_id = '" + FakeHosts.Heim + "' and minute = '2026-03-10 12:00:00+00'"));
    }

    [Fact]
    public async Task Flushing_writes_the_minute_in_progress_and_leaves_nothing_in_memory()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var t = new DateTimeOffset(2026, 3, 10, 12, 0, 5, TimeSpan.Zero);
        await sampler.TickAsync(t, default);
        await sampler.TickAsync(t.AddSeconds(5), default);
        Assert.Equal(0, await kit.CountSamplesAsync());

        Assert.Equal(3, await sampler.FlushAsync(default));      // one row per machine that is on, the mean of its two readings
        Assert.Equal(3, await kit.CountSamplesAsync("step = 1 and minute = '2026-03-10 12:00:00+00'"));
        Assert.Empty(sampler.LiveMinute(FakeHosts.Heim));
        Assert.Equal(0, await sampler.FlushAsync(default));
    }

    [Fact]
    public async Task The_sampler_reads_the_union_of_the_machines_of_all_people_each_machine_once()
    {
        const string Mine = "00000000-0000-7000-8000-0000000000c1", SecondSub = "person-sub-0002";
        await using var julos = FakeJulos.Start();
        julos.HostsOf[SecondSub] = $$$"""{"hosts":[{"id":"{{{FakeJulos.Heim}}}","name":"Server","hostname":"s.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo"],"lastSeen":"2026-12-07T10:00:00Z"}},{"id":"{{{Mine}}}","name":"Second box","hostname":"x.example.com","os":"Debian 13","agent":{"online":true,"version":"0.14.0","platform":"linux","kind":"server","caps":["host","sysinfo"],"lastSeen":"2026-12-07T10:00:00Z"}}]}""";
        julos.SetAgent(Mine, "/v1/host/sysinfo", 200, FakeJulos.SysinfoJson);
        var person = new FakePerson();
        person.ByUser[Guid.NewGuid()] = SecondSub;
        await using var kit = await AppKit.StartAsync(background: false, services =>
        {
            services.AddSingleton(new FakeAllowed(false));
            services.AddSingleton<IHubLink>(new FakeLink(julos));
            services.AddSingleton<IHubPerson>(person);
        });
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        await sampler.TickAsync(new DateTimeOffset(2026, 3, 10, 12, 0, 5, TimeSpan.Zero), default);
        Assert.Single(sampler.LiveMinute(FakeJulos.Heim));       // the machine of both people, read once
        Assert.Single(sampler.LiveMinute(Mine));                 // the machine of the second person only
    }

    [Fact]
    public async Task Maintenance_folds_rows_older_than_a_day_deletes_rows_older_than_a_week_and_keeps_the_rest()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var now = new DateTimeOffset(2026, 3, 10, 12, 34, 20, TimeSpan.Zero);
        await kit.WriteSamplesAsync(
        [
            .. Enumerable.Range(0, 60).Select(i => Row("heim", new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero).AddMinutes(i), 10 + i)),     // 2 days old: folded into 12 rows
            .. Enumerable.Range(0, 60).Select(i => Row("heim", SampleMath.FloorTo(now.AddHours(-2), 1).AddMinutes(i), 20)),                   // 2 hours old: stay
            Row("heim", now.AddDays(-8), 1, step: 5),                                                                                            // 8 days old: gone
        ]);
        var before = await kit.CountSamplesAsync();
        Assert.Equal(121, before);

        var (folded, deleted) = await sampler.MaintainAsync(now, default);
        Assert.Equal(60, folded);
        Assert.Equal(1, deleted);
        Assert.Equal(12 + 60, await kit.CountSamplesAsync());
        Assert.Equal(12, await kit.CountSamplesAsync("step = 5"));

        Assert.Equal((0, 0), await sampler.MaintainAsync(now, default));       // a second round has nothing to do
    }

    [Fact]
    public async Task A_folded_row_keeps_the_minutes_it_was_made_of_and_a_minute_row_is_one()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var now = new DateTimeOffset(2026, 3, 10, 12, 34, 20, TimeSpan.Zero);
        var old = new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero);
        await kit.WriteSamplesAsync([Row("heim", old, 10), Row("heim", old.AddMinutes(1), 20), Row("heim", old.AddMinutes(2), 30), Row("heim", old.AddMinutes(5), 1)]);
        Assert.Equal(4, await kit.CountSamplesAsync("minutes = 1"));

        await sampler.MaintainAsync(now, default);
        Assert.Equal(1, await kit.CountSamplesAsync("step = 5 and minutes = 3"));       // minutes 0 to 2 of five
        Assert.Equal(1, await kit.CountSamplesAsync("step = 5 and minutes = 1"));
    }

    [Fact]
    public async Task A_minute_row_that_comes_late_joins_the_folded_row_of_its_bucket()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var sampler = kit.App.Services.GetRequiredService<Sampler>();
        var now = new DateTimeOffset(2026, 3, 10, 12, 34, 20, TimeSpan.Zero);
        var old = new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero);
        await kit.WriteSamplesAsync([Row("heim", old, 10), Row("heim", old.AddMinutes(1), 20), Row("heim", old.AddMinutes(2), 30)]);
        await sampler.MaintainAsync(now, default);
        Assert.Equal(1, await kit.CountSamplesAsync("step = 5 and minutes = 3"));

        await kit.WriteSamplesAsync([Row("heim", old.AddMinutes(3), 100)]);          // late
        Assert.Equal((1, 0), await sampler.MaintainAsync(now, default));
        Assert.Equal(1, await kit.CountSamplesAsync());
        Assert.Equal(1, await kit.CountSamplesAsync("step = 5 and minutes = 4 and abs(cpu - 40) < 1e-9"));      // (3 * 20 + 100) / 4
    }

    [Fact]
    public async Task The_page_shows_the_curve_of_a_range_from_the_table_and_a_sentence_when_there_is_too_little()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var short1 = await (await kit.Client.SendAsync(kit.Get("/leistung?host=heim&range=24h", admin.Token))).Content.ReadAsStringAsync();
        Assert.Contains("rk-later", short1);
        Assert.DoesNotContain("<figure", short1);

        var now = DateTimeOffset.UtcNow;
        await kit.WriteSamplesAsync(Enumerable.Range(1, 90).Select(i => Row("heim", SampleMath.FloorTo(now.AddMinutes(-i), 1), 20 + i % 30)).ToList());
        foreach (var range in new[] { "1h", "24h", "7d" })
        {
            var html = await (await kit.Client.SendAsync(kit.Get($"/leistung?host=heim&range={range}", admin.Token))).Content.ReadAsStringAsync();
            Assert.Contains("<figure", html);
            Assert.DoesNotContain("rk-later", html);
        }
    }
}
