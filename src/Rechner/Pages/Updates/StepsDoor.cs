using System.Text;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Files;
using Rechner.Hosts;

namespace Rechner.Updates;

/// <summary>
/// <c>GET /updates/{id}/steps</c>: the timeline of one update as JSON (<see cref="StepTimelineView.ToJson"/>) in the person's words, after the session, the permission and the person's own list were checked. The browser asks only this server.
/// A job that cannot be read now answers 409 so the page asks again and keeps what it shows.
/// </summary>
public static class StepsDoor
{
    public static Task<IResult> Answer(HttpContext ctx, string id) => FileAnswer.GuardedAsync(ctx, RechnerPermissions.Read, async (scope, caller) =>
    {
        var read = ctx.RequestServices.GetRequiredService<ReadUpdate>();
        var result = await scope.Run(read, new UpdateDetailQuery(id), ctx.RequestAborted);
        if (!result.Ok) return result.Error!;
        if (result.Value.Row is not { } row) return result.Value is { Source: UpdateProblem.None, Problem: HostProblem.None } ? Error.NotFound() : Error.Conflict("upd.away", "The update cannot be read now.");
        // the system packages have steps only while and after an install
        if (row.Kind == BoardRow.System && row.Job is null) return Error.NotFound();
        if (row.State != UpdateStates.Ready && row.Job is null) return Error.Conflict("upd.away", "The update cannot be read now.");
        var texts = ctx.RequestServices.GetRequiredService<TextCatalog>().For(caller.Language, ctx.Request.Headers.AcceptLanguage.ToString());
        var view = BoardRules.Timeline(row, row.Job, new Words(texts), ctx.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
        return FileAnswer.Bytes(Encoding.UTF8.GetBytes(view.ToJson()), "application/json");
    });
}
