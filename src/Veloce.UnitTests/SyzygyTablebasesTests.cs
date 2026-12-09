using ChessLite;
using ChessLite.Parsing;
using Veloce.Tablebases;

namespace Veloce.UnitTests;

public class SyzygyTablebasesTests
{
    private const string KingAndPawnWin = "4k3/8/8/8/8/8/4P3/4K3 w - - 0 1";
    private const string PawnPushOrKingMoveWins = "4k3/8/4K3/8/4P3/8/8/8 w - - 0 1";
    private const string QueenWin = "8/8/8/8/8/8/1k6/3QK3 w - - 0 1";
    private const string QueenLoss = "8/8/8/8/8/8/1k6/3QK3 b - - 0 1";
    private const string QueenTable = "KQvK.rtbw";
    private const int QueenTableGroupOrder = 5;
    private const int QueenTableThirdPiece = 8;
    private const int QueenTableBlockSizeBits = 13;
    private const int QueenTableIndexBits = 14;
    private const int QueenTableRealBlockCount = 16;
    private const int QueenTableMaxCodeLength = 20;
    private const int QueenTableMinCodeLength = 21;
    private const int QueenTableSymbolCount = 36;
    private const int QueenTableSymbols = 38;
    private const int QueenTableLengthWithOneSixteenByteBlock = 144;
    private const int WhitePawn = 1;
    private const int BlackPawn = 9;

    private static readonly string ThreePieceTables = Path.Combine(AppContext.BaseDirectory, "TestData", "Syzygy");

    [Test]
    [Arguments("8/8/8/8/8/4k3/4P3/4K3 w - - 0 1", SyzygyWdl.Draw, 0)]
    [Arguments(KingAndPawnWin, SyzygyWdl.Win, 9)]
    [Arguments(PawnPushOrKingMoveWins, SyzygyWdl.Win, 1)]
    [Arguments("5k2/5P2/5K2/8/8/8/8/8 w - - 0 1", SyzygyWdl.Win, 5)]
    [Arguments("8/k7/8/8/8/8/5KP1/8 b - - 0 1", SyzygyWdl.Loss, -2)]
    public async Task Probe_KingAndPawnAgainstKing_MatchesKnownWdlAndDtz(string fen, SyzygyWdl expectedWdl, int expectedDtz)
    {
        await AssertProbe(fen, expectedWdl, expectedDtz);
    }

    [Test]
    [Arguments("8/8/8/8/8/8/1k6/3QK3 b - - 0 1", -12)]
    [Arguments("8/8/8/3k4/8/8/8/R3K3 b - - 0 1", -28)]
    public async Task Probe_SideToMoveLoses_ReturnsNegativeDtz(string fen, int expectedDtz)
    {
        await AssertProbe(fen, SyzygyWdl.Loss, expectedDtz);
    }

    [Test]
    public async Task Probe_Promotion_WinsWithDtzOne()
    {
        await AssertProbe("8/4P3/8/8/8/8/k7/4K3 w - - 0 1", SyzygyWdl.Win, 1);
    }

    [Test]
    public async Task Probe_Checkmate_IsLossWithDtzMinusOne()
    {
        await AssertProbe("7k/6Q1/6K1/8/8/8/8/8 b - - 0 1", SyzygyWdl.Loss, -1);
    }

    [Test]
    [Arguments("8/8/8/8/8/8/1k6/2Q1K3 b - - 0 1")]
    [Arguments("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1")]
    [Arguments("5k2/5P2/5K2/8/8/8/8/8 b - - 0 1")]
    [Arguments("8/8/8/8/8/4k3/8/3BK3 w - - 0 1")]
    [Arguments("8/8/8/8/8/4k3/8/3NK3 b - - 0 1")]
    [Arguments("8/8/8/8/8/4k3/8/4K3 w - - 0 1")]
    public async Task Probe_QueenCaptureStalemateOrBareMinorPiece_IsDraw(string fen)
    {
        await AssertProbe(fen, SyzygyWdl.Draw, 0);
    }

