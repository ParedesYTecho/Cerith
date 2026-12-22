#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Documents;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public partial class App
{
    // Fixed examples, no provider clients or account files. Keys and types follow product descriptors.
    private sealed record QuotaSample(string Id, string Title, MetricValue? Value, MetricValueKind Kind,
        string Semantic, string Source, MetricState State, string? Unit = null, string? Code = null);

    private static readonly DateTimeOffset Anchor = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private sealed class QuotaClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Anchor;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static TimeSpan DurationFor(string id) =>
        id.Contains("weekly", StringComparison.Ordinal) || id.Contains("seven_day", StringComparison.Ordinal) ||
        id.Contains("secondary", StringComparison.Ordinal) ? TimeSpan.FromDays(7) : TimeSpan.FromHours(5);

    private static QuotaSample[] QuotaExamples()
    {
        const string codex = "Codex.Usage.ReadOnly.v1", claude = "Claude.StatusLine.Callback.v1",
            agy = "Antigravity.StatusLine.Callback.v1";
        var reset = MetricValue.From(Anchor.AddHours(2));
        static QuotaSample P(string id, string label, double n, string source) =>
            new(id, label, MetricValue.From(n), MetricValueKind.Double, "quota_remaining", source, MetricState.Fresh, "%");
        QuotaSample R(string id, string label, string source) =>
            new(id, label, reset, MetricValueKind.DateTimeOffset, "timestamp", source, MetricState.Fresh);
        var rows = new List<QuotaSample>
        {
            P("ai.codex.quota.primary.remaining", "Codex Primary Quota Remaining", 77, codex),
            new("ai.codex.quota.secondary.remaining", "Codex Secondary Quota Remaining", null, MetricValueKind.Double,
                "quota_remaining", codex, MetricState.Unavailable, "%", "cache_expired"),
            R("ai.codex.quota.primary.reset", "Codex Primary Reset At", codex),
            P("ai.claude-callback.quota.five_hour.remaining", "Claude Plan 5h Remaining", 61, claude),
            P("ai.claude-callback.quota.seven_day.remaining", "Claude Plan 7d Remaining", 0, claude),
            R("ai.claude-callback.quota.five_hour.reset", "Claude Plan 5h Reset", claude),
            P(ClaudeDesktopUsage.FiveHour.Value, "Claude Desktop 5h remaining (cache)", 24, ClaudeDesktopUsage.Source),
            new(ClaudeDesktopUsage.SevenDay.Value, "Claude Desktop 7d remaining (cache)", null, MetricValueKind.Double,
                "quota_remaining", ClaudeDesktopUsage.Source, MetricState.Unavailable, "%", "desktop_expired"),
            P("ai.antigravity-callback.quota.gemini-5h.remaining", "Antigravity statusLine local capture Gemini 5h remaining", 86, agy),
            new("ai.antigravity-callback.quota.gemini-weekly.remaining_count", "Antigravity statusLine local capture Gemini weekly remaining count",
                MetricValue.From(12L), MetricValueKind.Int64, "quota_remaining_count", agy, MetricState.Fresh),
            R("ai.antigravity-callback.quota.gemini-5h.reset", "Antigravity statusLine local capture Gemini 5h reset", agy)
        };
        return rows.ToArray();
    }

    private async Task<int> VerifyQuotaPresentation(bool capture, string? resetFormat = null)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        using var hardLimit = new Timer(_ => Environment.Exit(4), null, 120000, Timeout.Infinite);
        using var guard = new HiddenQuotaGuard();
        guard.Verify(null);
        using var bus = new MetricBus(4);
        var samples = QuotaExamples();
        var registry = new MetricRegistry();
        foreach (var s in samples)
            if (!registry.TryRegister(new(new(s.Id), s.Title, s.Semantic, s.Kind, unit: s.Unit)))
                throw new InvalidDataException("Duplicate fixture descriptor");
        // Registration advertises capabilities even for completely unreported Antigravity buckets.
        foreach (var (bucket, title) in new[] { ("gemini-5h", "Gemini 5h"), ("gemini-weekly", "Gemini weekly"),
                    ("3p-5h", "3P 5h"), ("3p-weekly", "3P weekly") })
        {
            foreach (var (suffix, label, semantic, kind, unit) in new[] {
                ("remaining", "remaining", "quota_remaining", MetricValueKind.Double, "%"),
                ("remaining_count", "remaining count", "quota_remaining_count", MetricValueKind.Int64, (string?)null),
                ("reset", "reset", "timestamp", MetricValueKind.DateTimeOffset, null),
                ("used", "used", "quota_used_percent", MetricValueKind.Double, "%") })
            {
                var id = new MetricId($"ai.antigravity-callback.quota.{bucket}.{suffix}");
                if (!registry.TryGet(id, out _))
                    registry.TryRegister(new(id, $"Antigravity statusLine local capture {title} {label}", semantic, kind, unit: unit));
            }
        }
        var pipe = $"Cerith-QA-Quota-{Guid.NewGuid():N}";
        using var life = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(life.Token);
        var output = capture ? Directory.CreateTempSubdirectory("Cerith-Synthetic-Quotas-").FullName : null;

        var note = new List<string> { "Synthetic values only; actual compiled WinUI controls; no real quota or provider connection." };
        Window? window = null;
        try
        {
            // Check the peer before handing this one-off name to production reader code.
            using (var probe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                       PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await probe.ConnectAsync(3000, limit.Token);
                if (!GetNamedPipeServerProcessId(probe.SafePipeHandle, out uint pid) || pid != (uint)Environment.ProcessId)
                    throw new InvalidOperationException("Fixture peer not owned by this process; refusing to run");
            }
            guard.Verify(null);
            var presets = QuotaPreset.Added([], ["codex", "claude-callback", "claude-desktop", "antigravity-callback"]);
            if (presets.Length != 4) throw new InvalidDataException("Expected 4 enabled fixture routes");
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            foreach (var size in resetFormat is not null ? new[] { new Size(360, 340), new Size(360, 480) } :
                new[] { new Size(360, 340), new Size(360, 480), new Size(720, 600) })
            foreach (var page in presets)
            {
                guard.Verify(window);
                var pane = new QuotaPreviewPane();
                var root = new Grid { RequestedTheme = theme, Width = size.Width, Height = size.Height };
                root.Background = (Brush)((ResourceDictionary)Resources.ThemeDictionaries[theme.ToString()])["CerithSurfaceBrush"];
                root.Children.Add(pane);
                window ??= new Window(); // No Activate/Show; no MainWindow, tray, service supervision or profile.
                window.Content = root;
                var selected = presets.IndexOf(page);
                using var pageLifetime = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                var clock = new QuotaClock();
                var connection = new MetricConnectionAttempt();
                var subs = page.Composition.Rows.Select(r => new MetricSubscription(new(r.Id), connection, pipe, clock)).ToArray();
                var readers = Task.WhenAll(subs.Select(s => s.RunAsync(pageLifetime.Token)));
                int confirmations = 0;
                var show = pane.ShowAsync(presets, pipe, () => { Interlocked.Increment(ref confirmations); return true; },
                    limit.Token, subs, selected: selected);
                try
                {
                    var expected = samples.Where(s => page.Composition.Rows.Any(r => r.Id == s.Id)).ToArray();
                    var stack = (StackPanel)pane.FindName("Readings");
                    var picker = (ComboBox)pane.FindName("Picker");
                    var key = $"{theme}-{(int)size.Width}x{(int)size.Height}-{page.Grant}";
                    void Layout()
                    {
                        root.Measure(size);
                        root.Arrange(new Rect(0, 0, size.Width, size.Height));
                        root.UpdateLayout();
                    }
                    string[] Visible() => stack.Children.OfType<MetricReadout>().Where(r => r.Visibility == Visibility.Visible)
                        .Select(AutomationProperties.GetName).ToArray();
                    string CheckResetPresentation()
                    {
                        if (resetFormat is null) return "";
                        var compact = resetFormat == "compact";
                        var summary = new List<string>();
                        foreach (var row in stack.Children.OfType<MetricReadout>().Where(r => r.Visibility == Visibility.Visible))
                        {
                            var text = (TextBlock)row.FindName("ValueText");
                            var label = ((TextBlock)row.FindName("LabelText")).Text;
                            var reset = expected.FirstOrDefault(e => e.Kind == MetricValueKind.DateTimeOffset && e.Title == label);
                            if (reset is null)
                            {
                                if (text.FontSize != 26) throw new InvalidDataException("A balance lost its 26-DIP emphasis");
                                continue;
                            }
                            var local = reset.Value!.Value.AsDateTimeOffset().ToLocalTime();
                            var run = ((Run)row.FindName("ValueRun")).Text;
                            var visible = compact ? local.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture) : ExpectedValue(reset);
                            var detail = ExpectedValue(reset, compact);
                            var tooltip = ToolTipService.GetToolTip(text);
                            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(row) ?? new FrameworkElementAutomationPeer(row);
                            if (run != visible || text.FontSize != (compact ? 16 : 26) ||
                                !peer.GetName().StartsWith(label + ", " + detail + ",", StringComparison.Ordinal) ||
                                (compact ? !Equals(tooltip, detail) : tooltip is not null))
                                throw new InvalidDataException($"Reset presentation mismatch {resetFormat}: {run}; {text.FontSize}; {peer.GetName()}; {tooltip}");
                            summary.Add($"reset={run}; font={text.FontSize}; exact={detail}; tooltip={tooltip ?? "(none)"}; amountHeight={text.ActualHeight:0.0}");
                        }
                        return summary.Count == 0 ? "" : "; " + string.Join("; ", summary);
                    }
                    async Task Save(string tag)
                    {
                        guard.Verify(window);
                        var resetEvidence = CheckResetPresentation();
                        if (output != null) await Capture(root, Path.Combine(output, tag + ".png"));
                        guard.Verify(window);
                        var scroll = (ScrollViewer)pane.FindName("Scroll");
                        var waiting = (TextBlock)pane.FindName("Waiting");
                        note.Add($"PASS {tag}: {string.Join(" | ", Visible())}; " +
                            $"scrollY={scroll.VerticalOffset:0}/{scroll.ScrollableHeight:0}; " +
                            $"notice={(waiting.Visibility == Visibility.Visible ? waiting.Text : "(none)")}{resetEvidence}");
                    }
                    if (page.Grant == "antigravity-callback")
                    {
                        // Allow two render iterations with a confirmed grant and registered descriptors, no samples.
                        for (int i = 0; Volatile.Read(ref confirmations) < 3 || subs.Any(s => s.Descriptor is null); i++)
                        {
                            if (i > 90 || show.IsCompleted || server.IsCompleted)
                                throw new InvalidDataException("Never observed the connected empty Antigravity view");
                            guard.Verify(window);
                            Layout();
                            await Task.Delay(60, limit.Token);
                        }
                        await Task.Delay(75, limit.Token);
                        Layout();
                        if (Visible().Any(a => !a.Contains(", \u2014,", StringComparison.Ordinal)))
                            throw new InvalidDataException("An unreported meter unexpectedly acquired a value");
                        await Save(key + "-empty");
                    }
                    bool IsNamed(QuotaSample sample, string name) =>
                        name.StartsWith(sample.Title + ", " + ExpectedValue(sample, resetFormat == "compact") + ",",
                            StringComparison.Ordinal) ||
                        (resetFormat is null && sample.Kind == MetricValueKind.DateTimeOffset &&
                            name.StartsWith(sample.Title + ", " + ExpectedValue(sample, true) + ",",
                                StringComparison.Ordinal));
                    string[] actual = [];
                    for (int attempt = 0; attempt < 75; attempt++)
                    {
                        guard.Verify(window);
                        if (show.IsCompleted) { await show; throw new InvalidDataException("Page stopped early"); }
                        if (server.IsCompleted) { await server; throw new InvalidDataException("Fixture peer stopped early"); }
                        foreach (var s in expected)
                            await bus.PublishAsync(new(new(s.Id), s.Value,
                                Anchor,
                                s.Source != "Codex.Usage.ReadOnly.v1" && s.Value is not null ? MetricState.Stale : s.State,
                                s.Value is null || s.Source != "Codex.Usage.ReadOnly.v1" ? MetricConfidence.Unknown : MetricConfidence.Measured,
                                s.Source, s.Code) { WindowDuration = DurationFor(s.Id) }, limit.Token);
                        Layout();
                        await Task.Delay(75, limit.Token);
                        actual = Visible();
                        if (expected.All(s => actual.Any(a => IsNamed(s, a))) && subs.All(sub => sub.Descriptor is not null ||
                                !registry.TryGet(sub.MetricId, out _))) break;
                        if (attempt == 74) throw new InvalidDataException($"Missing UI readings on {page.Grant}: {string.Join(" | ", actual)}");
                    }
                    guard.Verify(window);
                    var knownLabels = registry.GetSnapshot().Select(d => d.DisplayName + ", ").ToArray();
                    var unreported = actual.Where(a => !expected.Any(s => a.StartsWith(s.Title + ", ", StringComparison.Ordinal))).ToArray();
                    if (unreported.Any(a => !knownLabels.Any(l => a.StartsWith(l, StringComparison.Ordinal)) ||
                        !a.Contains(", \u2014,", StringComparison.Ordinal)) || !Equals(picker.SelectedItem, page.Label) ||
                        ((TextBlock)pane.FindName("Waiting")).Visibility == Visibility.Visible)
                        throw new InvalidDataException("Unexpected selection, row count or waiting state.");
                    await Save(key);
                    if (size.Height == 480 && theme == ElementTheme.Dark && page.Grant == "antigravity-callback")
                    {
                        // Different pipes deliver independently. A reset withdrawal may arrive before the numeric sibling.
                        var reset = expected.Single(s => s.Kind == MetricValueKind.DateTimeOffset);
                        var id = new MetricId(reset.Id);
                        var receiver = subs.Single(s => s.MetricId == id);
                        async Task Frame(string tag, MetricSnapshot frame)
                        {
                            clock.Now = frame.ObservedAt;
                            await bus.PublishAsync(frame, limit.Token);
                            for (int i = 0; receiver.Snapshot?.ObservedAt != frame.ObservedAt; i++)
                            {
                                if (i > 75 || show.IsCompleted || server.IsCompleted)
                                    throw new InvalidDataException("Transition did not enter the quota reader");
                                guard.Verify(window);
                                await Task.Delay(50, limit.Token);
                            }
                            var target = Volatile.Read(ref confirmations) + 2;
                            for (int i = 0; Volatile.Read(ref confirmations) < target; i++)
                            {
                                if (i > 75 || show.IsCompleted || server.IsCompleted)
                                    throw new InvalidDataException("Transition did not reach the presentation tick");
                                guard.Verify(window);
                                await Task.Delay(50, limit.Token);
                            }
                            await Task.Delay(80, limit.Token);
                            Layout();
                            await Save(key + "-" + tag);
                        }
                        await Frame("expired", new(id, null, Anchor.AddSeconds(1), MetricState.Unavailable,
                            MetricConfidence.Unknown, reset.Source, "callback_expired"));
                        if (!Visible().Any(a => a.Contains(", 12,", StringComparison.Ordinal)))
                            throw new InvalidDataException("An unrelated group's integer quota vanished on group expiry");
                        await Frame("invalid", new(id, null, Anchor.AddSeconds(2), MetricState.Error,
                            MetricConfidence.Unknown, reset.Source, "callback_invalid"));
                        await Frame("revoked", new(id, null, Anchor.AddSeconds(3), MetricState.Unavailable,
                            MetricConfidence.Unknown, reset.Source, "callback_revoked"));
                        await Frame("recovered", new MetricSnapshot(id, reset.Value, Anchor.AddSeconds(4), MetricState.Stale,
                            MetricConfidence.Unknown, reset.Source) { WindowDuration = DurationFor(reset.Id) });
                        if (!Visible().Any(a => IsNamed(reset, a)))
                            throw new InvalidDataException("Reported reset did not return after a new observation");
                    }
                    if (size.Height == 340 && page.Grant == "antigravity-callback")
                    {
                        var scroll = (ScrollViewer)pane.FindName("Scroll");
                        // The last rows can appear after the previous layout pass.
                        Layout();
                        if (scroll.ScrollableHeight > 1)
                        {
                            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                            await Task.Delay(90, limit.Token);
                            Layout();
                            if (scroll.VerticalOffset <= 0) throw new InvalidDataException("Antigravity reset row unreachable");
                            await Save(key + "-scrolled");
                        }
                    }
                }
                finally { pane.Dismiss(); pageLifetime.Cancel(); await Task.WhenAll(show, readers); window.Content = null; }
            }
            guard.Verify(window);
            if (output != null) File.WriteAllLines(Path.Combine(output, "observations.txt"), note);
            Console.WriteLine($"PASS {note.Count - 1} scenes; {output}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
        finally { life.Cancel(); await server; }
    }

    private static string ExpectedValue(QuotaSample s, bool compact = false) => s.Value is not { } v ? "\u2014" : s.Kind switch
    {
        MetricValueKind.DateTimeOffset => v.AsDateTimeOffset().ToLocalTime().ToString(compact ?
            "d MMMM yyyy HH:mm:ss.FFFFFFF 'UTC'zzz" : "d MMM yyyy HH:mm:ss.FFFFFFF zzz", CultureInfo.CurrentCulture),
        MetricValueKind.Int64 => v.AsInt64().ToString(CultureInfo.InvariantCulture),
        _ => v.AsDouble().ToString("0.00", CultureInfo.InvariantCulture) + " %"
    };

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverPid);

    // Watch only this PID for foreground activity. Never inspect another process's window title or pixels.
    private sealed class HiddenQuotaGuard : IDisposable
    {
        private delegate void EventProc(IntPtr hook, uint type, IntPtr hwnd, int obj, int child, uint thread, uint time);
        private readonly EventProc _callback;
        private readonly IntPtr _hook;
        private bool _foregroundEvent;

        internal HiddenQuotaGuard()
        {
            _callback = (_, _, _, _, _, _, _) => _foregroundEvent = true;
            _hook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, (uint)Environment.ProcessId, 0, 0);
            if (_hook == IntPtr.Zero) throw new InvalidOperationException("Foreground guard unavailable; aborting");
        }
        internal void Verify(Window? window)
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (_foregroundEvent || pid == (uint)Environment.ProcessId || window?.AppWindow.IsVisible == true)
                throw new InvalidOperationException("Window safety check failed; no further captures");
        }
        public void Dispose() => UnhookWinEvent(_hook);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint low, uint high, IntPtr module,
            EventProc callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
    }
}
