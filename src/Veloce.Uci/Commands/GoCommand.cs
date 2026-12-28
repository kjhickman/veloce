using System.Numerics;
using ChessLite;
using ChessLite.Uci;
using Veloce.Engine;

namespace Veloce.Uci.Commands;

internal abstract record GoRequest
{
    private GoRequest() { }

    public sealed record Perft(int Depth) : GoRequest;
    public sealed record Search(SearchLimits Limits, BestMoveDelivery Delivery, bool NoLegalSearchMoves = false) : GoRequest;
    public sealed record Ponder(Search Request) : GoRequest;
}

internal static class GoCommand
{
    public static async ValueTask HandleAsync(VeloceEngine engine, SearchSession session, UciWriter output, UciOptions options, UciCommand.Go go)
    {
        var request = Parse(go, engine, options);
        if (request is GoRequest.Search { NoLegalSearchMoves: true } or GoRequest.Ponder { Request.NoLegalSearchMoves: true })
        {
            output.Write(new UciMessage.Info { Text = "no legal searchmoves, searching all moves" });
        }

        switch (request)
        {
            case GoRequest.Perft(var depth):
                await session.StopAsync();
                WritePerft(engine, output, depth);
                break;

            case GoRequest.Ponder(var (limits, delivery, _)):
                await session.StartPonderAsync(limits, delivery);
                break;

            case GoRequest.Search(var limits, var delivery, _):
                await session.StartAsync(limits, delivery);
                break;
        }
    }

    internal static GoRequest Parse(UciCommand.Go go, VeloceEngine engine, UciOptions options)
    {
        if (go.Perft is { } perftDepth)
        {
            return new GoRequest.Perft(Math.Max(0, perftDepth));
        }

        var nodes = AtLeastOne(go.Nodes);
        var searchMoves = LegalSearchMoves(go, engine);
        var limits = go.Infinite
            ? new SearchLimits(Nodes: nodes, SearchMoves: searchMoves, MultiPv: options.MultiPv)
            : new SearchLimits(AtLeastOne(go.Depth), Time(go, engine, options), nodes, searchMoves, AtLeastOne(go.Mate), options.MultiPv);
        var delivery = go.Infinite || limits is { Depth: null, Time: null, Nodes: null, Mate: null }
            ? BestMoveDelivery.OnStop
            : BestMoveDelivery.OnCompletion;
        var search = new GoRequest.Search(limits, delivery, NoLegalSearchMoves: go.SearchMoves.Count > 0 && searchMoves is null);
        return go.Ponder ? new GoRequest.Ponder(search) : search;
    }

    private static TimeBudget? Time(UciCommand.Go go, VeloceEngine engine, UciOptions options)
    {
        if (AtLeastOne(go.MoveTimeMilliseconds) is { } moveTime)
        {
            return TimeBudget.Fixed.FromMilliseconds(moveTime);
        }

        var (remaining, increment) = engine.Game.Position.SideToMove == PlayerColor.White
            ? (go.WhiteTimeMilliseconds, go.WhiteIncrementMilliseconds)
            : (go.BlackTimeMilliseconds, go.BlackIncrementMilliseconds);
        return remaining is { } milliseconds
            ? TimeBudget.Clock.Allocate(milliseconds, increment ?? 0, go.MovesToGo, options.MoveOverheadMilliseconds, options.Ponder)
            : null;
    }

    private static List<Move>? LegalSearchMoves(UciCommand.Go go, VeloceEngine engine)
    {
        List<Move>? moves = null;
        foreach (var text in go.SearchMoves)
        {
            if (engine.Game.Position.TryParseUciMove(text, engine.Chess960, out var move))
            {
                (moves ??= []).Add(move);
            }
        }

        return moves;
    }

    private static T? AtLeastOne<T>(T? value) where T : struct, INumber<T>
    {
        return value is { } number ? T.Max(T.One, number) : null;
    }

    private static void WritePerft(VeloceEngine engine, UciWriter output, int depth)
    {
        var nodes = engine.Perft(depth, (move, moveNodes) =>
        {
            output.WriteLine($"{UciFormatting.FormatMove(move, engine.Chess960)}: {moveNodes}");
        });

        output.WriteLine(string.Empty);
        output.WriteLine($"Nodes searched: {nodes}");
    }
}
