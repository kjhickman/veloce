#!/usr/bin/env dotnet
#:property PublishAot=false
#:include Shell.cs
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

if (args is not ([_] or [_, _]))
    return Shell.Fail<int>("Usage: nnue-evals <fens> [net to check against the embedded net]");

var fensPath = args[0];
var fens = NonemptyLines(File.ReadAllText(fensPath));
if (fens.Length == 0)
    return Shell.Fail<int>($"No FENs in {fensPath}");

var check = args.Length == 2;
var engine = check
    ? Shell.Publish("nnue-check", "-p:PublishSingleFile=false", "-p:PublishTrimmed=false")
    : Shell.Publish("candidate");
var scores = await EngineScores(engine, fens);
if (!check)
{
    if (scores.Length != fens.Length)
        return Shell.Fail<int>($"{fens.Length} FENs but {scores.Length} engine scores");
    foreach (var score in scores)
        Console.WriteLine(score.ToString(CultureInfo.InvariantCulture));
    return 0;
}

var assembly = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(engine)!, "Veloce.dll"));
if (assembly.GetType("Veloce.Evaluation.Nnue.Network")?.GetField("EvalScale")?.GetRawConstantValue() is not int scale)
    return Shell.Fail<int>("No compiled Network.EvalScale in the candidate publish.");

var reference = NonemptyLines(Shell.Run("just", "nnue", "eval", "--net", args[1], "--fens", fensPath,
    "--scale", scale.ToString(CultureInfo.InvariantCulture))).Select(ParseScore).ToArray();
var mismatches = scores.Zip(reference).Count(pair => pair.First != pair.Second) + Math.Abs(scores.Length - reference.Length);
Console.WriteLine($"cross-check: {fens.Length} positions, {mismatches} mismatches (EvalScale {scale})");
if (scores.Length != fens.Length || reference.Length != fens.Length)
    return Shell.Fail<int>($"Expected {fens.Length} scores per evaluator, got {scores.Length} engine and {reference.Length} reference scores");
return mismatches == 0 ? 0 : 1;

static string[] NonemptyLines(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

static int ParseScore(string score) => int.Parse(score, CultureInfo.InvariantCulture);

static async Task<int[]> EngineScores(string engine, string[] fens)
{
    using var process = Process.Start(new ProcessStartInfo(engine)
    {
        UseShellExecute = false,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    })!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    await process.StandardInput.WriteLineAsync("uci\nisready");
    foreach (var fen in fens)
        await process.StandardInput.WriteLineAsync($"position fen {fen}\neval");
    await process.StandardInput.WriteLineAsync("quit");
    process.StandardInput.Close();
    await process.WaitForExitAsync();

    var output = await stdout;
    var errors = await stderr;
    if (process.ExitCode != 0)
        return Shell.Fail<int[]>(output + errors);

    var lines = NonemptyLines(output);
    var error = Array.Find(lines, line => line.StartsWith("info string ", StringComparison.Ordinal));
    if (error is not null)
        return Shell.Fail<int[]>(error);

    const string prefix = "nnue ";
    return lines.Where(line => line.StartsWith(prefix, StringComparison.Ordinal))
        .Select(line => ParseScore(line[prefix.Length..])).ToArray();
}