    [Test]
    [Arguments("4k3/8/8/8/8/8/8/R3K3 w Q - 0 1")]
    [Arguments("4k3/8/8/8/8/8/8/1Q1QK3 w - - 0 1")]
    [Arguments("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1")]
    public async Task Probe_CastlingRightsOrMaterialOutsideTheTables_Fails(string fen)
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);
        var game = new Game(Fen.Parse(fen));

        await Assert.That(tables.TryProbeWdl(game, out _)).IsFalse();
        await Assert.That(tables.TryProbeDtz(game, out _)).IsFalse();
    }

    [Test]
    public async Task Probe_LeavesTheGameUnchanged()
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);
        var game = new Game(Fen.Parse(KingAndPawnWin));
        var before = (Fen.Format(game), game.Position.ZobristHash);

        tables.TryProbeWdl(game, out _);
        tables.TryProbeDtz(game, out _);

        await Assert.That((Fen.Format(game), game.Position.ZobristHash)).IsEqualTo(before);
    }

    [Test]
    public async Task Load_ThreePieceTables_ReportsLargestPieceCount()
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);

        await Assert.That(tables.MaxPieces).IsEqualTo(3);
        await Assert.That(tables.WdlTableCount).IsEqualTo(5);
        await Assert.That(tables.DtzTableCount).IsEqualTo(5);
    }

    [Test]
    public async Task Load_WdlAndDtzInSeparateDirectories_FindsBoth()
    {
        using var wdlDirectory = new TempDirectory();
        using var dtzDirectory = new TempDirectory();
        File.Copy(Path.Combine(ThreePieceTables, "KQvK.rtbw"), Path.Combine(wdlDirectory.Path, "KQvK.rtbw"));
        File.Copy(Path.Combine(ThreePieceTables, "KQvK.rtbz"), Path.Combine(dtzDirectory.Path, "KQvK.rtbz"));
        var missingDirectory = Path.Combine(wdlDirectory.Path, "missing");

        using var tables = SyzygyTablebases.Load(string.Join(Path.PathSeparator, missingDirectory, wdlDirectory.Path, dtzDirectory.Path));

        await Assert.That(tables.WdlTableCount).IsEqualTo(1);
        await Assert.That(tables.DtzTableCount).IsEqualTo(1);
        await Assert.That(tables.TryProbeDtz(new Game(Fen.Parse(QueenWin)), out var dtz)).IsTrue();
        await Assert.That(dtz).IsEqualTo(7);
    }

    [Test]
    [Arguments((string?)null)]
    [Arguments("")]
    [Arguments("<empty>")]
    public async Task Load_NoPath_HasNoTables(string? syzygyPath)
    {
        using var tables = SyzygyTablebases.Load(syzygyPath);

        await Assert.That(tables.MaxPieces).IsEqualTo(0);
        await Assert.That(tables.TryProbeWdl(new Game(Fen.Parse(QueenWin)), out _)).IsFalse();
    }

    [Test]
    [Arguments("KQvKQ", 4)]
    [Arguments("KRPvKR", 5)]
    [Arguments("KRBNvKQN", 7)]
    [Arguments("KQRBNvK", 6)]
    [Arguments("KQRBNPvK", 7)]
    [Arguments("KQNvKRBN", 0)]
    [Arguments("KvKQ", 0)]
    public async Task Load_FileNamedForMaterial_IsFoundOnlyUnderItsStandardName(string material, int expectedMaxPieces)
    {
        using var directory = new TempDirectory();
        directory.Write($"{material}.rtbw", new byte[16]);

        using var tables = SyzygyTablebases.Load(directory.Path);

        await Assert.That(tables.MaxPieces).IsEqualTo(expectedMaxPieces);
    }

    [Test]
    public async Task Load_IncompleteFile_SkipsTheTable()
    {
        using var directory = new TempDirectory();
        var complete = File.ReadAllBytes(Path.Combine(ThreePieceTables, "KQvK.rtbw"));
        directory.Write("KQvK.rtbw", complete[..^1]);

        using var tables = SyzygyTablebases.Load(directory.Path);

        await Assert.That(tables.WdlTableCount).IsEqualTo(0);
    }

    [Test]
    public async Task Probe_CorruptedTable_Fails()
    {
        using var directory = new TempDirectory();
        var corrupted = File.ReadAllBytes(Path.Combine(ThreePieceTables, "KQvK.rtbw"));
        corrupted[0] ^= 0xff;
        directory.Write("KQvK.rtbw", corrupted);

        using var tables = SyzygyTablebases.Load(directory.Path);

        await Assert.That(tables.WdlTableCount).IsEqualTo(1);
        await Assert.That(tables.TryProbeWdl(new Game(Fen.Parse(QueenWin)), out _)).IsFalse();
    }

    [Test]
    public async Task Probe_IndexBitsAboveThirtyOne_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table[QueenTableIndexBits] = 63;
            return table;
        });
    }

    [Test]
    public async Task Probe_BlockSizeBitsAboveThirtyOneInTruncatedFile_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table[QueenTableBlockSizeBits] = 63;
            table[QueenTableRealBlockCount] = 1;
            return table[..QueenTableLengthWithOneSixteenByteBlock];
        });
    }

    [Test]
    public async Task Probe_CompressedDataEndingAtEndOfFile_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table[QueenTableBlockSizeBits] = 4;
            table[QueenTableRealBlockCount] = 1;
            return table[..QueenTableLengthWithOneSixteenByteBlock];
        });
    }

    [Test]
    public async Task Probe_NoCompressedBlocks_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table[QueenTableRealBlockCount] = 0;
            return table;
        });
    }

    [Test]
    public async Task Probe_NoSymbols_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table[QueenTableSymbolCount] = 0;
            return table;
        });
    }

    [Test]
    public async Task Probe_CodeLengthAboveThirtyTwo_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table[QueenTableMaxCodeLength] = 39;
            table[QueenTableMinCodeLength] = 33;
            return table;
        });
    }

    [Test]
    [Arguments(0)]
    [Arguments(11)]
    public async Task Probe_SymbolDefinedThroughItself_Fails(int symbolRedefinedAsTwoOfSymbolZero)
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenLoss, table =>
        {
            table.AsSpan(QueenTableSymbols + 3 * symbolRedefinedAsTwoOfSymbolZero, 3).Clear();
            return table;
        });
    }

    [Test]
    [Arguments(0x64)]
    [Arguments(0x66)]
    public async Task Probe_PieceListWithRookOrSecondKingInsteadOfQueen_Fails(byte thirdPiece)
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenWin, table =>
        {
            table[QueenTableThirdPiece] = thirdPiece;
            return table;
        });
    }

    [Test]
    public async Task Probe_LeadingGroupOrderedAfterEveryGroup_Fails()
    {
        await AssertProbeFailsOnCorruptedQueenTable(QueenWin, table =>
        {
            table[QueenTableGroupOrder] = 0x0f;
            return table;
        });
    }

    [Test]
    [Arguments(WhitePawn, true)]
    [Arguments(BlackPawn, false)]
    public async Task Probe_GeneratedPawnTable_SucceedsOnlyWhenEverySubTableLeadsWithTheSamePawn(int blackToMoveLeadingPawn, bool expectedSuccess)
    {
        const string BlackToMoveWithoutCaptures = "8/P6P/8/8/3pp3/8/8/KQ5k b - - 0 1";
        const int EncodingsStart = 5;
        const int EncodingSize = 9;
        const int PawnFiles = 4;
        const int SubTables = 2 * PawnFiles;
        const int SubTablesStart = EncodingsStart + PawnFiles * EncodingSize + 1;
        const byte ConstantSubTable = 0x80;
        const byte Draw = 2;
        const int CompleteFileLength = 64 + 16;
        var leadingPawns = (byte)((blackToMoveLeadingPawn << 4) | WhitePawn);
        var otherPawns = (byte)(((blackToMoveLeadingPawn ^ WhitePawn ^ BlackPawn) << 4) | BlackPawn);
        ReadOnlySpan<byte> encoding = [0x00, 0x44, leadingPawns, leadingPawns, otherPawns, otherPawns, 0x66, 0x55, 0xee];
        var table = new byte[CompleteFileLength];
        ((ReadOnlySpan<byte>)[0x71, 0xe8, 0x23, 0x5d, 0x03]).CopyTo(table);
        for (var file = 0; file < PawnFiles; file++)
        {
            encoding.CopyTo(table.AsSpan(EncodingsStart + file * EncodingSize));
        }

        for (var subTable = 0; subTable < SubTables; subTable++)
        {
            table[SubTablesStart + 2 * subTable] = ConstantSubTable;
            table[SubTablesStart + 2 * subTable + 1] = Draw;
        }

        using var directory = new TempDirectory();
        directory.Write("KQPPvKPP.rtbw", table);

        using var tables = SyzygyTablebases.Load(directory.Path);

        await Assert.That(tables.WdlTableCount).IsEqualTo(1);
        await Assert.That(tables.TryProbeWdl(new Game(Fen.Parse(BlackToMoveWithoutCaptures)), out _)).IsEqualTo(expectedSuccess);
    }

    [Test]
    public async Task Probe_TableEmptiedAfterLoad_FailsAndReleasesTheFile()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(QueenTable, File.ReadAllBytes(Path.Combine(ThreePieceTables, QueenTable)));
        using var tables = SyzygyTablebases.Load(directory.Path);
        File.WriteAllBytes(path, []);

        var probed = tables.TryProbeWdl(new Game(Fen.Parse(QueenWin)), out _);

        await Assert.That(probed).IsFalse();
        await Assert.That(() => File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose()).ThrowsNothing();
    }

    [Test]
    public async Task Dispose_CalledTwiceAfterProbing_DoesNotThrow()
    {
        var tables = SyzygyTablebases.Load(ThreePieceTables);
        tables.TryProbeWdl(new Game(Fen.Parse(QueenWin)), out _);
        tables.Dispose();

        await Assert.That(tables.Dispose).ThrowsNothing();
    }

    [Test]
    public async Task Probe_FromSeveralThreadsAtOnce_MatchesSingleThreadedResults()
    {
        string[] fens =
        [
            KingAndPawnWin,
            MirroredFen.Of(KingAndPawnWin),
            QueenWin,
            MirroredFen.Of(QueenWin),
            "8/8/8/3k4/8/8/8/R3K3 b - - 0 1",
            "8/4P3/8/8/8/8/k7/4K3 w - - 0 1",
            "8/8/8/8/8/4k3/8/3BK3 w - - 0 1",
            "8/8/8/8/8/4k3/8/3NK3 b - - 0 1",
        ];
        const int Threads = 8;
        const int Rounds = 25;
        string expected;
        using (var tables = SyzygyTablebases.Load(ThreePieceTables))
        {
            expected = Describe(tables, fens);
        }

        var mismatches = 0;
        for (var round = 0; round < Rounds; round++)
        {
            using var tables = SyzygyTablebases.Load(ThreePieceTables);
            using var start = new Barrier(Threads);
            var workers = Enumerable.Range(0, Threads).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();
                if (Describe(tables, fens) != expected)
                {
                    Interlocked.Increment(ref mismatches);
                }
            })).ToArray();
            foreach (var worker in workers)
            {
                worker.Start();
            }

            foreach (var worker in workers)
            {
                worker.Join();
            }
        }

        await Assert.That(mismatches).IsEqualTo(0);
    }

    private static async Task AssertProbeFailsOnCorruptedQueenTable(string fen, Func<byte[], byte[]> corrupt)
    {
        using var directory = new TempDirectory();
        directory.Write(QueenTable, corrupt(File.ReadAllBytes(Path.Combine(ThreePieceTables, QueenTable))));

        using var tables = SyzygyTablebases.Load(directory.Path);

        await Assert.That(tables.WdlTableCount).IsEqualTo(1);
        await Assert.That(tables.TryProbeWdl(new Game(Fen.Parse(fen)), out _)).IsFalse();
    }

    private static async Task AssertProbe(string fen, SyzygyWdl expectedWdl, int expectedDtz)
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);
        foreach (var position in (string[])[fen, MirroredFen.Of(fen)])
        {
            var game = new Game(Fen.Parse(position));

            await Assert.That(tables.TryProbeWdl(game, out var wdl)).IsTrue();
            await Assert.That(wdl).IsEqualTo(expectedWdl);
            await Assert.That(tables.TryProbeDtz(game, out var dtz)).IsTrue();
            await Assert.That(dtz).IsEqualTo(expectedDtz);
        }
    }

    private static string Describe(SyzygyTablebases tables, string[] fens)
    {
        var lines = new List<string>();
        foreach (var fen in fens)
        {
            var game = new Game(Fen.Parse(fen));
            var hasWdl = tables.TryProbeWdl(game, out var wdl);
            var hasDtz = tables.TryProbeDtz(game, out var dtz);
            lines.Add($"{fen} {hasWdl} {wdl} {hasDtz} {dtz}");
        }

        return string.Join('\n', lines);
    }
}
