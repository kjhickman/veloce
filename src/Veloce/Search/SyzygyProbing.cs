using ChessLite.State;
using ChessLite.Syzygy;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed record SyzygyProbing(SyzygyTablebases Tables, int ProbeDepth, int ProbeLimit, bool UseRule50)
{
    private const int CursedWinScore = 2;

    public int PieceLimit => Math.Min(ProbeLimit, Tables.MaxPieces);

    private int ProbeDepthAtPieceLimit => ProbeLimit > Tables.MaxPieces ? 0 : ProbeDepth;

    public bool TryProbe(Position position, int depth, out SyzygyWdl wdl)
    {
        wdl = SyzygyWdl.Draw;
        var pieceCount = position.AllPieces.Count();
        var pieceLimit = PieceLimit;
        return pieceCount <= pieceLimit
            && (pieceCount < pieceLimit || depth >= ProbeDepthAtPieceLimit)
            && position.HalfmoveClock == 0
            && Tables.TryProbeWdl(position, out wdl);
    }

    public (int Score, TranspositionBound Bound) ScoreAt(SyzygyWdl wdl, int ply)
    {
        var outcome = UseRule50 ? wdl : IgnoringRule50(wdl);
        return outcome switch
        {
            SyzygyWdl.Win => (Score.TablebaseWin - ply, TranspositionBound.Lower),
            SyzygyWdl.Loss => (-Score.TablebaseWin + ply, TranspositionBound.Upper),
            SyzygyWdl.CursedWin => (CursedWinScore, TranspositionBound.Exact),
            SyzygyWdl.BlessedLoss => (-CursedWinScore, TranspositionBound.Exact),
            _ => (0, TranspositionBound.Exact),
        };
    }

    private static SyzygyWdl IgnoringRule50(SyzygyWdl wdl) => wdl switch
    {
        SyzygyWdl.CursedWin => SyzygyWdl.Win,
        SyzygyWdl.BlessedLoss => SyzygyWdl.Loss,
        _ => wdl,
    };
}
