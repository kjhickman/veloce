namespace Veloce.Engine;

public sealed record SearchReporting(Action<SearchReport> OnReport)
{
    public TimeSpan ProgressDelay { get; init; } = TimeSpan.FromSeconds(1);

    internal TimeProvider Clock { get; init; } = TimeProvider.System;
}
