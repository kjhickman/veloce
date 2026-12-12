using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.Primitives;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class TranspositionTableTests
{
    private static ulong SameBucketKey(int index) => ((ulong)index << 32) | 1;

    [Test]
    public async Task TryGet_WhenTwoKeysShareBucket_ReturnsBothEntries()
    {
        var table = new TranspositionTable();
        table.Resize(1);
        var firstKey = SameBucketKey(0);
        var secondKey = SameBucketKey(1);

        table.Store(firstKey, 10, 0, 4, TranspositionBound.Exact);
        table.Store(secondKey, 20, 0, 5, TranspositionBound.Lower);

        var foundFirst = table.TryGet(firstKey, out var firstEntry);
        var foundSecond = table.TryGet(secondKey, out var secondEntry);

        await Assert.That(foundFirst).IsTrue();
        await Assert.That(firstEntry.Score).IsEqualTo(10);
        await Assert.That(firstEntry.Depth).IsEqualTo(4);
        await Assert.That(firstEntry.Bound).IsEqualTo(TranspositionBound.Exact);
        await Assert.That(foundSecond).IsTrue();
        await Assert.That(secondEntry.Score).IsEqualTo(20);
        await Assert.That(secondEntry.Depth).IsEqualTo(5);
        await Assert.That(secondEntry.Bound).IsEqualTo(TranspositionBound.Lower);
    }

    [Test]
    public async Task Store_WhenBucketIsFull_DoesNotReplaceDeeperCurrentEntriesWithShallowEntry()
    {
        var table = new TranspositionTable();
        table.Resize(1);
        var firstKey = SameBucketKey(0);
        var secondKey = SameBucketKey(1);
        var shallowKey = SameBucketKey(2);

        table.Store(firstKey, 10, 0, 6, TranspositionBound.Exact);
        table.Store(secondKey, 20, 0, 7, TranspositionBound.Exact);
        table.Store(shallowKey, 30, 0, 3, TranspositionBound.Exact);

        await Assert.That(table.TryGet(firstKey, out _)).IsTrue();
        await Assert.That(table.TryGet(secondKey, out _)).IsTrue();
        await Assert.That(table.TryGet(shallowKey, out _)).IsFalse();
    }

    [Test]
    public async Task Store_WhenBucketIsFull_ReplacesLowestDepthCurrentEntryWithDeeperEntry()
    {
        var table = new TranspositionTable();
        table.Resize(1);
        var firstKey = SameBucketKey(0);
        var secondKey = SameBucketKey(1);
        var deeperKey = SameBucketKey(2);

        table.Store(firstKey, 10, 0, 4, TranspositionBound.Exact);
        table.Store(secondKey, 20, 0, 6, TranspositionBound.Exact);
        table.Store(deeperKey, 30, 0, 5, TranspositionBound.Exact);

        await Assert.That(table.TryGet(firstKey, out _)).IsFalse();
        await Assert.That(table.TryGet(secondKey, out _)).IsTrue();
        await Assert.That(table.TryGet(deeperKey, out var deeperEntry)).IsTrue();
        await Assert.That(deeperEntry.Depth).IsEqualTo(5);
    }

    [Test]
    public async Task Store_WhenEntryIsFromPreviousGeneration_ReplacesStaleEntry()
    {
        var table = new TranspositionTable();
        table.Resize(1);
        var staleKey = SameBucketKey(0);
        var currentKey = SameBucketKey(1);
        var replacementKey = SameBucketKey(2);

        table.Store(staleKey, 10, 0, 8, TranspositionBound.Exact);
        table.NewSearch();
        table.Store(currentKey, 20, 0, 2, TranspositionBound.Exact);
        table.Store(replacementKey, 30, 0, 1, TranspositionBound.Exact);

        await Assert.That(table.TryGet(staleKey, out _)).IsFalse();
        await Assert.That(table.TryGet(currentKey, out _)).IsTrue();
        await Assert.That(table.TryGet(replacementKey, out _)).IsTrue();
    }

    [Test]
    public async Task Resize_AllocatesTheRequestedMegabytes()
    {
        var table = new TranspositionTable();

        var before = GC.GetAllocatedBytesForCurrentThread();
        table.Resize(100);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsBetween(100L * 1024 * 1024, (100L * 1024 * 1024) + 1024);
    }

    [Test]
    public async Task TryGet_WhenBucketCountIsNotAPowerOfTwo_FindsKeyInLastBucket()
    {
        var table = new TranspositionTable();
        table.Resize(3);
        const ulong key = 0xFFFF_FFFFUL;

        table.Store(key, 10, 0, 4, TranspositionBound.Exact);

        await Assert.That(table.TryGet(key, out var entry)).IsTrue();
        await Assert.That(entry.Score).IsEqualTo(10);
    }

    [Test]
    public async Task TryGet_ReturnsNegativeScoreAndPromotionMoveAsStored()
    {
        var table = new TranspositionTable();
        var game = new Game(Fen.Parse("4k3/P7/8/8/8/8/8/4K3 w - - 0 1"));
        var moves = new Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        var promotion = TestMoves.FindPromotion(moves, moveCount, PromotedPieceType.Knight);
        const ulong key = 0xDEAD_BEEF_0123_4567UL;

        table.Store(key, -Score.Mate + 3, new CompactMove(promotion), 9, TranspositionBound.Upper);

        await Assert.That(table.TryGet(key, out var entry)).IsTrue();
        await Assert.That(entry.Score).IsEqualTo(-Score.Mate + 3);
        await Assert.That(entry.Move.FindMatchingMove(moves, moveCount)).IsEqualTo(promotion);
        await Assert.That(entry.Depth).IsEqualTo(9);
        await Assert.That(entry.Bound).IsEqualTo(TranspositionBound.Upper);
    }

    [Test]
    public async Task Store_AfterGenerationWraps_ReplacesOnlyEntriesFromPreviousSearch()
    {
        var table = new TranspositionTable();
        table.Resize(1);
        var staleKey = SameBucketKey(0);
        var currentKey = SameBucketKey(1);
        var replacementKey = SameBucketKey(2);
        var shallowKey = SameBucketKey(3);
        for (var i = 0; i < 63; i++)
        {
            table.NewSearch();
        }

        table.Store(staleKey, 10, 0, 8, TranspositionBound.Exact);
        table.NewSearch();
        table.Store(currentKey, 20, 0, 2, TranspositionBound.Exact);
        table.Store(replacementKey, 30, 0, 1, TranspositionBound.Exact);
        table.Store(shallowKey, 40, 0, 0, TranspositionBound.Exact);

        await Assert.That(table.TryGet(staleKey, out _)).IsFalse();
        await Assert.That(table.TryGet(currentKey, out _)).IsTrue();
        await Assert.That(table.TryGet(replacementKey, out _)).IsTrue();
        await Assert.That(table.TryGet(shallowKey, out _)).IsFalse();
    }

    [Test]
    public async Task TryGet_WhenThreadsReplaceTheSameBucket_NeverReturnsAnotherKeysEntry()
    {
        var table = new TranspositionTable();
        table.Resize(1);
        var keys = Enumerable.Range(0, 8).Select(SameBucketKey).ToArray();
        var mismatches = 0;
        var deadline = DateTime.UtcNow.AddMilliseconds(500);

        void Run(bool writer, int seed)
        {
            var random = new Random(seed);
            while (DateTime.UtcNow < deadline)
            {
                var index = random.Next(keys.Length);
                if (writer)
                {
                    table.Store(keys[index], index, 0, 1, TranspositionBound.Exact);
                }
                else if (table.TryGet(keys[index], out var entry) && entry.Score != index)
                {
                    Interlocked.Increment(ref mismatches);
                }
            }
        }

        var threadCount = Math.Max(2, Environment.ProcessorCount / 2);
        await Task.WhenAll(Enumerable.Range(0, threadCount).Select(i => Task.Run(() => Run(i % 2 == 0, i))));

        await Assert.That(mismatches).IsEqualTo(0);
    }
}
