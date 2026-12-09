using System.IO.Compression;
using System.Text.Json;
using Veloce.Runner.Aws;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Aws;

public class RunnerImagesTests
{
    [Test]
    public async Task PinnedImageStaysFreshAcrossInstanceDefaultChanges()
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        RunnerFixture.Write(repo.Root, "global.json", "sdk");
        var book = RunnerFixture.Write(repo.Root, "data/openings/8moves_v3.pgn", "book");
        var catalog = RunnerFixture.Write(repo.Root, "src/Veloce.Runner/Domain/OpeningBooks.cs", "catalog v1");
        var worker = RunnerFixture.Write(repo.Root, "src/Veloce.Runner/Remote/RemoteJobProtocol.cs", "worker v1");
        var tools = RunnerFixture.Write(repo.Root, "tools/runner/engines.json", "engines v1");
        var domain = RunnerFixture.Write(repo.Root, "src/Veloce.Runner/Domain/AwsTypes.cs", "c7a.16xlarge");
        var sourceHash = RunnerImages.ComputeSourceHash(repo);
        Pin(repo, AwsFixture.Image, sourceHash!);

        await File.WriteAllTextAsync(domain, "hpc6a.48xlarge");
        RunnerFixture.Write(repo.Root, "src/Veloce.Runner/Aws/AwsCli.cs", "orchestration change");
        RunnerFixture.Write(repo.Root, "src/Veloce.Runner/Commands/AwsCommands.cs", "cli-only change");
        RunnerFixture.Write(repo.Root, "src/Veloce.Runner/bin/debug/Veloce.Runner.dll", "build output");
        RunnerFixture.Write(repo.Root, "src/Veloce.Runner/obj/assets.json", "restore output");

