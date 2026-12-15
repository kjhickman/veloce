using System.Collections.Immutable;
using System.Globalization;

namespace Veloce.Runner.Ponder;

internal enum Peer { Gui, Engine }

internal readonly record struct UciSend(Peer To, string Line);

internal enum Side { White, Black }

internal sealed class PonderProxy
{
    private State state = new State.Idle(null);

    public ImmutableArray<UciSend> FromGui(string line, TimeSpan now)
    {
        var sends = ImmutableArray.CreateBuilder<UciSend>();
        OnGui(line, now, sends);
        return sends.ToImmutable();
    }

    public ImmutableArray<UciSend> FromEngine(string line, TimeSpan now)
    {
        var sends = ImmutableArray.CreateBuilder<UciSend>();
        OnEngine(line, now, sends);
        return sends.ToImmutable();
    }

    private void OnGui(string line, TimeSpan now, ImmutableArray<UciSend>.Builder sends)
    {
        var tokens = Tokenize(line);
        var command = tokens is [var first, ..] ? first : "";
        switch (state)
        {
            case State.Quit:
                break;
            case State.Abandoning abandoning:
                state = abandoning with { Replay = abandoning.Replay.Add(new GuiLine(line, now)) };
                break;
            case State.Pondering when command == "isready":
                sends.Add(new UciSend(Peer.Engine, line));
                break;
            case State.Pondering pondering when command == "position":
                state = pondering with { Held = new GuiLine(line, now) };
                break;
            case State.Pondering { Held: { } held } pondering when command == "go" && pondering.Position.Tokens.SequenceEqual(Tokenize(held.Line)):
                sends.Add(new UciSend(Peer.Engine, "ponderhit"));
                state = new State.Thinking(pondering.Position, ClockGo.Parse(tokens), now);
                break;
            case State.Pondering pondering:
                sends.Add(new UciSend(Peer.Engine, "stop"));
                state = new State.Abandoning(pondering.Position,
                    pondering.Held is { } heldPosition ? [heldPosition, new GuiLine(line, now)] : [new GuiLine(line, now)]);
                break;
            default:
                sends.Add(new UciSend(Peer.Engine, line));
                state = (state, command) switch
                {
                    (_, "quit") => new State.Quit(),
                    (State.Idle, "position") => new State.Idle(UciPosition.Parse(tokens)),
                    (State.Idle idle, "go") => new State.Thinking(idle.Position, ClockGo.Parse(tokens), now),
                    _ => state
                };
                break;
        }
    }

    private void OnEngine(string line, TimeSpan now, ImmutableArray<UciSend>.Builder sends)
    {
        var tokens = Tokenize(line);
        var command = tokens is [var first, ..] ? first : "";
        switch (state)
        {
            case State.Pondering or State.Abandoning when command == "readyok":
                sends.Add(new UciSend(Peer.Gui, line));
                break;
            case State.Pondering pondering when command == "bestmove":
                Resume(pondering.Position, pondering.Held is { } held ? [held] : [], sends);
                break;
            case State.Abandoning abandoning when command == "bestmove":
                Resume(abandoning.Position, abandoning.Replay, sends);
                break;
            case State.Pondering or State.Abandoning:
                break;
            case State.Thinking thinking when command == "bestmove":
                sends.Add(new UciSend(Peer.Gui, line));
                state = new State.Idle(thinking.Position);
                if (thinking is { Position: { } position, Clocks: { } clocks } && tokens is [_, var move, "ponder", var reply, ..])
                {
                    var pondered = position.Then(move, reply);
                    sends.Add(new UciSend(Peer.Engine, pondered.Command));
                    sends.Add(new UciSend(Peer.Engine, clocks.PonderCommand(position.SideToMove, now - thinking.StartedAt)));
                    state = new State.Pondering(pondered, null);
                }
                break;
            default:
                sends.Add(new UciSend(Peer.Gui, line));
                break;
        }
    }

    private void Resume(UciPosition? position, ImmutableList<GuiLine> replay, ImmutableArray<UciSend>.Builder sends)
    {
        state = new State.Idle(position);
        foreach (var held in replay)
            OnGui(held.Line, held.At, sends);
    }

    private static ImmutableArray<string> Tokenize(string line) => [.. line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    private sealed record GuiLine(string Line, TimeSpan At);

    private abstract record State
    {
        private State() { }

        public sealed record Idle(UciPosition? Position) : State;
        public sealed record Thinking(UciPosition? Position, ClockGo? Clocks, TimeSpan StartedAt) : State;
        public sealed record Pondering(UciPosition Position, GuiLine? Held) : State;
        public sealed record Abandoning(UciPosition? Position, ImmutableList<GuiLine> Replay) : State;
        public sealed record Quit : State;
    }
}

internal sealed class UciPosition
{
    private UciPosition(ImmutableArray<string> tokens, Side sideToMove)
    {
        Tokens = tokens;
        SideToMove = sideToMove;
    }

    public ImmutableArray<string> Tokens { get; }
    public Side SideToMove { get; }
    public string Command => string.Join(' ', Tokens);

    public static UciPosition? Parse(ImmutableArray<string> tokens)
    {
        Side start;
        if (tokens is ["position", "startpos", ..])
            start = Side.White;
        else if (tokens is ["position", "fen", _, "w" or "b", ..])
            start = tokens[3] == "w" ? Side.White : Side.Black;
        else
            return null;

        var moves = tokens.IndexOf("moves");
        var played = moves < 0 ? 0 : tokens.Length - moves - 1;
        return new UciPosition(tokens, played % 2 == 0 ? start : Opponent(start));
    }

    public UciPosition Then(string move, string reply) =>
        new(Tokens.Contains("moves") ? [.. Tokens, move, reply] : [.. Tokens, "moves", move, reply], SideToMove);

    private static Side Opponent(Side side) => side == Side.White ? Side.Black : Side.White;
}

internal sealed record ClockGo(long WhiteTime, long BlackTime, long? WhiteIncrement, long? BlackIncrement, long? MovesToGo)
{
    public static ClockGo? Parse(ImmutableArray<string> tokens)
    {
        long? whiteTime = null, blackTime = null, whiteIncrement = null, blackIncrement = null, movesToGo = null;
        for (var i = 1; i < tokens.Length; i += 2)
        {
            if (i + 1 == tokens.Length || !long.TryParse(tokens[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                return null;

            switch (tokens[i])
            {
                case "wtime": whiteTime = value; break;
                case "btime": blackTime = value; break;
                case "winc": whiteIncrement = value; break;
                case "binc": blackIncrement = value; break;
                case "movestogo": movesToGo = value; break;
                default: return null;
            }
        }

        return whiteTime is { } white && blackTime is { } black ? new ClockGo(white, black, whiteIncrement, blackIncrement, movesToGo) : null;
    }

    public string PonderCommand(Side us, TimeSpan spent)
    {
        var milliseconds = (long)spent.TotalMilliseconds;
        var white = us == Side.White ? AfterMove(WhiteTime, WhiteIncrement) : WhiteTime;
        var black = us == Side.Black ? AfterMove(BlackTime, BlackIncrement) : BlackTime;
        return string.Create(CultureInfo.InvariantCulture,
            $"go ponder wtime {white} btime {black}{Field("winc", WhiteIncrement)}{Field("binc", BlackIncrement)}{Field("movestogo", MovesToGo)}");

        long AfterMove(long time, long? increment) => Math.Max(1, time - milliseconds + (increment ?? 0));
    }

    private static string Field(string name, long? value) =>
        value is { } number ? string.Create(CultureInfo.InvariantCulture, $" {name} {number}") : "";
}
