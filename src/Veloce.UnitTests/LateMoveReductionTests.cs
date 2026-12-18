using ChessLite;
using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class LateMoveReductionTests
{
    private const string StartPosition = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
    private const int SearchDepth = 8;

    [Test]
    public async Task FindBestMove_WhenQuietMovesHaveWorseHistory_ReducesThemMoreAndSearchesFewerNodes()
    {
        var withFailingHistory = NodesWithButterflyHistory(-QuietHistory.MaxScore);
        var withoutHistory = NodesWithButterflyHistory(0);
        var withSucceedingHistory = NodesWithButterflyHistory(QuietHistory.MaxScore);

        await Assert.That(withFailingHistory).IsLessThan(withoutHistory);
        await Assert.That(withoutHistory).IsLessThan(withSucceedingHistory);
    }

    private static long NodesWithButterflyHistory(int score)
    {
        var worker = new SearchWorker(new TranspositionTable(), threadNumber: 0);
        var game = new Game(Fen.Parse(StartPosition));
        foreach (var move in QuietMovesWithinTwoPlies(game))
        {
            worker.History.Update(move, score, PieceTo.None, PieceTo.None);
        }

        using var deadline = new SearchDeadline(CancellationToken.None);
        var network = Network.Load(new MemoryStream(TestNetworks.MaterialFile()));
        return worker.FindBestMove(game, network, new SearchLimits(Depth: SearchDepth), SearchTablebases.None, deadline, reporting: null).Nodes;
    }

    private static HashSet<Move> QuietMovesWithinTwoPlies(Game game)
    {
        var quiets = new HashSet<Move>();
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        Span<Move> replies = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.Position.WriteLegalMoves(moves);
        for (var i = 0; i < moveCount; i++)
        {
            AddQuiet(quiets, moves[i]);
            game.MakeMoveUnchecked(moves[i]);
            var replyCount = game.Position.WriteLegalMoves(replies);
            for (var j = 0; j < replyCount; j++)
            {
                AddQuiet(quiets, replies[j]);
            }

            game.UndoMove();
        }

        return quiets;
    }

    private static void AddQuiet(HashSet<Move> quiets, Move move)
    {
        if (!move.IsCapture)
        {
            quiets.Add(move);
        }
    }
}
