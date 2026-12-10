#!/usr/bin/env dotnet
#:package Microsoft.CodeAnalysis.CSharp@5.12.0
#:include Shell.cs
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

const int MaxSubjectLength = 72;
string[] types = ["feat", "fix", "chore", "docs", "refactor", "perf", "test", "build", "ci", "style", "revert"];
SyntaxKind[] commentKinds =
[
    SyntaxKind.SingleLineCommentTrivia,
    SyntaxKind.MultiLineCommentTrivia,
    SyntaxKind.SingleLineDocumentationCommentTrivia,
    SyntaxKind.MultiLineDocumentationCommentTrivia,
];

var conventionalSubject = new Regex($@"^({string.Join('|', types)})(\([^()\s]+\))?!?: \S");
(string Rule, Func<Commit, string?> Check)[] commitRules =
[
    ("conventional-subject", c => conventionalSubject.IsMatch(c.Subject) ? null : $"\"{c.Subject}\" is not `type(scope)!: description` with type one of {string.Join(' ', types)}"),
    ("subject-length", c => c.Subject.Length <= MaxSubjectLength ? null : $"subject is {c.Subject.Length} characters, at most {MaxSubjectLength}"),
    ("commit-body", c => c.Body.Length == 0 ? null : "message has a body, use a subject line only"),
];

var baseRef = args.Length > 0 ? args[0] : "origin/main";
var violations = new List<Violation>();

var commits = Git("rev-list", "--no-merges", "--no-commit-header", "--format=%h%x00%B%x1e", $"{baseRef}..HEAD")
    .Split('\x1e').Select(r => r.TrimStart('\n')).Where(r => r.Length > 0).Select(ParseCommit).ToList();
foreach (var commit in commits)
    foreach (var (rule, check) in commitRules)
        if (check(commit) is { } message)
            violations.Add(new(commit.Sha, rule, message));

var addedLines = AddedLines(Git("merge-base", baseRef, "HEAD").Trim());
var parseOptions = CSharpParseOptions.Default.WithFeatures([new("FileBasedProgram", "true")]);
foreach (var (path, lines) in addedLines)
{
    var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(Shell.Root, path)), parseOptions, path);
    foreach (var trivia in tree.GetRoot().DescendantTrivia(descendIntoTrivia: true).Where(t => commentKinds.Contains(t.Kind())))
    {
        var span = trivia.GetLocation().GetLineSpan();
        var first = span.StartLinePosition.Line + 1;
        var added = Enumerable.Range(first, span.EndLinePosition.Line + 2 - first).FirstOrDefault(lines.Contains);
        if (added > 0)
            violations.Add(new($"{path}:{added}", "comment", Excerpt(trivia.ToFullString())));
    }
}

if (violations.Count == 0)
{
    Console.WriteLine($"conventions: ok ({commits.Count} commits, {addedLines.Count} C# files)");
    return 0;
}

foreach (var violation in violations)
    Console.WriteLine($"{violation.Location}: {violation.Rule}: {violation.Message}");
Console.WriteLine($"conventions: {violations.Count} violations");
return 1;

static string Git(params string[] arguments) => Shell.Run("git", ["-C", Shell.Root, .. arguments]);

static Commit ParseCommit(string record)
{
    var fields = record.Split('\0', 2);
    var lines = fields[1].TrimEnd().Split('\n');
    return new(fields[0], lines[0], string.Join('\n', lines[1..]).Trim());
}

static Dictionary<string, HashSet<int>> AddedLines(string mergeBase)
{
    var added = new Dictionary<string, HashSet<int>>();
    HashSet<int>? current = null;
    var diff = Git("diff", "--unified=0", "--diff-filter=AMR", "--no-color", "--no-ext-diff", "--src-prefix=a/", "--dst-prefix=b/", mergeBase, "--", "*.cs");
    foreach (var line in diff.Split('\n'))
    {
        if (line.StartsWith("+++ b/", StringComparison.Ordinal))
            added[line[6..]] = current = [];
        else if (current is not null && Regex.Match(line, @"^@@ -\S+ \+(\d+)(?:,(\d+))? @@") is { Success: true } hunk)
            current.UnionWith(Enumerable.Range(int.Parse(hunk.Groups[1].Value), hunk.Groups[2].Success ? int.Parse(hunk.Groups[2].Value) : 1));
    }

    foreach (var path in Git("ls-files", "--others", "--exclude-standard", "--", "*.cs").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        added[path] = [.. Enumerable.Range(1, File.ReadLines(Path.Combine(Shell.Root, path)).Count())];
    return added;
}

static string Excerpt(string comment)
{
    var line = comment.Trim().Split('\n')[0].Trim();
    return line.Length <= 60 ? line : line[..57] + "...";
}

record Commit(string Sha, string Subject, string Body);

record Violation(string Location, string Rule, string Message);
