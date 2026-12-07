using System.Globalization;
using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Uci.Commands;

internal enum BestMoveDelivery
{
    OnCompletion,
    OnStop,
}

internal abstract record GoRequest
{
    private GoRequest() { }

    public sealed record Perft(int Depth) : GoRequest;
    public sealed record Search(SearchLimits Limits, BestMoveDelivery Delivery, bool NoLegalSearchMoves = false) : GoRequest;
    public sealed record Ponder(Search OnPonderHit) : GoRequest;
}

internal static class GoCommand
{
    private const int DefaultMovesToGo = 30;
    private const long MaxTimeSpanMilliseconds = long.MaxValue / TimeSpan.TicksPerMillisecond;

    private static readonly HashSet<string> GoKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "searchmoves", "ponder", "wtime", "btime", "winc", "binc", "movestogo", "depth", "nodes", "mate", "movetime", "infinite", "perft",
    };

    private readonly record struct Clock(long? RemainingMilliseconds, long IncrementMilliseconds);
    private readonly record struct ResolvedTime(TimeBudget? Budget, bool ManagedByClock);

    public static async ValueTask HandleAsync(VeloceEngine engine, SearchSession session, UciWriter output, int moveOverheadMilliseconds, string[] commandParts)
    {
        Span<Move> legalMoves = stackalloc Move[218];
        var legalMoveCount = engine.WriteLegalMoves(legalMoves);
        var request = Parse(commandParts, engine.WhiteToMove, moveOverheadMilliseconds, legalMoves[..legalMoveCount]);
        if (request is GoRequest.Search { NoLegalSearchMoves: true } or GoRequest.Ponder { OnPonderHit.NoLegalSearchMoves: true })
        {
            output.WriteLine(UciFormatting.FormatInfoString("no legal searchmoves, searching all moves"));
        }

        switch (request)
        {
            case GoRequest.Perft(var depth):
                await session.StopAsync();
                WritePerft(engine, output, depth);
                break;

            case GoRequest.Ponder(var onPonderHit):
                await session.StartAsync(onPonderHit.Limits with { Depth = null, Time = null }, waitForStop: true);
                session.PendingPonderHit = (onPonderHit.Limits, onPonderHit.Delivery == BestMoveDelivery.OnStop);
                break;

            case GoRequest.Search(var limits, var delivery, _):
                await session.StartAsync(limits, waitForStop: delivery == BestMoveDelivery.OnStop);
                break;
        }
    }

    internal static GoRequest Parse(string[] commandParts, bool whiteToMove, int moveOverheadMilliseconds, ReadOnlySpan<Move> legalMoves)
    {
        var infinite = false;
        var ponder = false;
        int? depth = null;
        int? mate = null;
        Clock whiteClock = default;
        Clock blackClock = default;
        long? moveTime = null;
        var movesToGo = DefaultMovesToGo;
        long? nodeLimit = null;
        HashSet<string>? searchMoveTokens = null;

        for (var i = 1; i < commandParts.Length; i++)
        {
            var parameter = commandParts[i];
            if (IsToken(parameter, "infinite"))
            {
                infinite = true;
                continue;
            }

            if (IsToken(parameter, "ponder"))
            {
                ponder = true;
                continue;
            }

            if (IsToken(parameter, "searchmoves"))
            {
                while (i + 1 < commandParts.Length && !GoKeywords.Contains(commandParts[i + 1]))
                {
                    (searchMoveTokens ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(commandParts[++i]);
                }

                continue;
            }

            if (i + 1 >= commandParts.Length)
            {
                break;
            }

            var value = commandParts[i + 1];

            if (IsToken(parameter, "perft") && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPerft))
            {
                return new GoRequest.Perft(Math.Max(0, parsedPerft));
            }
            else if (IsToken(parameter, "depth") && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDepth))
            {
                depth = Math.Max(1, parsedDepth);
            }
            else if (IsToken(parameter, "mate") && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMate))
            {
                mate = Math.Max(1, parsedMate);
            }
            else if (IsToken(parameter, "movetime") && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMoveTime))
            {
                moveTime = Math.Max(1L, parsedMoveTime);
            }
            else if (IsToken(parameter, "wtime") && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedWhiteTime))
            {
                whiteClock = whiteClock with { RemainingMilliseconds = Math.Max(0L, parsedWhiteTime) };
            }
            else if (IsToken(parameter, "btime") && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedBlackTime))
            {
                blackClock = blackClock with { RemainingMilliseconds = Math.Max(0L, parsedBlackTime) };
            }
            else if (IsToken(parameter, "winc") && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedWhiteIncrement))
            {
                whiteClock = whiteClock with { IncrementMilliseconds = Math.Max(0L, parsedWhiteIncrement) };
            }
            else if (IsToken(parameter, "binc") && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedBlackIncrement))
            {
                blackClock = blackClock with { IncrementMilliseconds = Math.Max(0L, parsedBlackIncrement) };
            }
            else if (IsToken(parameter, "movestogo") && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMovesToGo))
            {
                movesToGo = Math.Max(1, parsedMovesToGo);
            }
            else if (IsToken(parameter, "nodes") && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedNodeLimit))
            {
                nodeLimit = Math.Max(1, parsedNodeLimit);
            }
        }

        List<Move>? searchMoves = null;
        if (searchMoveTokens is not null)
        {
            foreach (var move in legalMoves)
            {
                if (searchMoveTokens.Contains(UciFormatting.FormatMove(move)))
                {
                    (searchMoves ??= []).Add(move);
                }
            }
        }

        var time = ResolveTime(moveTime, whiteToMove ? whiteClock : blackClock, movesToGo, moveOverheadMilliseconds);
        var effectiveDepth = time.ManagedByClock && legalMoves.Length == 1 ? 1 : depth;
        var limits = infinite
            ? new SearchLimits(Nodes: nodeLimit, SearchMoves: searchMoves)
            : new SearchLimits(effectiveDepth, time.Budget, nodeLimit, searchMoves, mate);
        var delivery = infinite || limits is { Depth: null, Time: null, Nodes: null, Mate: null }
            ? BestMoveDelivery.OnStop
            : BestMoveDelivery.OnCompletion;
        var search = new GoRequest.Search(limits, delivery, NoLegalSearchMoves: searchMoveTokens is not null && searchMoves is null);
        return ponder ? new GoRequest.Ponder(search) : search;
    }

    private static void WritePerft(VeloceEngine engine, UciWriter output, int depth)
    {
        var nodes = engine.Perft(depth, (move, moveNodes) =>
        {
            output.WriteLine($"{move}: {moveNodes}");
        });

        output.WriteLine(string.Empty);
        output.WriteLine($"Nodes searched: {nodes}");
    }

    private static ResolvedTime ResolveTime(long? moveTimeMilliseconds, Clock clock, int movesToGo, int moveOverheadMilliseconds)
    {
        if (moveTimeMilliseconds is { } explicitMoveTime)
        {
            return new(TimeBudget.Fixed(ToTimeSpan(explicitMoveTime)), ManagedByClock: false);
        }

        if (clock.RemainingMilliseconds is { } remaining)
        {
            var hard = ToTimeSpan(CalculateMoveTimeMilliseconds(remaining, clock.IncrementMilliseconds, movesToGo, moveOverheadMilliseconds));
            return new(new TimeBudget(TimeSpan.FromTicks(hard.Ticks / 2), hard), ManagedByClock: true);
        }

        return new(null, ManagedByClock: false);
    }

    private static TimeSpan ToTimeSpan(long milliseconds)
    {
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, MaxTimeSpanMilliseconds));
    }

    private static long CalculateMoveTimeMilliseconds(long remainingMilliseconds, long incrementMilliseconds, int movesToGo, int moveOverheadMilliseconds)
    {
        var available = Math.Max(0L, remainingMilliseconds - moveOverheadMilliseconds);
        var reserve = Math.Min(1000L, available / 20);
        var usable = Math.Max(1L, available - reserve);
        var baseTime = usable / Math.Max(1, movesToGo);
        var timeWithIncrement = baseTime + (Int128)incrementMilliseconds * 3 / 4;
        return (long)Int128.Clamp(timeWithIncrement, 1, usable);
    }

    private static bool IsToken(string value, string expected)
    {
        return value.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
