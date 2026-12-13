using Base.Core;

namespace Rechner.Hosts;

/// <summary>What can be run on a machine through its agent: restart or shut it down (word <c>reboot</c> on the machine), start, stop or restart one of its services (word <c>services</c>). The word of a kind is its route and its name in the history.</summary>
public enum ActionKind { Reboot, Poweroff, Start, Stop, Restart }

public static class ActionKinds
{
    public static string Word(ActionKind kind) => kind switch
    {
        ActionKind.Reboot => "reboot", ActionKind.Poweroff => "poweroff", ActionKind.Start => "start", ActionKind.Stop => "stop", _ => "restart",
    };

    public static ActionKind? Parse(string? word) => word switch
    {
        "reboot" => ActionKind.Reboot, "poweroff" => ActionKind.Poweroff, "start" => ActionKind.Start, "stop" => ActionKind.Stop, "restart" => ActionKind.Restart, _ => null,
    };

    /// <summary>The action of a service (start, stop, restart) needs the name of the unit; a power action has none.</summary>
    public static bool IsService(ActionKind kind) => kind is ActionKind.Start or ActionKind.Stop or ActionKind.Restart;
}

/// <summary>What the page asks of <see cref="RunAction"/>: the kind (<see cref="ActionKinds.Word"/>), the machine and, for a service, its unit name (as the agent lists it, with <c>.service</c>).</summary>
public sealed record ActionInput(string? What, string? Host, string? Unit)
{
    /// <summary>The unit names a systemd service the way the agent does (letters, digits and <c>:_.@-</c>, at most 100, ending in <c>.service</c>, not starting with a dash); the agent checks it again against the list it reports.</summary>
    public static bool UnitOk(string? unit) => unit is { Length: > 8 and <= 100 } && unit.EndsWith(".service", StringComparison.Ordinal) && unit[0] != '-' && unit.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '_' or '.' or '@' or '-');

    public Error? Check()
    {
        var v = new Validator();
        if (ActionKinds.Parse(What) is not { } kind) v.Fail("what", Validator.NotValid);
        else if (ActionKinds.IsService(kind) ? !UnitOk(Unit) : Unit is { Length: > 0 }) v.Fail("unit", Validator.NotValid);
        if (string.IsNullOrWhiteSpace(Host) || Host.Length > 40) v.Fail("host", Validator.Required);
        return v.Error;
    }
}

/// <summary>One line of the history: what was run on which machine (its name then), when, and how it ended (<c>ok</c> or the word of the <see cref="HostProblem"/> in lower case).</summary>
public sealed record ActionRow(Guid Id, string HostId, string HostName, ActionKind Kind, string Target, DateTimeOffset Started, string Result)
{
    public bool Ok => Result == ActionLog.Ok;
}

/// <summary>What the page needs to ask before the button: the machine as the person sees it (its name), why it cannot be asked now (<see cref="Problem"/>: JulOS, or the machine has no agent or is off), what is to be done and, for a service, its unit.</summary>
public sealed record ActionTarget(HostSummary? Host, HostProblem Problem, ActionKind Kind, string Unit);

/// <summary>How an action ended: <see cref="HostProblem.None"/> when the agent did it (or took it on, a restart of the machine answers before it goes down), else the word of what stopped it. The history keeps <see cref="Word"/>.</summary>
public sealed record ActionOutcome(HostProblem Problem = HostProblem.None)
{
    public bool Ok => Problem == HostProblem.None;

    public string Word => Ok ? ActionLog.Ok : Problem.ToString().ToLowerInvariant();
}
