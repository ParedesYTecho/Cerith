#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService.Providers.AI;
using Cerith.TelemetryService.Providers.AI.Antigravity;
using Cerith.TelemetryService.Providers.AI.ArkAgentPlan;
using Cerith.TelemetryService.Providers.AI.CommandCode;
using Cerith.TelemetryService.Providers.AI.GitHubCopilot;
using Cerith.TelemetryService.Providers.AI.Kiro;
using Cerith.TelemetryService.Providers.AI.MistralBilling;
using Cerith.TelemetryService.Providers.AI.OpenCode;
using Cerith.TelemetryService.Providers.AI.OpenRouter;

namespace Cerith.TelemetryService;

internal static class Program
{
    private static async Task Main(string[] args)
    {
        if (args is ["--statusline", ..])
        {
            Environment.ExitCode = Console.IsInputRedirected
                ? await StatusLineRelay.CommandAsync(args, Console.OpenStandardInput(),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                : 2;
            return;
        }
        if (args is ["--refresh", ..])
        {
            // A game or other work goes first. The client started from here inherits it.
            using (var self = Process.GetCurrentProcess()) self.PriorityClass = ProcessPriorityClass.BelowNormal;
            Environment.ExitCode = await ClientRefresh.CommandAsync(args,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetEnvironmentVariable("PATH"));
            return;
        }
        if (args is ["--import", ..])
        {
            Environment.ExitCode = Console.IsInputRedirected
                ? QuotaImport.Command(args, Console.OpenStandardInput(), Console.Out,
                    args is [_, _, "--commit"] ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : "")
                : 2;
            if (Environment.ExitCode != 0) Console.Error.WriteLine("Import failed: check source, sample, time and folder.");
            return;
        }

        // The pre-scope UI launches with no arguments and cannot stop a scoped service.
        if (args.Length == 0 && SingleInstance.LegacyAppRunning ||
            args is [var argument, ..] && argument.StartsWith("--ipc-version=", StringComparison.Ordinal) &&
            argument != MetricIpcProtocol.LaunchArgument)
        {
            Console.Error.WriteLine("TelemetryService failed: incompatible_ipc");
            Environment.ExitCode = 2;
            return;
        }
        bool supervised = args is [_, MetricIpcProtocol.ConsentArgument, MetricIpcProtocol.WidgetControlArgument];
        if (supervised && !Console.IsInputRedirected)
        {
            Console.Error.WriteLine("TelemetryService failed: missing_widget_control");
            Environment.ExitCode = 2;
            return;
        }
        if (!TryParseTarget(args, out var processId))
        {
            Console.Error.WriteLine("TelemetryService failed: invalid_target_pid");
            Environment.ExitCode = 2;
            return;
        }

        using var stop = new CancellationTokenSource();
        using var owner = SingleInstance.TryClaimService();
        using var instance = owner is null ? null : SingleInstance.TryAcquire(SingleInstance.ServiceName, stop.Cancel);
        if (instance is null)
        {
            Console.Error.WriteLine("TelemetryService failed: already_running");
            Environment.ExitCode = 3;
            return;
        }

        try
        {
            if (supervised)
                await RunWithWidgetControlAsync(Console.OpenStandardInput(), stop, () => RunAsync(processId, stop));
            else await RunAsync(processId, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception)
        {
            Console.Error.WriteLine("TelemetryService failed: runtime_failure");
            Environment.ExitCode = 1;
        }
    }

    internal static async Task RunWithWidgetControlAsync(Stream input, CancellationTokenSource stop, Func<Task> run)
    {
        // The anonymous Windows pipe can do a blocking read. Never block startup or await
        // that read on service exit. EOF (widget crashed or closed for background use) is not a stop.
        var command = Task.Run(() => ReadWidgetStop(input));
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = Observe();
        try { await run().ConfigureAwait(false); }
        finally
        {
            ended.TrySetResult();
            await watcher.ConfigureAwait(false);
        }

        async Task Observe()
        {
            if (await Task.WhenAny(command, ended.Task).ConfigureAwait(false) == command && await command.ConfigureAwait(false))
                await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    internal static bool ReadWidgetStop(Stream input)
    {
        try { return input.ReadByte() == MetricIpcProtocol.WidgetStopByte; }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { return false; }
    }

    private static async Task RunAsync(int? processId, CancellationTokenSource stop)
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var sources = CreateSources(registry, bus, processId, stop);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Console.CancelKeyPress += (_, args) => { args.Cancel = true; stop.Cancel(); };
        var policy = SourcePermissions.Load(local);
        using var marker = SingleInstance.MarkPolicy(policy);
        await RunSourcesAsync(sources, policy, registry, bus, stop);
    }

    // Nothing here probes an installation or touches a user's data. Even a provider's
    // constructor can read credentials, start a process or discover hardware.
    internal static ServiceSources CreateSources(MetricRegistry registry, MetricBus bus,
        int? processId, CancellationTokenSource stop, string? importRoot = null, string? roamingRoot = null) => new(
        () => HistoryStore.OpenWriter(HistoryStore.DefaultPath, registry),
        () => new HardwareTelemetryProvider(registry, bus, readCpuFrequencyLimit: WindowsCpuFrequencyLimit.Read,
            readBattery: WindowsBattery.Read),
        () => new PresentMonTelemetryProvider(registry, bus, processId),
        () => new NamedPipeMetricServer(MetricIpcProtocol.LocalPipeName, bus, registry).RunAsync(stop.Token),
        new Dictionary<string, Func<Task>>(QuotaImport.Routes.ToDictionary(r => r.Grant, r => (Func<Task>)(() =>
            new QuotaImport.Reader(r, importRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                .RunAsync(registry, bus, stop.Token))), StringComparer.Ordinal)
        {
            ["antigravity-callback"] = () => StatusLineRelay.Antigravity.RunAsync(registry, bus,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), stop.Token),
            [ClaudeDesktopUsage.Grant] = () => new ClaudeDesktopUsageReader(
                importRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify),
                // An injected test root must never fall back to a real roaming profile.
                roamingRoot ?? (importRoot is null ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify) : "")).RunAsync(registry, bus, stop.Token),
            ["claude-callback"] = () => StatusLineRelay.Claude.RunAsync(registry, bus,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), stop.Token),
            ["codex"] = async () =>
            {
                using var codexQuotaProvider = new CodexQuotaProvider(registry, bus);
                await codexQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["cursor"] = async () =>
            {
                using var cursorQuotaProvider = new CursorQuotaProvider(registry, bus);
                await cursorQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["antigravity"] = async () =>
            {
                using var antigravityQuotaProvider = new AntigravityQuotaProvider(registry, bus);
                await antigravityQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["ark-coding-plan"] = async () =>
            {
                using var arkCodingPlanProvider = new ArkCodingPlanQuotaProvider(registry, bus);
                await arkCodingPlanProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["ark-agent-plan"] = async () =>
            {
                using var arkAgentPlanProvider = new ArkAgentPlanProvider(registry, bus);
                await arkAgentPlanProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["zcode"] = async () =>
            {
                using var zcodeQuotaProvider = new ZCodeQuotaProvider(registry, bus);
                await zcodeQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["github-copilot"] = async () =>
            {
                using var copilotQuotaProvider = new CopilotQuotaProvider(registry, bus);
                await copilotQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["opencode-go"] = async () =>
            {
                using var openCodeGoQuotaProvider = new OpenCodeGoQuotaProvider(registry, bus);
                await openCodeGoQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["kiro"] = async () =>
            {
                using var kiroQuotaProvider = new KiroQuotaProvider(registry, bus);
                await kiroQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["command-code"] = async () =>
            {
                using var commandCodeQuotaProvider = new CommandCodeQuotaProvider(registry, bus);
                await commandCodeQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["qoder-cn"] = async () =>
            {
                var qoderCnQuotaProvider = new QoderCnQuotaProvider(registry, bus);
                await qoderCnQuotaProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["mistral-billing"] = async () =>
            {
                using var mistralBilling = new MistralBillingProvider(registry, bus);
                await mistralBilling.RunAsync(stop.Token).ConfigureAwait(false);
            },
            [OpenRouterDaily.Grant] = async () =>
            {
                using var openRouter = new OpenRouterDailyProvider(registry, bus);
                await openRouter.RunAsync(stop.Token).ConfigureAwait(false);
            },
            ["opencode-activity"] = async () =>
            {
                var openCodeActivityProvider = new OpenCodeActivityProvider(registry, bus);
                await openCodeActivityProvider.RunAsync(stop.Token).ConfigureAwait(false);
            },
        });

    internal static async Task RunSourcesAsync(ServiceSources sources, SourcePermissions policy,
        MetricRegistry registry, MetricBus bus, CancellationTokenSource stop)
    {
        if (policy.State == SourcePolicyState.Invalid)
            Console.Error.WriteLine("Invalid or unreadable Cerith sources.json; all sources disabled.");
        var enabled = policy.Enabled;
        if (stop.IsCancellationRequested) return;
        using var history = enabled.Contains("history") ? OpenHistory(bus, sources.History) : null;
        if (stop.IsCancellationRequested) return;
        using var provider = enabled.Contains("hardware") ? sources.Hardware() : null;
        if (stop.IsCancellationRequested) return;
        using var gamingProvider = enabled.Contains("gaming") ? sources.Gaming() : null;

        if (stop.IsCancellationRequested) return;
        var server = sources.Server();
        if (server.IsCompleted) await server;
        var workers = new List<Task> { server };
        if (!stop.IsCancellationRequested && provider is not null)
        {
            var discovered = provider.Discovered;
            Console.WriteLine($"Hardware discovered: cpu={discovered.Cpu} gpu={discovered.Gpu} storage={discovered.Storage} network={discovered.Network}; zero means not discovered, cause unknown.");
            Console.WriteLine("Hardware diagnostics cannot detect all internal LibreHardwareMonitor failures or independently validate sensor truth.");
            var first = (await provider.PublishNextAsync(stop.Token)).ToString();
            Console.WriteLine($"Hardware sample: {first}");
            workers.Add(PublishAsync(provider, first, stop.Token));
        }
        if (!stop.IsCancellationRequested && gamingProvider is not null)
        {
            await gamingProvider.PublishNextAsync(stop.Token);
            workers.Add(PublishGamingAsync(gamingProvider, stop.Token));
        }
        foreach (var (id, start) in sources.Ai)
            if (!stop.IsCancellationRequested && enabled.Contains(id))
                workers.Add(KeepServiceAliveAfterProviderExitAsync(start, id, stop.Token));

        if (!stop.IsCancellationRequested && history is not null)
            workers.Add(KeepServiceAliveAfterProviderExitAsync(() => history.RunAsync(stop.Token), "history", stop.Token));
        if (!stop.IsCancellationRequested && enabled.Contains("history"))
            workers.Add(KeepServiceAliveAfterProviderExitAsync(
                () => HistoryRecorder.ReportLossAsync(history, registry, bus, stop.Token), "history-loss", stop.Token));
        if (!stop.IsCancellationRequested) Console.WriteLine($"TelemetryService ready: local pipe; {enabled.Count} grants.");

        try { await Task.WhenAny(workers); }
        finally { await stop.CancelAsync(); }

        try { await Task.WhenAll(workers); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("TelemetryService stopped.");
    }

    internal static HistoryRecorder? OpenHistory(MetricBus bus, Func<HistoryStore> open)
    {
        try
        {
            var store = open();
            return new HistoryRecorder(bus, store, HistoryRetention.Default, TimeSpan.FromSeconds(2), 16384);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            Console.Error.WriteLine("History disabled: store could not be opened; existing file preserved.");
            return null;
        }
    }

    internal static async Task KeepServiceAliveAfterProviderExitAsync(Func<Task> startProvider, string providerId,
        CancellationToken serviceStop)
    {
        var errorCode = "provider_stopped";
        try { await startProvider().ConfigureAwait(false); }
        catch (OperationCanceledException) when (serviceStop.IsCancellationRequested) { return; }
        catch (Exception) { errorCode = "provider_failure"; }

        if (serviceStop.IsCancellationRequested) return;
        Console.Error.WriteLine($"Telemetry provider stopped: {providerId}; {errorCode}");
        try { await Task.Delay(Timeout.InfiniteTimeSpan, serviceStop).ConfigureAwait(false); }
        catch (OperationCanceledException) when (serviceStop.IsCancellationRequested) { }
    }

    internal static bool TryParseTarget(string[] args, out int? processId)
    {
        processId = null;
        if (args.Length == 0 || args.Length is 2 or 3 && args[0] == MetricIpcProtocol.LaunchArgument &&
            args[1] == MetricIpcProtocol.ConsentArgument && (args.Length == 2 || args[2] == MetricIpcProtocol.WidgetControlArgument)) return true;
        if (args.Length != 2 || !StringComparer.Ordinal.Equals(args[0], "--pid") ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
            return false;
        processId = value;
        return true;
    }

    private static async Task PublishAsync(HardwareTelemetryProvider provider, string previous,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            var current = (await provider.PublishNextAsync(cancellationToken)).ToString();
            if (current != previous) Console.WriteLine($"Hardware sample: {current}");
            previous = current;
        }
    }

    private static async Task PublishGamingAsync(PresentMonTelemetryProvider provider,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await provider.PublishNextAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
