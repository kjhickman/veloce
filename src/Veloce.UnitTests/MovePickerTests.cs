using ChessLite;
using ChessLite.Parsing;
using TUnit.Assertions.Enums;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class MovePickerTests
{
    private const int Ply = 3;

    private enum Band
    {
        LosingCapture,
        Quiet,
        Killer,
        WinningCapture,
        TableMove,
    }

    [Test]
    public async Task TryPick_YieldsEveryLegalMoveOnceInBandOrder()
    {
        foreach (var scenario in Scenarios(new Random(136), trialsPerSeed: 40))
        {
            var picks = DrainSearch(scenario);
            var moves = picks.Select(pick => pick.Move).ToArray();

            await Assert.That(moves.Distinct().Count()).IsEqualTo(moves.Length);
            await Assert.That(moves).IsEquivalentTo(scenario.LegalMoves);
            await Assert.That(picks.Select(pick => pick.PickedCount)).IsEquivalentTo(Enumerable.Range(1, picks.Length), CollectionOrdering.Matching);
            await Assert.That(IsNonIncreasing(moves.Select(scenario.SearchRank))).IsTrue();
        }
    }

    [Test]
    public async Task TryPick_InAPositionWithTheMostLegalMoves_FillsTheBufferAndYieldsThemAll()
    {
        var game = new Game(Fen.Parse(SeedPositions.MostLegalMoves));

        var picks = DrainSearch(new Scenario(game, new QuietHistory(), PlyStack.Create(), Move.NullMove));

        await Assert.That(picks.Length).IsEqualTo(MovePicker.Capacity);
        await Assert.That(picks.Select(pick => pick.Move)).IsEquivalentTo(game.Position.GetLegalMoves());
    }

    [Test]
    public async Task TryPick_InQuiescenceOutOfCheck_YieldsOnlyCapturesThatPassSeeByVictimThenAttacker()
    {
        foreach (var scenario in Scenarios(new Random(137), trialsPerSeed: 12).Where(scenario => !scenario.Game.Position.IsInCheck()))
        {
            var moves = DrainQuiescence(scenario.Game).Select(pick => pick.Move).ToArray();
            var expected = scenario.LegalMoves.Where(move => move.IsCapture && StaticExchange.SeeGe(scenario.Game.Position, move, 0));

            await Assert.That(moves).IsEquivalentTo(expected);
            await Assert.That(IsNonIncreasing(moves.Select(scenario.QuiescenceRank))).IsTrue();
        }
    }

    [Test]
    public async Task TryPick_InQuiescenceInCheck_YieldsEveryEvasionWithLosingCapturesLast()
    {
        foreach (var scenario in Scenarios(new Random(138), trialsPerSeed: 12).Where(scenario => scenario.Game.Position.IsInCheck()))
        {
            var moves = DrainQuiescence(scenario.Game).Select(pick => pick.Move).ToArray();

            await Assert.That(moves).IsEquivalentTo(scenario.LegalMoves);
            await Assert.That(IsNonIncreasing(moves.Select(scenario.QuiescenceRank))).IsTrue();
        }
    }

    [Test]
    public async Task TryPick_InQuiescenceInCheck_OrdersWinningCaptureThenQuietsThenLosingCapture()
    {
        var game = new Game(Fen.Parse(SeedPositions.CheckWithEveryEvasionKind));

        var order = DrainQuiescence(game).Select(pick => pick.Move.ToString()).ToArray();

        await Assert.That(order[0]).IsEqualTo("b3c5");
        await Assert.That(order[1..^1]).IsEquivalentTo(new[] { "g1h1", "b3d4", "c1e3", "f1f2" });
        await Assert.That(order[^1]).IsEqualTo("c1c5");
    }

    [Test]
    [Arguments(SeedPositions.Checkmate)]
    [Arguments(SeedPositions.Stalemate)]
    public async Task TryPick_WithNoLegalMove_YieldsNothingAndCountsZero(string fen)
    {
        var game = new Game(Fen.Parse(fen));
        var plies = PlyStack.Create();
        plies.StoreKiller(Ply, TestMoves.Find(new Game(), "e2e4"));
        var scenario = new Scenario(game, new QuietHistory(), plies, Move.NullMove);

        await Assert.That(DrainSearch(scenario)).IsEmpty();
        await Assert.That(SearchAttemptsAfterExhaustion(scenario)[0].PickedCount).IsEqualTo(0);
        await Assert.That(DrainQuiescence(game)).IsEmpty();
        await Assert.That(QuiescenceAttemptsAfterExhaustion(game)[0].PickedCount).IsEqualTo(0);
    }

    [Test]
    public async Task TryPick_AfterExhaustion_KeepsReturningFalseWithNullMoveAndAnUnchangedPickedCount()
    {
        foreach (var scenario in Scenarios(new Random(139), trialsPerSeed: 4))
        {
            var afterSearch = new Attempt(false, Move.NullMove, scenario.LegalMoves.Length);
            var afterQuiescence = new Attempt(false, Move.NullMove, DrainQuiescence(scenario.Game).Length);

            await Assert.That(SearchAttemptsAfterExhaustion(scenario)).IsEquivalentTo(Enumerable.Repeat(afterSearch, 3));
            await Assert.That(QuiescenceAttemptsAfterExhaustion(scenario.Game)).IsEquivalentTo(Enumerable.Repeat(afterQuiescence, 3));
        }
    }

    [Test]
    public async Task TryPick_OnADefaultPicker_ReturnsFalse()
    {
        await Assert.That(DefaultPickerPicks()).IsFalse();
    }

    [Test]
    public async Task TryPick_ReturnsTheTableMoveFirstWithoutWritingTheBuffer()
    {
        var game = new Game(Fen.Parse("r1bqkb1r/pppp1ppp/2n2n2/4p3/2B1P3/5N2/PPPP1PPP/RNBQK2R w KQkq - 4 4"));
        var tableMove = TestMoves.Find(game, "f3e5");
        var untouched = new ScoredMove { Move = Move.NullMove, Score = 12_345 };
        var buffer = new ScoredMove[MovePicker.Capacity];
        Array.Fill(buffer, untouched);

        var first = FirstPickInto(game, buffer, tableMove);

        await Assert.That(first).IsEqualTo(tableMove);
        await Assert.That(buffer.All(entry => entry.Move == untouched.Move && entry.Score == untouched.Score)).IsTrue();
    }

    [Test]
    public async Task TryPick_YieldsAKillerThatIsAQuietPromotionOnceAheadOfTheOtherQuiets()
    {
        var game = new Game(Fen.Parse(SeedPositions.CastlesEnPassantAndPromotions));
        var promotion = TestMoves.Find(game, "g7g8n");
        var plies = PlyStack.Create();
        plies.StoreKiller(Ply, promotion);

        var order = DrainSearch(new Scenario(game, new QuietHistory(), plies, Move.NullMove)).Select(pick => pick.Move).ToArray();

        await Assert.That(order.Count(move => move == promotion)).IsEqualTo(1);
        await Assert.That(order.TakeWhile(move => move != promotion).All(move => move.IsCapture)).IsTrue();
    }

    [Test]
    public async Task TryPick_OrdersWinningCaptureFirstAndLosingCaptureAfterQuietsWithMinimumHistory()
    {
        var game = new Game(Fen.Parse(SeedPositions.WinningAndLosingCapture));
        var quietMoves = game.Position.GetLegalMoves().Where(move => !move.IsCapture).ToArray();
        var previous = PieceTo.Of(quietMoves[0]);
        var beforePrevious = PieceTo.Of(quietMoves[1]);
        var history = new QuietHistory();
        foreach (var move in quietMoves)
        {
            history.Update(move, -QuietHistory.MaxScore, previous, beforePrevious);
        }

        var plies = PlyStack.Create();
        plies.SetMoveLeadingTo(Ply - 1, beforePrevious);
        plies.SetMoveLeadingTo(Ply, previous);

        var order = DrainSearch(new Scenario(game, history, plies, Move.NullMove)).Select(pick => pick.Move.ToString()).ToArray();

        await Assert.That(order[0]).IsEqualTo("e4d5");
        await Assert.That(order[^1]).IsEqualTo("d1d5");
    }

    [Test]
    public async Task TryPick_OrdersAKingCaptureAfterACaptureByALesserPiece()
    {
        var game = new Game(Fen.Parse("7k/8/8/2p5/1P6/8/3r4/4K3 w - - 0 1"));

        var order = DrainSearch(new Scenario(game, new QuietHistory(), PlyStack.Create(), Move.NullMove)).Select(pick => pick.Move.ToString()).ToArray();

        await Assert.That(order[..2]).IsEquivalentTo(new[] { "b4c5", "e1d2" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task TryPick_PrefersTheQuietThatRefutedTheOpponentsPreviousMove()
    {
        const string afterE4E5 = "rnbqkbnr/pppp1ppp/8/4p3/4P3/8/PPPP1PPP/RNBQKBNR w KQkq - 0 2";
        var replies = LegalMoves(afterE4E5);
        var knightReply = replies.Single(move => move.ToString() == "g1f3");
        var bishopReply = replies.Single(move => move.ToString() == "f1c4");
        var openings = LegalMoves("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq - 0 1");
        var afterE5 = PieceTo.Of(openings.Single(move => move.ToString() == "e7e5"));
        var afterD5 = PieceTo.Of(openings.Single(move => move.ToString() == "d7d5"));
        var history = new QuietHistory();
        history.RecordCutoff(knightReply, [], depth: 6, afterE5, PieceTo.None);
        history.RecordCutoff(bishopReply, [], depth: 6, afterD5, PieceTo.None);

        await Assert.That(FirstPickAfter(history, afterE4E5, afterE5)).IsEqualTo("g1f3");
        await Assert.That(FirstPickAfter(history, afterE4E5, afterD5)).IsEqualTo("f1c4");
    }

    [Test]
    public async Task IndexOfFirstMax_ReturnsTheEarliestMaximumForEveryLength()
    {
        int[] scorePool = [int.MinValue, -300_000, -200_000, -100_000, 0, 100_000, 200_000];
        var random = new Random(7);
        var legalMoves = LegalMoves(SeedPositions.CastlesEnPassantAndPromotions);
        for (var length = 1; length <= 64; length++)
        {
            for (var trial = 0; trial < 50; trial++)
            {
                var scores = Enumerable.Range(0, length).Select(_ => scorePool[random.Next(scorePool.Length)]).ToArray();
                var moves = scores.Select(score => new ScoredMove { Move = legalMoves[random.Next(legalMoves.Length)], Score = score }).ToArray();
                var expected = Array.IndexOf(scores, scores.Max());

                await Assert.That(MovePicker.IndexOfFirstMax(moves)).IsEqualTo(expected);
            }
        }
    }

    private static Move[] LegalMoves(string fen) => Fen.Parse(fen).GetLegalMoves();

    private static string FirstPickAfter(QuietHistory history, string fen, PieceTo previous)
    {
        var plies = PlyStack.Create();
        plies.SetMoveLeadingTo(Ply, previous);
        return DrainSearch(new Scenario(new Game(Fen.Parse(fen)), history, plies, Move.NullMove))[0].Move.ToString();
    }

    private static Pick[] DrainSearch(Scenario scenario)
    {
        Span<ScoredMove> buffer = stackalloc ScoredMove[MovePicker.Capacity];
        var picker = SearchPicker(scenario, buffer);
        return Drain(ref picker);
    }

    private static Pick[] DrainQuiescence(Game game)
    {
        Span<ScoredMove> buffer = stackalloc ScoredMove[MovePicker.Capacity];
        var picker = MovePicker.ForQuiescence(game, buffer, game.Position.IsInCheck());
        return Drain(ref picker);
    }

    private static Pick[] Drain(ref MovePicker picker)
    {
        var picks = new List<Pick>();
        while (picker.TryPick(out var move))
        {
            picks.Add(new Pick(move, picker.PickedCount));
        }

        return [.. picks];
    }

    private static Attempt[] SearchAttemptsAfterExhaustion(Scenario scenario)
    {
        Span<ScoredMove> buffer = stackalloc ScoredMove[MovePicker.Capacity];
        var picker = SearchPicker(scenario, buffer);
        return AttemptsAfterExhaustion(ref picker);
    }

    private static Attempt[] QuiescenceAttemptsAfterExhaustion(Game game)
    {
        Span<ScoredMove> buffer = stackalloc ScoredMove[MovePicker.Capacity];
        var picker = MovePicker.ForQuiescence(game, buffer, game.Position.IsInCheck());
        return AttemptsAfterExhaustion(ref picker);
    }

    private static Attempt[] AttemptsAfterExhaustion(ref MovePicker picker)
    {
        Exhaust(ref picker);
        var attempts = new Attempt[3];
        for (var i = 0; i < attempts.Length; i++)
        {
            var succeeded = picker.TryPick(out var move);
            attempts[i] = new Attempt(succeeded, move, picker.PickedCount);
        }

        return attempts;
    }

    private static bool DefaultPickerPicks()
    {
        var picker = default(MovePicker);
        return picker.TryPick(out _);
    }

    private static void Exhaust(ref MovePicker picker)
    {
        while (picker.TryPick(out _))
        {
        }
    }

    private static Move FirstPickInto(Game game, ScoredMove[] buffer, Move tableMove)
    {
        var picker = MovePicker.ForSearch(game, new QuietHistory(), PlyStack.Create(), buffer, tableMove, Ply);
        return picker.TryPick(out var move) ? move : Move.NullMove;
    }

    private static MovePicker SearchPicker(Scenario scenario, Span<ScoredMove> buffer) =>
        MovePicker.ForSearch(scenario.Game, scenario.History, scenario.Plies, buffer, scenario.TableMove, Ply);

    private static IEnumerable<Scenario> Scenarios(Random random, int trialsPerSeed)
    {
        var foreign = new Game().Position.GetLegalMoves();
        var history = new QuietHistory();
        foreach (var fen in SeedPositions.Fens)
        {
            for (var trial = 0; trial < trialsPerSeed; trial++)
            {
                var game = new Game(Fen.Parse(fen));
                for (var ply = trial % 4; ply > 0 && game.Position.GetLegalMoves() is { Length: > 0 } legal; ply--)
                {
                    game.MakeMove(legal[random.Next(legal.Length)]);
                }

                var moves = game.Position.GetLegalMoves();
                var previous = RandomPieceTo(random, moves);
                var beforePrevious = RandomPieceTo(random, moves);
                var plies = PlyStack.Create();
                plies.SetMoveLeadingTo(Ply - 1, beforePrevious);
                plies.SetMoveLeadingTo(Ply, previous);
                foreach (var quiet in moves.Where(candidate => !candidate.IsCapture))
                {
                    history.Update(quiet, random.Next(-QuietHistory.MaxScore, QuietHistory.MaxScore), previous, beforePrevious);
                }

                plies.StoreKiller(Ply, Candidate(random, moves, foreign));
                plies.StoreKiller(Ply, Candidate(random, moves, foreign));
                var tableMove = new CompactMove(Candidate(random, moves, foreign)).FindLegalMove(game);
                yield return new Scenario(game, history, plies, tableMove);
            }
        }
    }

    private static PieceTo RandomPieceTo(Random random, Move[] moves) =>
        moves.Length == 0 ? PieceTo.None : PieceTo.Of(moves[random.Next(moves.Length)]);

    private static Move Candidate(Random random, Move[] legal, Move[] foreign) => random.Next(5) switch
    {
        0 => Move.NullMove,
        1 => foreign[random.Next(foreign.Length)],
        _ when legal.Length == 0 => Move.NullMove,
        _ => legal[random.Next(legal.Length)],
    };

    private static bool IsNonIncreasing(IEnumerable<(Band Band, int Key)> ranks)
    {
        var sequence = ranks.ToArray();
        return sequence.Zip(sequence.Skip(1)).All(pair => pair.First.CompareTo(pair.Second) >= 0);
    }

    private readonly record struct Pick(Move Move, int PickedCount);

    private readonly record struct Attempt(bool Succeeded, Move Move, int PickedCount);

    private sealed record Scenario(Game Game, QuietHistory History, PlyStack Plies, Move TableMove)
    {
        public Move[] LegalMoves { get; } = Game.Position.GetLegalMoves();

        public (Band Band, int Key) SearchRank(Move move)
        {
            if (move == TableMove)
            {
                return (Band.TableMove, 0);
            }

            if (move.IsCapture)
            {
                return CaptureRank(move);
            }

            var compact = new CompactMove(move);
            if (compact == Plies[Ply].PrimaryKiller)
            {
                return (Band.Killer, 1);
            }

            if (compact == Plies[Ply].SecondaryKiller)
            {
                return (Band.Killer, 0);
            }

            var (previous, beforePrevious) = Plies.PreviousMoves(Ply);
            return (Band.Quiet, History.Score(move, previous, beforePrevious));
        }

        public (Band Band, int Key) QuiescenceRank(Move move) => move.IsCapture ? CaptureRank(move) : (Band.Quiet, 0);

        private (Band Band, int Key) CaptureRank(Move move) =>
            (StaticExchange.SeeGe(Game.Position, move, 0) ? Band.WinningCapture : Band.LosingCapture, MoveOrderer.CaptureScore(move));
    }
}
