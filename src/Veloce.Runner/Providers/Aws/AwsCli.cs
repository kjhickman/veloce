using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Providers.Aws;

internal abstract record AwsReply
{
    private AwsReply() { }

    public sealed record Ok(JsonElement Body) : AwsReply;
    public sealed record Rejected(string Code, string Message) : AwsReply;
    public sealed record Unknown(string Diagnostic) : AwsReply;

    public string Describe() => this switch
    {
        Rejected rejected => $"{rejected.Code}: {rejected.Message}",
        Unknown unknown => unknown.Diagnostic,
        _ => "unexpected AWS response"
    };
}

internal sealed partial class AwsCli(IChildProcesses processes)
{
    public const string Region = "us-east-2";

    public async Task<AwsReply> CallAsync(CancellationToken ct, params string[] args)
    {
        var start = new ProcessStartInfo("aws", [.. args, "--region", Region, "--output", "json", "--no-cli-pager"]);
        start.Environment["AWS_PAGER"] = "";
        start.Environment["AWS_CLI_AUTO_PROMPT"] = "off";

        CapturedChild result;
        try
        {
            result = await processes.CaptureAsync(start, ct);
        }
        catch (RunnerException ex)
        {
            ct.ThrowIfCancellationRequested();
            return new AwsReply.Unknown(ex.InnerException is Win32Exception ? $"AWS CLI v2 is required on PATH. {ex.Message}" : ex.Message);
        }

        ct.ThrowIfCancellationRequested();
        if (MatchValidation.Succeeded(result.Exit))
        {
            try
            {
                using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(result.StandardOutput) ? "{}" : result.StandardOutput);
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                    return new AwsReply.Ok(json.RootElement.Clone());
            }
            catch (JsonException)
            {
            }

            return new AwsReply.Unknown("AWS CLI returned an invalid JSON object.");
        }

        if (result.Exit is { Code: 254, Signal: null, Canceled: false } && ErrorLine().Match(result.StandardError) is { Success: true } error)
        {
            var code = error.Groups["code"].Value;
            var message = error.Groups["message"].Value.Trim();
            return code is "InternalError" or "InternalFailure" or "InternalServerError" or "InternalServerException" or "ServiceUnavailable"
                or "ServiceUnavailableException" or "RequestTimeout" or "RequestTimeoutException"
                ? new AwsReply.Unknown($"{code}: {message}") : new AwsReply.Rejected(code, message);
        }

        var diagnostic = result.StandardError.Trim();
        return new AwsReply.Unknown(diagnostic.Length == 0 ? "AWS CLI did not return a service response." : diagnostic);
    }

    public async Task<JsonElement> RequireAsync(string stage, CancellationToken ct, params string[] args)
    {
        var reply = await CallAsync(ct, args);
        return reply is AwsReply.Ok ok ? ok.Body : throw new RunnerException($"{stage} failed. {reply.Describe()}");
    }

    [GeneratedRegex(@"An error occurred \((?<code>[A-Za-z0-9._-]+)\) when calling the \w+ operation(?: \(reached max retries: \d+\))?: (?<message>.*)")]
    private static partial Regex ErrorLine();
}
