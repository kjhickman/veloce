using System.Collections.Immutable;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Speed;

internal sealed record SpeedPlan(RunId Id, string Kind, LaunchSource Candidate, bool Dirty, LaunchSource? Baseline,
    ImmutableArray<string> CandidateCommits, ImmutableArray<string> BaselineCommits, string Workload, LaunchTarget Target)
{
    public ImmutableArray<string> Render() =>
    [
        $"Launch plan: {Kind} {Id}",
        .. LaunchRows.Sources(Candidate, Dirty, Baseline, CandidateCommits, BaselineCommits),
        LaunchRows.Row("workload", Workload),
        .. Target.Rows()
    ];
}
