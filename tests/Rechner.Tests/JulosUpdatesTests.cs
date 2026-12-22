using System.Net;
using System.Text;

namespace Rechner.Tests;

/// <summary>The client of JulOS's updates door: what it sends, what it keeps of an answer and how every failure reads. Against the made-up JulOS on a loopback port and, for broken answers, a handler in memory.</summary>
public sealed class JulosUpdatesTests : IAsyncLifetime
{
    FakeJulos _julos = null!;
    FakeLink _link = null!;
    JulosUpdates _client = null!;

    public ValueTask InitializeAsync()
    {
        _julos = FakeJulos.Start();
        _link = new FakeLink(_julos);
        _client = new JulosUpdates(_link);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _julos.DisposeAsync();
    }

    sealed class Answering(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public async Task The_list_is_read_with_the_key_and_the_person()
    {
        var list = await _client.List(FakeJulos.Sub);
        Assert.Equal(Rechner.Updates.UpdateProblem.None, list.Problem);
        Assert.Equal(["julos", "app:todo", "app:notes", "agent:" + FakeJulos.Heim], list.Items.Select(i => i.Id));
        Assert.False(list.Items[0].Startable);
        Assert.True(list.Items[2].Startable);                     // the door says nothing: true
        Assert.Equal(48210, list.Items[3].SizeBytes);
        Assert.NotNull(list.CheckedAt);
        var seen = Assert.Single(_julos.Requests);
        Assert.Equal((FakeJulos.Sub, true), (seen.Person, seen.KeyOk));
    }

    [Fact]
    public async Task Notes_and_seconds_are_taken_when_they_come()
    {
        _julos.UpdatesList = FakeJulos.DefaultUpdates.Replace("\"app\":\"todo\",", "\"app\":\"todo\",\"notes\":[\"One\",7,\"Two\"],\"seconds\":90,");
        var todo = (await _client.List(FakeJulos.Sub)).Items.Single(i => i.Id == "app:todo");
        Assert.Equal(["One", "Two"], todo.Notes!);
        Assert.Equal(90, todo.Seconds);
        Assert.All((await _client.List(FakeJulos.Sub)).Items.Where(i => i.Id != "app:todo"), i => Assert.True(i is { Notes: null, Seconds: null }));
    }

    [Fact]
    public async Task A_missing_right_and_an_older_JulOS_read_the_same()
    {
        _link.Key = "wrong";
        Assert.Equal(Rechner.Updates.UpdateProblem.NoRight, (await _client.List(FakeJulos.Sub)).Problem);
        _link.Key = FakeJulos.Key;
        _julos.UpdatesList = null;
        Assert.Equal(Rechner.Updates.UpdateProblem.NoRight, (await _client.List(FakeJulos.Sub)).Problem);
    }

    [Fact]
    public async Task An_unknown_person_no_person_and_no_answer()
    {
        Assert.Equal(Rechner.Updates.UpdateProblem.NoPerson, (await _client.List("somebody-else")).Problem);
        Assert.Equal(Rechner.Updates.UpdateProblem.NoPerson, (await _client.List(null)).Problem);
        _link.BaseUrl = "http://127.0.0.1:1";
        Assert.Equal(Rechner.Updates.UpdateProblem.Away, (await _client.List(FakeJulos.Sub)).Problem);
        _link.BaseUrl = "http://julos.example.com";                                    // never the key over plain http to the outside
        Assert.Equal(Rechner.Updates.UpdateProblem.Away, (await _client.List(FakeJulos.Sub)).Problem);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"items":5}""")]
    [InlineData("[]")]
    public async Task A_broken_answer_is_no_answer(string body)
    {
        using var client = new JulosUpdates(_link, new Answering(HttpStatusCode.OK, body));
        Assert.Equal(Rechner.Updates.UpdateProblem.Away, (await client.List(FakeJulos.Sub)).Problem);
        Assert.Null(await client.Job(FakeJulos.Sub, Guid.Parse(FakeJulos.JobId)));
        Assert.Equal("failed", (await client.Start(FakeJulos.Sub, "app:todo")).Refusal);
    }

    [Fact]
    public async Task An_oversized_answer_is_no_answer()
    {
        using var client = new JulosUpdates(_link, new Answering(HttpStatusCode.OK, "{\"items\":[],\"x\":\"" + new string('a', HubHttp.MaxBody) + "\"}"));
        Assert.Equal(Rechner.Updates.UpdateProblem.Away, (await client.List(FakeJulos.Sub)).Problem);
    }

    [Fact]
    public async Task An_entry_that_is_no_entry_is_left_out()
    {
        _julos.UpdatesList = """
            {"items":[
              {"id":"app:../x","kind":"app","machine":"JulOS","name":"Bad","to":"1","state":"ready"},
              {"id":"system:abc","kind":"app","machine":"JulOS","name":"Bad","to":"1","state":"ready"},
              {"id":"app:a","kind":"other","machine":"JulOS","name":"Bad","to":"1","state":"ready"},
              {"id":"app:b","kind":"app","machine":"JulOS","name":"Bad","to":"1","state":"asleep"},
              7,
              {"id":"app:todo","kind":"app","machine":"JulOS","name":"Todo","to":"2","state":"ready"},
              {"id":"app:todo","kind":"app","machine":"JulOS","name":"Again","to":"2","state":"ready"}
            ],"checkedAt":null}
            """;
        var item = Assert.Single((await _client.List(FakeJulos.Sub)).Items);
        Assert.Equal("Todo", item.Name);
    }

    [Theory]
    [InlineData(409, "not_yet")]
    [InlineData(409, "running")]
    [InlineData(409, "current")]
    [InlineData(409, "too_old")]
    [InlineData(409, "install_busy")]
    [InlineData(409, "not_installed")]
    [InlineData(409, "exists")]
    [InlineData(502, "unreachable")]
    [InlineData(502, "docker_unreachable")]
    [InlineData(502, "docker_not_connected")]
    [InlineData(503, "no_file")]
    [InlineData(404, "not_found")]
    [InlineData(404, "unknown_person")]
    [InlineData(400, "bad_request")]
    public async Task Every_refusal_keeps_its_code(int status, string code)
    {
        _julos.StartFails["app:todo"] = (status, code);
        Assert.Equal(code, (await _client.Start(FakeJulos.Sub, "app:todo")).Refusal);
    }

    [Fact]
    public async Task A_start_answers_the_job_and_an_unknown_code_is_failed()
    {
        var started = await _client.Start(FakeJulos.Sub, "app:todo");
        Assert.Equal(Guid.Parse(FakeJulos.JobId), started.JobId);
        _julos.StartFails["app:todo"] = (409, "something_new");
        Assert.Equal("failed", (await _client.Start(FakeJulos.Sub, "app:todo")).Refusal);
        _link.Key = "wrong";
        Assert.Equal("not_permitted", (await _client.Start(FakeJulos.Sub, "app:todo")).Refusal);
    }

    [Fact]
    public async Task A_job_has_the_five_steps_or_is_none()
    {
        var job = (await _client.Job(FakeJulos.Sub, Guid.Parse(FakeJulos.JobId)))!;
        Assert.Equal(BoardRules.StepKeys, job.Steps.Select(s => s.Key));
        Assert.Null(job.Outcome);
        Assert.Equal(0.5, job.Fraction);
        _julos.Job = FakeJulos.JobJson("running", "running").Replace("\"backup\"", "\"other\"");
        Assert.Null(await _client.Job(FakeJulos.Sub, Guid.Parse(FakeJulos.JobId)));
    }
}
