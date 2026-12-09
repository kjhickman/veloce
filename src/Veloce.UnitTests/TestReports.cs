using Veloce.Engine;

namespace Veloce.UnitTests;

internal static class TestReports
{
    public static SearchReporting OnDepthCompleted(Action<SearchResult> onDepthCompleted)
    {
        return new SearchReporting(report =>
        {
            if (report is SearchReport.DepthCompleted completed)
            {
                onDepthCompleted(completed.Result);
            }
        });
    }
}
