#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI.AntigravityCli;
using Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;
using Cerith.TelemetryService.Providers.AI.ClaudeStatusline;
using Microsoft.Win32.SafeHandles;

namespace Cerith.TelemetryService;

internal sealed record StatusLineRelay(string Grant, string Source, IReadOnlyList<MetricDescriptor> Descriptors,
    Func<JsonElement, DateTimeOffset, byte[]> Filter,
    Func<JsonElement, DateTimeOffset, DateTimeOffset, MetricScope, IReadOnlyList<MetricSnapshot>> Project)
{
    internal static readonly StatusLineRelay Antigravity = new("antigravity-callback", AntigravityStatusLineRelay.Source,
        AntigravityStatusLineRelay.Descriptors, static (raw, _) => AntigravityStatusLineRelay.Filter(raw), AntigravityStatusLineRelay.Project);

    internal static readonly StatusLineRelay Claude = new("claude-callback", ClaudeStatusLineRelay.Source,
        ClaudeStatusLineRelay.Descriptors, ClaudeStatusLineRelay.Filter, ClaudeStatusLineRelay.Project);

    private const int FrameLimit = 2048;
    // Prefix of a frame read from the client on request. Unlike a redraw, an equal value is a new observation.
    private const byte Checked = (byte)'R';
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false, MaxDepth = 16 };
    private string Endpoint => MetricIpcProtocol.LocalPipeName + ".StatusLine.v1." + Grant;

    private static bool Invalid(Exception ex) => ex is JsonException or InvalidDataException or FormatException or
        InvalidOperationException or ArgumentException or OverflowException or KeyNotFoundException;

    // This short-lived process is invoked by the user's status line. It cannot start a service or enable a source.
    internal static async Task<int> CommandAsync(string[] args, Stream input, string local)
    {
        var route = args switch
        {
            ["--statusline", "claude-callback"] => Claude,
            ["--statusline", "antigravity-callback"] => Antigravity,
            _ => null
        };
        if (route is null) return 2;
        try
        {
            var policy = SourcePermissions.Load(local);
            if (route.Preflight(policy, SingleInstance.HasLoadedPolicy, static () => SingleInstance.ServiceClaimed) is int exit)
                return exit;
            return await route.ForwardAsync(input, route.Endpoint);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return 2; }
    }

    // agy disables its status line after 30 failed commands. When Cerith is closed,
    // leave the hook alive without reading stdin, starting a service or queuing data.
    // A running owner with a different policy is not an absent receiver.
    internal int? Preflight(SourcePermissions policy, Func<SourcePermissions, bool> loaded, Func<bool> claimed)
    {
        if (!policy.Enabled.Contains(Grant)) return 2;
        if (loaded(policy)) return null;
        return ReferenceEquals(this, Antigravity) && !claimed() ? 0 : 2;
    }

    internal byte[] ReadFrame(Stream input, DateTimeOffset? observedAt = null)
    {
        var bytes = new byte[256 * 1024 + 1];
        try
        {
            var count = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count == bytes.Length) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(bytes.AsMemory(0, count), Options);
            var frame = Filter(doc.RootElement, observedAt ?? DateTimeOffset.UtcNow);
            if (frame.Length is 0 or > FrameLimit) throw new InvalidDataException();
            return frame;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal async Task<int> ForwardAsync(Stream input, string endpoint)
    {
        byte[] frame;
        var status = 0;
        try { frame = ReadFrame(input); }
        catch (Exception ex) when (Invalid(ex))
        {
            // Clear a prior reading on bad input without sending any part of the offending event.
            frame = "null"u8.ToArray();
            status = 2;
        }
        catch (IOException) { return 2; }
        return await SendAsync(frame, endpoint) ? status : 2;
    }

    internal Task<int> ForwardCheckedAsync(byte[] frame) => ForwardCheckedAsync(frame, Endpoint);

    internal async Task<int> ForwardCheckedAsync(byte[] frame, string endpoint)
    {
        if (frame.Length >= FrameLimit) return 2;
        // The provider was already asked; a pipe busy with a status line must not waste that answer.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (await SendAsync([Checked, .. frame], endpoint)) return 0;
            await Task.Delay(200);
        }
        return 2;
    }

    private static async Task<bool> SendAsync(byte[] frame, string endpoint)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Anonymous);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            await pipe.ConnectAsync(60, timeout.Token);
            if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var session) || session != CurrentSession) return false;
            var ready = new byte[1];
            await pipe.ReadExactlyAsync(ready, timeout.Token);
            if (ready[0] != 1) return false;
            await pipe.WriteAsync(frame, timeout.Token);
            return true;
        }
        catch (Exception ex) when (Invalid(ex) || ex is IOException or UnauthorizedAccessException or
            OperationCanceledException or TimeoutException) { return false; }
    }

    internal async Task RunAsync(MetricRegistry registry, MetricBus bus, string local, CancellationToken stop, string? endpoint = null)
    {
        bool Enabled() => SourcePermissions.Load(local).Enabled.Contains(Grant);
        if (!Enabled() || stop.IsCancellationRequested) return;
        foreach (var descriptor in Descriptors)
            if (!ManualQuota.IsCallback(descriptor.Id, Source) || !registry.TryRegister(descriptor))
                throw new InvalidOperationException("Invalid status line descriptor.");

        using var server = NamedPipeMetricServer.CreatePipe(endpoint ?? Endpoint, exclusive: true);
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var state = new Receipts(this);
        var incoming = ReceiveAsync(server, lease.Token);
        var tick = timer.WaitForNextTickAsync(lease.Token).AsTask();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.WhenAny(incoming, tick);
                stop.ThrowIfCancellationRequested();
                var now = DateTimeOffset.UtcNow;
                if (!Enabled())
                {
                    await lease.CancelAsync();
                    foreach (var row in state.Revoke(now)) await bus.PublishAsync(row, stop);
                    return;
                }
                if (incoming.IsCompleted)
                {
                    if (await incoming is { } frame) state.Receive(frame, now);
                    incoming = ReceiveAsync(server, lease.Token);
                }
                // Bound publication and history traffic even if the command redraws rapidly.
                if (tick.IsCompleted)
                {
                    if (!await tick) return;
                    foreach (var row in state.Read(now)) await bus.PublishAsync(row, stop);
                    tick = timer.WaitForNextTickAsync(lease.Token).AsTask();
                }
            }
        }
        finally
        {
            await lease.CancelAsync();
            try { await incoming; }
            catch (OperationCanceledException) when (lease.IsCancellationRequested) { }
        }
    }

    private static async Task<ReadOnlyMemory<byte>?> ReceiveAsync(NamedPipeServerStream server, CancellationToken stop)
    {
        await server.WaitForConnectionAsync(stop);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(1));
        var count = 0;
        try
        {
            if (!GetNamedPipeClientSessionId(server.SafePipeHandle, out var session) || session != CurrentSession)
                return default;
            await server.WriteAsync(new byte[] { 1 }, deadline.Token);
            var bytes = new byte[FrameLimit + 1];
            while (count < bytes.Length)
            {
                var read = await server.ReadAsync(bytes.AsMemory(count), deadline.Token);
                if (read == 0) break;
                count += read;
            }
            if (count == 0) return null;
            return count > FrameLimit ? ReadOnlyMemory<byte>.Empty : bytes.AsMemory(0, count);
        }
        // No payload is no quota observation. Once a payload starts, an interrupted frame is invalid.
        catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !stop.IsCancellationRequested))
        {
            if (count == 0) return null;
            return ReadOnlyMemory<byte>.Empty;
        }
        finally { server.Disconnect(); }
    }

    private static uint CurrentSession
    {
        get { using var process = Process.GetCurrentProcess(); return (uint)process.SessionId; }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint id);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint id);

    internal sealed class Receipts(StatusLineRelay route, TimeProvider? clock = null)
    {
        private sealed record Window(MetricSnapshot[] Rows, long Started, bool Requested)
        {
            // A person asked for a requested reading and the card shows its age, so it may stay longer than a redraw.
            internal TimeSpan Lifetime => TimeSpan.FromMinutes(Requested ? 60 : 15);
            internal bool Expired { get; set; }
        }

        // Per Claude slot, not per host clock or account. Keep bounded evidence of which provider
        // resets we actually crossed. Overflow trades availability for safety only for older instants.
        private sealed class RetiredResets
        {
            private const int Capacity = 8;
            private readonly SortedSet<DateTimeOffset> _recent = [];
            private DateTimeOffset? _compactedThrough;

            internal void Add(DateTimeOffset reset)
            {
                if (reset <= _compactedThrough || !_recent.Add(reset) || _recent.Count <= Capacity) return;
                _compactedThrough = _recent.Min;
                _recent.Remove(_recent.Min);
            }

            internal string? Reason(DateTimeOffset reset) => _recent.Contains(reset) ? "callback_expired" :
                reset <= _compactedThrough ? "callback_reset_unverified" : null;
        }

        private readonly TimeProvider _clock = clock ?? TimeProvider.System;
        private Dictionary<string, Window> _windows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> _withdrawn = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RetiredResets> _retiredResets = new(StringComparer.Ordinal);
        private readonly Dictionary<MetricId, string> _windowErrors = [];
        private string _missing = "callback_waiting";

        internal void Receive(ReadOnlyMemory<byte> frame, DateTimeOffset received)
        {
            try
            {
                if (ReferenceEquals(route, Claude)) Expire(received);
                if (frame.Length is 0 or > FrameLimit) throw new InvalidDataException();
                var requested = frame.Span[0] == Checked;
                if (requested) frame = frame[1..];
                var started = _clock.GetTimestamp();
                using var doc = JsonDocument.Parse(frame, Options);
                var projected = route.Project(doc.RootElement, received, received, new());
                var next = projected.GroupBy(Slot).ToDictionary(g => g.Key, g => new Window(
                    g.OrderBy(p => p.MetricId.Value, StringComparer.Ordinal).ToArray(), started, requested), StringComparer.Ordinal);
                // A redraw is not a new account observation. Keep each unchanged window's original
                // receipt and expiry independently, even when another window has changed.
                _windowErrors.Clear();
                if (ReferenceEquals(route, Claude))
                {
                    foreach (var (key, window) in next)
                    {
                        // The normalised Claude group always contains its amount and an explicit provider reset.
                        var reset = window.Rows.Single(row => row.Value is { Kind: MetricValueKind.DateTimeOffset })
                            .Value!.Value.AsDateTimeOffset();
                        string? reason;
                        if (reset <= received)
                        {
                            RememberReset(key, reset);
                            reason = "callback_expired";
                        }
                        else reason = _retiredResets.GetValueOrDefault(key)?.Reason(reset);
                        if (reason is null) continue;
                        foreach (var row in window.Rows) _windowErrors[row.MetricId] = reason;
                        next.Remove(key);
                    }
                }
                // A status line omits limits before its first response. That says nothing about a reading a person asked for.
                Expire(received);
                if (!requested)
                    foreach (var (key, window) in _windows)
                        if (window is { Requested: true, Expired: false }) next.TryAdd(key, window);
                RememberWithdrawals(next);
                foreach (var (key, window) in next)
                {
                    var old = _windows.GetValueOrDefault(key);
                    var same = old is not null && window.Rows.Select(Reading).SequenceEqual(old.Rows.Select(Reading));
                    if (requested)
                    {
                        // An idle session can still redraw the value this reading replaced.
                        if (old is not null && !same) _withdrawn[key] = Fingerprint(old);
                    }
                    else if (same)
                        next[key] = old!;
                    else if (_withdrawn.TryGetValue(key, out var prior) && prior.AsSpan().SequenceEqual(Fingerprint(window)))
                    {
                        if (old is { Requested: true, Expired: false }) next[key] = old;
                        else next.Remove(key);
                    }
                    else
                        _withdrawn.Remove(key);
                }
                _windows = next;
                Expire(received);
                _missing = "callback_waiting";
            }
            catch (Exception ex) when (Invalid(ex))
            {
                RememberWithdrawals(null);
                _windows.Clear();
                _windowErrors.Clear();
                _missing = "callback_invalid";
            }
        }

        private void RememberReset(string key, DateTimeOffset reset)
        {
            if (!_retiredResets.TryGetValue(key, out var retired)) _retiredResets[key] = retired = new();
            retired.Add(reset);
        }

        // A reset may drop a group before the next timer tick. Keep only a replay marker
        // per withdrawn slot; never preserve an account, raw event or global clock floor.
        private void RememberWithdrawals(Dictionary<string, Window>? next)
        {
            foreach (var (key, window) in _windows)
                if (next is null || !next.ContainsKey(key))
                    _withdrawn[key] = Fingerprint(window);
        }

        private static byte[] Fingerprint(Window window) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            window.Rows.Select(row => new
            {
                Id = row.MetricId.Value,
                // An AGY percentage can be present in the frame but not in the existing Double
                // series. A null marker cannot collide with the bit pattern of a real zero.
                Bits = row.Source == AntigravityStatusLineRelay.Source && AntigravityProjectionFields.HasPrecisionGap(row)
                    ? (long?)null : row.Value!.Value.Kind switch
                {
                    MetricValueKind.Double => row.Value.Value.AsDouble() == 0d ? 0L :
                        BitConverter.DoubleToInt64Bits(row.Value.Value.AsDouble()),
                    MetricValueKind.Int64 => row.Value.Value.AsInt64(),
                    MetricValueKind.DateTimeOffset => row.Value.Value.AsDateTimeOffset().UtcTicks,
                    _ => throw new InvalidDataException()
                }
            })));

        private static string Slot(MetricSnapshot row) => row.MetricId.Value[..row.MetricId.Value.LastIndexOf('.')];
        private static (MetricId, MetricValue?, string?) Reading(MetricSnapshot row) => (row.MetricId, row.Value, row.ErrorCode);

        internal MetricSnapshot[] Revoke(DateTimeOffset now)
        {
            _windows.Clear();
            _withdrawn.Clear();
            _retiredResets.Clear();
            _windowErrors.Clear();
            _missing = "callback_revoked";
            return Read(now);
        }

        private void Expire(DateTimeOffset now)
        {
            foreach (var (key, window) in _windows)
            {
                var rows = window.Rows;
                var received = rows[0].ObservedAt;
                var wall = now - received;
                var elapsed = _clock.GetElapsedTime(window.Started);
                var age = elapsed > wall ? elapsed : wall;
                // Either clock can expire a receipt. A clock correction cannot extend or restore it.
                if (wall < TimeSpan.Zero || elapsed < TimeSpan.Zero || age >= window.Lifetime)
                    window.Expired = true;
                foreach (var row in rows)
                    if (row.Value is { Kind: MetricValueKind.DateTimeOffset } reset && reset.AsDateTimeOffset() - received <= age)
                    {
                        window.Expired = true;
                        if (ReferenceEquals(route, Claude)) RememberReset(key, reset.AsDateTimeOffset());
                    }
            }
        }

        internal MetricSnapshot[] Read(DateTimeOffset now)
        {
            Expire(now);
            var current = new Dictionary<MetricId, MetricSnapshot>();
            foreach (var window in _windows.Values)
                foreach (var row in window.Rows)
                    current[row.MetricId] = window.Expired ? Missing(row.MetricId, "callback_expired") : row;
            return route.Descriptors.Select(d => current.GetValueOrDefault(d.Id) ??
                Missing(d.Id, _windowErrors.GetValueOrDefault(d.Id) ?? _missing)).ToArray();

            MetricSnapshot Missing(MetricId id, string code) => new(id, null, now,
                code == "callback_invalid" ? MetricState.Error : MetricState.Unavailable, MetricConfidence.Unknown, route.Source, code);
        }
    }
}
