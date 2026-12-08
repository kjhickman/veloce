using DotMake.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using Veloce.Runner.Aws;
using Veloce.Runner.Commands;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();
        var interrupted = 0;
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            if (Interlocked.Increment(ref interrupted) == 1)
            {
                eventArgs.Cancel = true;
                cts.Cancel();
            }
        };
        Console.CancelKeyPress += cancel;
        try
        {
            Cli.Ext.ConfigureServices(RegisterServices);
            var settings = new CliSettings { ProcessTerminationTimeout = null };
            var exitCode = await Cli.RunAsync<RootCommand>(args, settings, cancellationToken: cts.Token);
            if (cts.IsCancellationRequested)
                return 130;
            return exitCode == 1 && Cli.Parse<RootCommand>(args, settings).ParseResult.Errors.Count > 0 ? 2 : exitCode;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return 130;
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return cts.IsCancellationRequested ? 130 : 2;
        }
        catch (Exception ex) when (ex is RunnerException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return cts.IsCancellationRequested ? 130 : 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    internal static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<IChildProcesses, ChildProcesses>();
        services.AddSingleton<EngineSources>();
        services.AddSingleton<TournamentWorker>();
        services.AddSingleton<ExecutionHosts>();
        services.AddSingleton<ResultStore>();
        services.AddSingleton<TournamentRunner>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
        services.AddSingleton(provider => new OpeningBookStore(new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
            provider.GetRequiredService<TimeProvider>(), OpeningBooks.All));
        services.AddSingleton<AwsCli>();
        services.AddSingleton<Ec2Leases>();
        services.AddSingleton<RunnerImages>();
        services.AddSingleton<RemoteJobClient>();
        services.AddSingleton<IAwsHostProvider, AwsHosts>();
        services.AddSingleton<RemoteJobProtocol>();
        services.AddSingleton<IRemoteWorkerProtocol>(provider => provider.GetRequiredService<RemoteJobProtocol>());
    }
}
