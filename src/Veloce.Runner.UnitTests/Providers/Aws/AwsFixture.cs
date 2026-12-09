using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Remote;

namespace Veloce.Runner.UnitTests.Providers.Aws;

internal sealed class AwsFixture : IDisposable
{
    public const string Account = "111122223333";
    public const string Role = "arn:aws:iam::111122223333:role/veloce-runner-watchdog";
    public const string Instance = "i-0123456789abcdef0";
    public const string Image = "ami-0123456789abcdef0";
    public const string Group = "sg-test";
    public const string HostPrivate = "test-only OpenSSH host key\n";
    public const string HostPublic = "ssh-ed25519 host-public-key veloce-host";
    public const string ClientPublic = "ssh-ed25519 client-public-key veloce-client";
    public static readonly DateTimeOffset Now = new(2026, 12, 6, 11, 15, 30, TimeSpan.Zero);
    public static readonly RunId Id = RunId.Parse("20261206-111530-abcdef01");
    public static readonly string Trust = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"scheduler.amazonaws.com"},"Action":"sts:AssumeRole","Condition":{"StringEquals":{"aws:SourceAccount":"111122223333"}}}]}""";
    public static readonly string Policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"ec2:TerminateInstances","Resource":"arn:aws:ec2:us-east-2:111122223333:instance/*","Condition":{"StringEquals":{"ec2:ResourceTag/veloce:managed":"true"}}}]}""";

    private readonly HttpClient http;
    private readonly Dictionary<string, string> states = new(StringComparer.Ordinal);

    public AwsFixture()
    {
        http = new HttpClient(new CheckIp(this));
        Processes = new FakeProcesses { Capture = (start, ct, _) => Task.FromResult(Capture(start, ct)) };
        Cli = new AwsCli(Processes);
        Leases = new Ec2Leases(Cli, Processes, http, Clock);
        Provider = new AwsProvider(Leases, new RunnerImages(Cli, Leases, Processes, Clock), new RemoteJobClient(Processes, Clock));
    }

    public FakeProcesses Processes { get; }
    public AwsCli Cli { get; }
    public Ec2Leases Leases { get; }
    public AwsProvider Provider { get; }
    public TimeProvider Clock { get; } = new FixedClock();
    public List<ProcessStartInfo> Calls { get; } = [];
    public List<(string Path, string Json, CancellationToken Token)> Launches { get; } = [];
    public List<RunLine> Lines { get; } = [];
    public DateTimeOffset? CheckIpDate { get; set; } = Now;
    public string CheckIpBody { get; set; } = "203.0.113.8\n";
    public int HttpRequests { get; private set; }
    public Func<ProcessStartInfo, CancellationToken, CapturedChild?>? Override { get; set; }

    public static LeaseRequest Request(string? type = null, SshCidr? cidr = null) =>
        new(LeaseKind.Run, Id, Ec2InstanceType.ForMatch(type), AmiId.Parse(Image), LeaseLifetime.Default, cidr);

    public void Dispose() => http.Dispose();

    public static CapturedChild Output(string stdout = "{}", int code = 0, string error = "") =>
        new(new ChildExit(code, null, false), stdout, error);

    public static CapturedChild Rejected(string code) => Output("", 254, $"An error occurred ({code}) when calling the TestOperation operation: test rejection");

    public static string Arg(ProcessStartInfo command, string name) => command.ArgumentList[command.ArgumentList.IndexOf(name) + 1];

    public static object Tags(Ec2Lease lease) => lease.Tags.Select(tag => new { tag.Key, tag.Value }).ToArray();

    public static string DescribeInstances(params object[] instances) => JsonSerializer.Serialize(new { Reservations = new[] { new { Instances = instances } } });

    public static object DescribedInstance(string id, string state, object? tags = null) => new
    {
        InstanceId = id, State = new { Name = state }, PublicIpAddress = "198.51.100.14", Tags = tags ?? Array.Empty<object>(),
        InstanceType = "c7a.16xlarge", Placement = new { AvailabilityZone = "us-east-2a" }
    };

    public int Index(string command) => Calls.FindIndex(call => call.FileName == command || call.FileName == "aws" && call.ArgumentList[1] == command);

    private CapturedChild Capture(ProcessStartInfo start, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add(start);
        var args = start.ArgumentList;
        if (start.FileName == "aws" && args[1] == "run-instances")
        {
            var path = Arg(start, "--cli-input-json")["file://".Length..];
            Launches.Add((path, File.ReadAllText(path), ct));
        }

        if (Override?.Invoke(start, ct) is { } custom)
            return custom;

        if (start.FileName == "ssh-keygen")
        {
            var path = Arg(start, "-f");
            var host = Path.GetFileName(path) == "host";
            File.WriteAllText(path, host ? HostPrivate : "test-only OpenSSH client key\n");
            File.WriteAllText(path + ".pub", host ? HostPublic : ClientPublic);
            return Output();
        }

        if (start.FileName == "ssh")
            return Output("status: done\n");

        if (start.FileName != "aws" || Arg(start, "--region") != "us-east-2" || !args.Contains("--no-cli-pager")
            || start.Environment["AWS_CLI_AUTO_PROMPT"] != "off")
            throw new InvalidOperationException($"Unexpected command {start.FileName} {string.Join(' ', args)}");

        return args[1] switch
        {
            "get-caller-identity" => Output($$"""{"Account":"{{Account}}"}"""),
            "get-role" => Output($$"""{"Role":{"Arn":"{{Role}}","AssumeRolePolicyDocument":{{Trust}} } }"""),
            "describe-instance-type-offerings" => Output(args.Contains("Name=instance-type,Values=hpc6a.48xlarge")
                ? """{"InstanceTypeOfferings":[{"Location":"us-east-2b"}]}"""
                : """{"InstanceTypeOfferings":[{"Location":"us-east-2a"},{"Location":"us-east-2b"}]}"""),
            "describe-subnets" => Output("""{"Subnets":[{"AvailabilityZone":"us-east-2b","SubnetId":"subnet-b","VpcId":"vpc-test"},{"AvailabilityZone":"us-east-2a","SubnetId":"subnet-a","VpcId":"vpc-test"}]}"""),
            "describe-instances" when args.Contains("--filters") => Output("""{"Reservations":[]}"""),
            "describe-instances" => Describe(Arg(start, "--instance-ids")),
            "list-schedules" => Output("""{"Schedules":[]}"""),
            "describe-security-groups" => Output("""{"SecurityGroups":[]}"""),
            "describe-volumes" => Output("""{"Volumes":[]}"""),
            "create-security-group" => Output($$"""{"GroupId":"{{Group}}"}"""),
            "run-instances" => Output($$"""{"Instances":[{"InstanceId":"{{Instance}}"}]}"""),
            "terminate-instances" => Terminate(Arg(start, "--instance-ids")),
            "stop-instances" => SetState(Arg(start, "--instance-ids"), "stopped"),
            "wait" => Output(),
            "authorize-security-group-ingress" or "create-schedule" or "delete-schedule" or "delete-security-group" or "delete-volume"
                or "update-assume-role-policy" or "put-role-policy" => Output(),
            _ => throw new InvalidOperationException($"Unexpected AWS command {string.Join(' ', args)}")
        };
    }

    private CapturedChild Describe(string id) => Output(DescribeInstances(DescribedInstance(id, states.GetValueOrDefault(id) ?? "running")));

    private CapturedChild Terminate(string id)
    {
        states[id] = "shutting-down";
        return Output($$$"""{"TerminatingInstances":[{"InstanceId":"{{{id}}}","CurrentState":{"Name":"shutting-down"}}]}""");
    }

    private CapturedChild SetState(string id, string value)
    {
        states[id] = value;
        return Output();
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CheckIp(AwsFixture fixture) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            fixture.HttpRequests++;
            if (request.Method != HttpMethod.Get || request.RequestUri != new Uri("https://checkip.amazonaws.com"))
                throw new InvalidOperationException("Expected the public AWS clock and IP probe.");

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture.CheckIpBody) };
            response.Headers.Date = fixture.CheckIpDate;
            return Task.FromResult(response);
        }
    }
}
