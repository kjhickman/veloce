using System.Globalization;
using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Uci.Commands;

internal abstract record GoRequest
{
    private GoRequest() { }

    public sealed record Perft(int Depth) : GoRequest;
    public sealed record Search(SearchLimits Limits, BestMoveDelivery Delivery, bool NoLegalSearchMoves = false) : GoRequest;
    public sealed record Ponder(Search OnPonderHit) : GoRequest;
}

internal static class GoCommand
{
    private const int DefaultMovesToGo = 20;
    private const long MaxTimeSpanMilliseconds = long.MaxValue / TimeSpan.TicksPerMillisecond;

    private readonly record struct Clock(long? RemainingMilliseconds, long IncrementMilliseconds);

    public static async ValueTask HandleAsync(VeloceEngine engine, SearchSession session, UciWriter output, UciOptions options, string[] commandParts)
    {
        var request = Parse(commandParts, engine, options);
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
                await session.StartPonderAsync(onPonderHit.Limits, onPonderHit.Delivery);
                break;

            case GoRequest.Search(var limits, var delivery, _):
                await session.StartAsync(limits, delivery);
                break;
        }
    }

    internal static GoRequest Parse(string[] commandParts, VeloceEngine engine, UciOptions options)
    {
        var infinite = false;
        var ponder = false;
        int? depth = null;
        int? mate = null;
        long? whiteTime = null;
        long? blackTime = null;
        long whiteIncrement = 0;
        long blackIncrement = 0;
        long? moveTime = null;
        var movesToGo = DefaultMovesToGo;
        long? nodeLimit = null;
        var collectingSearchMoves = false;
        var hasSearchMoveTokens = false;
        List<Move>? searchMoves = null;

        for (var i = 1; i < commandParts.Length; i++)
        {
            var token = commandParts[i].ToLowerInvariant();
            var value = i + 1 < commandParts.Length ? commandParts[i + 1] : null;
            switch (token)
            {
                case "searchmoves":
                    collectingSearchMoves = true;
                    continue;
                case "infinite":
                    infinite = true;
                    break;
                case "ponder":
                    ponder = true;
                    break;
                case "perft":
                    if (ReadInt(value, min: 0) is { } perftDepth)
                    {
                        return new GoRequest.Perft(perftDepth);
                    }

                    break;
                case "depth":
                    depth = ReadInt(value, min: 1) ?? depth;
                    break;
                case "mate":
                    mate = ReadInt(value, min: 1) ?? mate;
                    break;
                case "movetime":
                    moveTime = ReadLong(value, min: 1) ?? moveTime;
                    break;
                case "wtime":
                    whiteTime = ReadLong(value, min: 0) ?? whiteTime;
                    break;
                case "btime":
                    blackTime = ReadLong(value, min: 0) ?? blackTime;
                    break;
                case "winc":
                    whiteIncrement = ReadLong(value, min: 0) ?? whiteIncrement;
                    break;
                case "binc":
                    blackIncrement = ReadLong(value, min: 0) ?? blackIncrement;
                    break;
                case "movestogo":
                    movesToGo = ReadInt(value, min: 1) ?? movesToGo;
                    break;
                case "nodes":
                    nodeLimit = ReadLong(value, min: 1) ?? nodeLimit;
                    break;
                default:
                    if (collectingSearchMoves)
                    {
                        hasSearchMoveTokens = true;
                        if (engine.TryParseUciMove(token, out var searchMove))
                        {
                            (searchMoves ??= []).Add(searchMove);
                        }
                    }

                    continue;
            }

            collectingSearchMoves = false;
        }

        Span<Move> legalMoves = stackalloc Move[218];
        var hasOnlyMove = engine.WriteLegalMoves(legalMoves) == 1;
        var clock = engine.WhiteToMove ? new Clock(whiteTime, whiteIncrement) : new Clock(blackTime, blackIncrement);
        var time = ResolveTime(moveTime, clock, movesToGo, options.MoveOverheadMilliseconds);
        var effectiveDepth = time is TimeBudget.Clock && hasOnlyMove ? 1 : depth;
        var limits = infinite
            ? new SearchLimits(Nodes: nodeLimit, SearchMoves: searchMoves, MultiPv: options.MultiPv)
            : new SearchLimits(effectiveDepth, time, nodeLimit, searchMoves, mate, options.MultiPv);
        var delivery = infinite || limits is { Depth: null, Time: null, Nodes: null, Mate: null }
            ? BestMoveDelivery.OnStop
            : BestMoveDelivery.OnCompletion;
        var search = new GoRequest.Search(limits, delivery, NoLegalSearchMoves: hasSearchMoveTokens && searchMoves is null);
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

    private static TimeBudget? ResolveTime(long? moveTimeMilliseconds, Clock clock, int movesToGo, int moveOverheadMilliseconds)
    {
        if (moveTimeMilliseconds is { } explicitMoveTime)
        {
            return new TimeBudget.Fixed(ToTimeSpan(explicitMoveTime));
        }

        if (clock.RemainingMilliseconds is { } remaining)
        {
            var hard = ToTimeSpan(CalculateMoveTimeMilliseconds(remaining, clock.IncrementMilliseconds, movesToGo, moveOverheadMilliseconds));
            return new TimeBudget.Clock(TimeSpan.FromTicks(hard.Ticks / 2), hard);
        }

        return null;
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

    private static int? ReadInt(string? token, int min)
    {
        return int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Max(min, value) : null;
    }

    private static long? ReadLong(string? token, long min)
    {
        return long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Max(min, value) : null;
    }
}
