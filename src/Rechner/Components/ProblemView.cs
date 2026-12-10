using Base.Ui;
using Rechner.Hosts;

namespace Rechner;

/// <summary>
/// What a page shows in place of its content when the machines cannot be read (<see cref="HostProblem"/>): the base's <see cref="EmptyState"/> in a card, in words that say what is wrong and what the person can do. The problems that are about JulOS
/// lead to its connection page; the others (no agent, off, too old) are about one machine and stay on its page. Every word is a text <c>problem.&lt;word&gt;</c> and <c>problem.&lt;word&gt;_text</c> (I18N-01).
/// </summary>
public static class ProblemView
{
    public static string Word(HostProblem p) => p switch
    {
        HostProblem.NoJulos => "nojulos", HostProblem.NoHosts => "nohosts", HostProblem.NoPerson => "noperson", HostProblem.NotPermitted => "notpermitted", HostProblem.Away => "away",
        HostProblem.NoAgent => "noagent", HostProblem.Offline => "offline", HostProblem.TooOld => "tooold", _ => "unreadable",
    };

    private static string IconOf(HostProblem p) => p switch
    {
        HostProblem.NoJulos or HostProblem.NoHosts => "monitor",
        HostProblem.NoPerson or HostProblem.NotPermitted => "lock",
        HostProblem.Away => "cloud",
        HostProblem.NoAgent => "plug",
        HostProblem.Offline => "power",
        HostProblem.TooOld => "download",
        _ => "alert",
    };

    /// <summary>The words of a problem of one machine's reading: the agent's own refusal (its permission file) is not JulOS's and has no button to the connection.</summary>
    public static IComponent For(HostProblem p, bool ofMachine)
    {
        if (ofMachine && p == HostProblem.NotPermitted) return new Card(null, new EmptyState("lock", "problem.agentdenies", "problem.agentdenies_text"));
        var word = Word(p);
        var action = p is HostProblem.NoJulos or HostProblem.NoPerson or HostProblem.NotPermitted ? "/settings/connections" : null;
        return new Card(null, new EmptyState(IconOf(p), "problem." + word, "problem." + word + "_text", action, action is null ? null : "problem.action_connection", "globe"));
    }
}