        await File.WriteAllTextAsync(book, "edited book");
        await Assert.That(RunnerImages.Resolve(repo, null).Image).IsEqualTo(AmiId.Parse(AwsFixture.Image));
        await Assert.That(RunnerImages.Resolve(repo, null).IsStale).IsFalse();
        await File.WriteAllTextAsync(catalog, "catalog v2");
        await Assert.That(RunnerImages.Resolve(repo, null).IsStale).IsTrue();
        await File.WriteAllTextAsync(catalog, "catalog v1");
        await File.WriteAllTextAsync(worker, "worker v2");
        await Assert.That(RunnerImages.Resolve(repo, null).IsStale).IsTrue();
        await File.WriteAllTextAsync(worker, "worker v1");
        await File.WriteAllTextAsync(tools, "engines v2");
        await Assert.That(RunnerImages.Resolve(repo, null).IsStale).IsTrue();
        RunnerFixture.Write(repo.Root, "artifacts/runner/images/aws/us-east-2.json", "not JSON");
        await Assert.That(() => RunnerImages.Resolve(repo, null)).Throws<UsageException>().WithMessageContaining("aws-build-image");
    }

    [Test]
    [Arguments("c7a.16xlarge", 64)]
    [Arguments("hpc6a.48xlarge", 96)]
    public async Task ResolveIsOfflineAndKeysTheProfileByRegionTypeAndImage(string type, int cores)
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var hosts = new AwsHosts(aws.Leases, new RemoteJobClient(aws.Processes, aws.Clock));
        var target = new Target.Aws(Ec2InstanceType.ForMatch(type), null, LeaseLifetime.Default);

        await Assert.That(() => hosts.Resolve(target, repo, OpeningBooks.EightMoves.Book)).Throws<UsageException>().WithMessageContaining("aws-build-image");
        var host = hosts.Resolve(target with { Image = AmiId.Parse(AwsFixture.Image) }, repo, OpeningBooks.EightMoves.Book);
        await Assert.That(host.Profile.TargetKey).IsEqualTo($"aws:us-east-2:{type}");
        await Assert.That(host.Profile.RuntimeKey).IsEqualTo(AwsFixture.Image);
        await Assert.That(host.Profile.EngineRid).IsEqualTo("linux-x64");
        await Assert.That(host.Profile.Cores).IsEqualTo(cores);
        await Assert.That(aws.Calls.Count).IsEqualTo(0);
        await Assert.That(aws.HttpRequests).IsEqualTo(0);
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(true, true)]
    [Arguments(false, false)]
    public async Task BuildPinsTheImageOnlyAfterVerifiedBuilderRelease(bool terminated, bool ambiguousCapture)
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        RunnerFixture.Write(repo.Root, "global.json", "sdk");
        var payloadContents = "synthetic Docker payload";
        const string baseId = "ami-0123456789abcdef1";
        var uploads = 0;
        var baked = false;
        string? readByName = null;
        aws.Processes.Stream = async (start, _, ct) =>
        {
            if (start.FileName == "docker")
            {
                await Assert.That(AwsFixture.Arg(start, "--platform")).IsEqualTo("linux/amd64");
                await Assert.That(AwsFixture.Arg(start, "--target")).IsEqualTo("payload");
                var path = AwsFixture.Arg(start, "--output")["type=tar,dest=".Length..];
                await File.WriteAllTextAsync(path, payloadContents, ct);
            }
            else
            {
                await Assert.That(start.FileName).IsEqualTo("ssh");
                await Assert.That(start.ArgumentList[^1]).Contains("sudo -n /opt/veloce/bake-ami.sh");
                baked = true;
            }
            return RunnerFixture.Success;
        };
        aws.Override = (start, _) =>
        {
            if (start.FileName == "scp")
            {
                uploads++;
                using var file = File.OpenRead(start.ArgumentList[^2]);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                if (reader.ReadToEnd() != payloadContents)
                    throw new InvalidOperationException("The builder received a different payload than Docker exported.");
                return AwsFixture.Output();
            }

            if (start.FileName != "aws")
                return null;

            return start.ArgumentList[1] switch
            {
                "get-parameter" => AwsFixture.Output($$"""{"Parameter":{"Value":"{{baseId}}" } }"""),
                "stop-instances" when !baked => throw new InvalidOperationException("The builder stopped before the bake completed."),
                "create-image" when ambiguousCapture => AwsFixture.Output(code: 255, error: "response lost"),
                "create-image" => AwsFixture.Output($$"""{"ImageId":"{{AwsFixture.Image}}"}"""),
                "describe-images" => Available(),
                "terminate-instances" when !terminated => AwsFixture.Rejected("UnauthorizedOperation"),
                _ => null
            };

            CapturedChild Available()
            {
                if (start.ArgumentList.Contains("--filters"))
                    readByName = AwsFixture.Arg(start, "--filters");
                return AwsFixture.Output($$"""{"Images":[{"ImageId":"{{AwsFixture.Image}}","State":"available","RootDeviceName":"/dev/sda1","Architecture":"x86_64"}]}""");
            }
        };

        var images = new RunnerImages(aws.Cli, aws.Leases, aws.Processes, aws.Clock);
        var run = () => images.BuildAsync(repo, SshCidr.Parse("192.0.2.10/32"), aws.Lines.Add, default);
        if (terminated)
        {
            await Assert.That(await run()).IsEqualTo(AmiId.Parse(AwsFixture.Image));
            var pinned = RunnerImages.Resolve(repo, null);
            await Assert.That(pinned.Image).IsEqualTo(AmiId.Parse(AwsFixture.Image));
            await Assert.That(pinned.IsStale).IsFalse();
            await Assert.That(pinned.Books!.SetEquals(OpeningBooks.All.Select(book => book.Book))).IsTrue();
        }
        else
        {
            await Assert.That(async () => await run()).Throws<RunnerException>().WithMessageContaining("Could not confirm termination");
            await Assert.That(() => RunnerImages.Resolve(repo, null)).Throws<UsageException>();
        }

        await Assert.That(uploads).IsEqualTo(1);
        using var launch = JsonDocument.Parse(aws.Launches.Single().Json);
        await Assert.That(launch.RootElement.GetProperty("InstanceType").GetString()).IsEqualTo("t3.medium");
        await Assert.That(launch.RootElement.GetProperty("ImageId").GetString()).IsEqualTo(baseId);
        await Assert.That(aws.Calls[aws.Index("ssh")].ArgumentList[^1]).DoesNotContain("nproc");
        var capture = aws.Calls[aws.Index("create-image")];
        await Assert.That(aws.Index("create-schedule") < aws.Index("ssh")
            && aws.Index("stop-instances") < aws.Index("wait")
            && aws.Index("wait") < aws.Index("create-image")).IsTrue();
        await Assert.That(aws.Index("describe-images") < aws.Index("terminate-instances")).IsTrue();
        await Assert.That(readByName).IsEqualTo(ambiguousCapture ? $"Name=name,Values={AwsFixture.Arg(capture, "--name")}" : null);
    }

    [Test]
    public async Task PinnedImageMustHoldTheBookBeforeAnyAwsCallUnlessTheImageIsExplicit()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var hosts = new AwsHosts(aws.Leases, new RemoteJobClient(aws.Processes, aws.Clock));
        var target = new Target.Aws(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.Default);
        var eightMoves = OpeningBooks.EightMoves.Book;
        var uho = OpeningBooks.UhoLichess.Book;

        PinBooks(repo, eightMoves.Token);
        await Assert.That(hosts.Resolve(target, repo, eightMoves).Profile.RuntimeKey).IsEqualTo(AwsFixture.Image);
        await Assert.That(() => hosts.Resolve(target, repo, uho)).Throws<UsageException>()
            .WithMessageContaining($"The pinned runner AMI {AwsFixture.Image} does not contain opening book UHO_Lichess_4852_v1.epd. Run 'just aws-build-image'.");
        await Assert.That(hosts.Resolve(target with { Image = AmiId.Parse(AwsFixture.Image) }, repo, uho).Profile.RuntimeKey).IsEqualTo(AwsFixture.Image);

        Pin(repo, AwsFixture.Image, "receipt from before book pins");
        await Assert.That(() => hosts.Resolve(target, repo, eightMoves)).Throws<UsageException>()
            .WithMessageContaining("does not contain opening book 8moves_v3.pgn");
        PinBooks(repo, "../" + eightMoves.Token);
        await Assert.That(() => hosts.Resolve(target, repo, eightMoves)).Throws<UsageException>().WithMessageContaining("No pinned runner AMI");
        await Assert.That(aws.Calls.Count).IsEqualTo(0);
    }

    private static void Pin(Repository repo, string image, string hash) =>
        RunnerFixture.Write(repo.Root, "artifacts/runner/images/aws/us-east-2.json", JsonSerializer.Serialize(new
        {
            image, sourceHash = hash
        }));

    private static void PinBooks(Repository repo, params string[] books) =>
        RunnerFixture.Write(repo.Root, "artifacts/runner/images/aws/us-east-2.json", JsonSerializer.Serialize(new
        {
            image = AwsFixture.Image, sourceHash = "any", books
        }));
}
