#nullable enable

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.OpenRouter;

// Only GET /key. Daily free-model requests are not credits, a model guarantee or a reset timestamp.
internal sealed class OpenRouterDailyProvider : IDisposable
{
    private const int ResponseLimit = 64 * 1024;
    private static readonly Uri Endpoint = new("https://openrouter.ai/api/v1/key");
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly MetricDescriptor Descriptor = new(OpenRouterDaily.Remaining,
        "OpenRouter free requests left (UTC day)", "quota_remaining_count", MetricValueKind.Int64,
        "Free-model tier allowance. Account and endpoint exemptions can differ; access is not guaranteed.", "requests");

    private sealed record Observation(long Remaining, DateTimeOffset At, long Timestamp);
    private sealed record Reply(Observation? Data, string? Code, TimeSpan? RetryAfter = null, bool IneligibleKey = false);

    private readonly MetricBus _bus;
    private readonly Func<string?> _readKey;
    private readonly TimeProvider _clock;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly byte[] _fingerprint = new byte[SHA256.HashSizeInBytes];
    private MetricScope? _owner;
    private MetricScope? _requestOwner;
    private Task<Reply>? _request;
    private CancellationTokenSource? _requestStop;
    private Observation? _cached;
    private string? _failure;
    private bool _ineligibleKey;
    private long? _lastPoll;
    private static readonly TimeSpan DeniedRecheck = TimeSpan.FromHours(1);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(int.MaxValue);
    private static readonly TimeSpan UnusableRetryAfter = TimeSpan.FromDays(1);
    private TimeSpan _delay = Interval;
    private int _failures;
    private int _running;
    private int _disposed;

    internal OpenRouterDailyProvider(MetricRegistry registry, MetricBus bus)
        : this(registry, bus, WindowsQuotaCredential.ReadOpenRouterDaily,
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false },
            TimeProvider.System)
    {
    }

    internal OpenRouterDailyProvider(MetricRegistry registry, MetricBus bus, Func<string?> readKey,
        HttpMessageHandler handler, TimeProvider clock)
    {
        if (!registry.TryRegister(Descriptor))
            throw new InvalidOperationException("OpenRouter daily metric registration failed.");
        _bus = bus;
        _readKey = readKey;
        _clock = clock;
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("The daily reader has already run.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3), _clock);
        try
        {
            do { await StepAsync(lifetime.Token).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
        finally
        {
            try
            {
                await lifetime.CancelAsync().ConfigureAwait(false);
                // The service and pipe outlive a faulted source. Retract Fresh before waiting for a slow request.
                if (!cancellationToken.IsCancellationRequested) await PublishStoppedAsync().ConfigureAwait(false);
                if (_request is { } pending)
                {
                    try { await pending.WaitAsync(RequestTimeout).ConfigureAwait(false); }
                    catch (TimeoutException) { _ = pending.ContinueWith(static task => task.Exception,
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default); }
                }
            }
            finally
            {
                _requestStop?.Dispose();
                _requestStop = null;
                _request = null;
                _cached = null;
                CryptographicOperations.ZeroMemory(_fingerprint);
            }
        }
    }

    private async Task PublishStoppedAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        var stopped = new MetricSnapshot(Descriptor.Id, null, _clock.GetUtcNow(), MetricState.Stopped,
            MetricConfidence.Unknown, OpenRouterDaily.Source) { Scope = _owner, WindowDuration = TimeSpan.FromDays(1) };
        try { await _bus.PublishAsync(stopped, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return; }
        catch (ObjectDisposedException) { return; }
    }

    // One writer, one in-flight request. Publishing and UTC expiry do not wait for the network.
    internal async Task StepAsync(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var key = CheckOwner();
        var now = _clock.GetTimestamp();
        if (key is not null && !_ineligibleKey && _request is null &&
            (_lastPoll is not long previous || _clock.GetElapsedTime(previous, now) >= _delay))
        {
            _requestOwner = _owner;
            _requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop, _shutdown.Token);
            _lastPoll = now;
            _request = ReadAsync(key, _requestStop.Token);
        }
        if (_request is { IsCompleted: true } completed)
        {
            var reply = await completed.ConfigureAwait(false);
            _requestStop!.Dispose();
            _requestStop = null;
            _request = null;
            CheckOwner();
            if (_owner is not null && ReferenceEquals(_owner, _requestOwner))
            {
                _cached = reply.Data;
                _failure = reply.Code;
                _ineligibleKey = reply.IneligibleKey;
                _failures = reply.Data is null ? Math.Min(4, _failures + 1) : 0;
                _delay = reply.Code == "openrouter_key_denied" && !reply.IneligibleKey
                    ? DeniedRecheck : TimeSpan.FromMinutes(1 << _failures);
                _lastPoll = _clock.GetTimestamp();
            }
            // Host throttling survives even a credential change during the request.
            if (reply.RetryAfter is { } after && after > TimeSpan.Zero)
            {
                _lastPoll = _clock.GetTimestamp();
                if (after > _delay) _delay = after;
            }
        }
        stop.ThrowIfCancellationRequested();
        await PublishAsync(stop).ConfigureAwait(false);
    }

    private string? CheckOwner()
    {
        string? key;
        try { key = _readKey(); }
        catch (Exception) { key = ""; }

        var missing = key is null;
        if (key is not null && !ValidKey(key)) key = null;
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        if (key is not null) SHA256.HashData(MemoryMarshal.AsBytes(key.AsSpan()), digest);
        if (key is null ? _owner is not null : _owner is null || !CryptographicOperations.FixedTimeEquals(digest, _fingerprint))
        {
            _requestStop?.Cancel();
            _owner = key is null ? null : new MetricScope();
            if (key is null) CryptographicOperations.ZeroMemory(_fingerprint);
            else digest.CopyTo(_fingerprint);
            _cached = null;
            if (_failure == "openrouter_key_denied") _delay = Interval;
            _ineligibleKey = false;
            _failure = null;
            _failures = 0;
        }
        CryptographicOperations.ZeroMemory(digest);
        if (key is null) _failure = missing ? "openrouter_key_required" : "openrouter_key_invalid";
        return key;
    }

    private static bool ValidKey(string key)
    {
        if (key.Length is < 1 or > 1280) return false;
        foreach (var c in key)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '~' or '+' or '/' or '=')) return false;
        return true;
    }

    private async Task PublishAsync(CancellationToken stop)
    {
        var now = _clock.GetUtcNow();
        if (_cached is { } previous && !Current(previous.At, previous.Timestamp, now, OpenRouterDaily.MaxReceiptAge))
        {
            // Once expired, a wall-clock correction must not resurrect yesterday's reading.
            _cached = null;
            _failure = "openrouter_receipt_expired";
        }
        var state = _failure switch
        {
            null or "openrouter_key_required" or "openrouter_meter_missing" or "openrouter_receipt_expired"
                => MetricState.Unavailable,
            _ => MetricState.Error
        };
        var snapshot = new MetricSnapshot(Descriptor.Id, _cached is { } data ? MetricValue.From(data.Remaining) : null,
            _cached?.At ?? now, _cached is null ? state : MetricState.Fresh,
            _cached is null ? MetricConfidence.Unknown : MetricConfidence.Measured, OpenRouterDaily.Source, _failure)
        {
            Scope = _owner,
            WindowDuration = TimeSpan.FromDays(1)
        };

        var left = TimeSpan.FromDays(1) - now.UtcDateTime.TimeOfDay;
        using var timeout = new CancellationTokenSource(_cached is not null && left < PublishTimeout ? left : PublishTimeout, _clock);
        using var publication = CancellationTokenSource.CreateLinkedTokenSource(stop, timeout.Token);
        try { await _bus.PublishAsync(snapshot, publication.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !stop.IsCancellationRequested) { return; }
    }

    private bool Current(DateTimeOffset first, long then, DateTimeOffset now, TimeSpan maximumAge)
    {
        var elapsed = _clock.GetElapsedTime(then);
        var age = now - first;
        return first.UtcDateTime.Date == now.UtcDateTime.Date && age >= TimeSpan.Zero && age < maximumAge &&
            elapsed >= TimeSpan.Zero && elapsed < maximumAge && (age - elapsed).Duration() <= TimeSpan.FromSeconds(2);
    }

    private async Task<Reply> ReadAsync(string key, CancellationToken stop)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, _clock);
        using var requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop, timeout.Token);
        var started = _clock.GetUtcNow();
        var startedAt = _clock.GetTimestamp();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                requestStop.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var retry = response.Headers.RetryAfter;
                var after = retry?.Delta ?? (retry?.Date is DateTimeOffset retryDate
                    ? retryDate - (response.Headers.Date ?? started) : (TimeSpan?)null);
                // The typed header accepts delta-seconds through int.MaxValue. Use the same horizon for dates.
                if (after > MaxRetryAfter || after is null && response.Headers.NonValidated.Contains("Retry-After"))
                    after = UnusableRetryAfter;
                return new(null, response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "rate_limited" : "openrouter_request_failed", after);
            }
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new(null, "openrouter_key_denied");
            if (response.StatusCode != HttpStatusCode.OK) return new(null, "openrouter_request_failed");
            if (response.Content.Headers.ContentLength > ResponseLimit) return new(null, "openrouter_response_invalid");

            using var stream = await response.Content.ReadAsStreamAsync(requestStop.Token).ConfigureAwait(false);
            var bytes = new byte[ResponseLimit + 1];
            try
            {
                var count = await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false,
                    requestStop.Token).ConfigureAwait(false);
                requestStop.Token.ThrowIfCancellationRequested();
                if (count > ResponseLimit) return new(null, "openrouter_response_invalid");
                var reply = Parse(bytes.AsMemory(0, count));
                var now = _clock.GetUtcNow();
                if (!Current(started, startedAt, now, RequestTimeout) ||
                    response.Headers.Date is { } server && server.UtcDateTime.Date != now.UtcDateTime.Date)
                    return new(null, "openrouter_receipt_expired");
                return reply;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (OperationCanceledException) { return new(null, "openrouter_request_cancelled"); }
        catch (JsonException) { return new(null, "openrouter_response_invalid"); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or FormatException)
        {
            return new(null, "openrouter_request_failed");
        }
    }

    private Reply Parse(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _) ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        if (!data.TryGetProperty("is_management_key", out var management) ||
            management.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException();
        if (data.TryGetProperty("is_provisioning_key", out var provisioning) &&
            provisioning.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException();
        if (management.ValueKind == JsonValueKind.True || provisioning.ValueKind == JsonValueKind.True)
            return new(null, "openrouter_key_denied", IneligibleKey: true);
        if (!data.TryGetProperty("free_model_daily_requests", out var day) || day.ValueKind == JsonValueKind.Null)
            return new(null, "openrouter_meter_missing");
        if (day.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (!day.TryGetProperty("remaining", out var field) || field.ValueKind == JsonValueKind.Null)
            return new(null, "openrouter_meter_missing");

        // Overage is possible, but it cannot coexist with an unspent part of that same cap.
        // Never derive a missing count from these checks or substitute the key's monetary limit.
        var remaining = Count(day, "remaining");
        var limit = Count(day, "limit");
        var used = Count(day, "used");
        if (remaining > limit || remaining > 0 && used > limit - remaining) throw new JsonException();
        return new(new(remaining, _clock.GetUtcNow(), _clock.GetTimestamp()), null);

        static long Count(JsonElement day, string property) =>
            day.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var count) && count >= 0 ? count : throw new JsonException();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.Cancel();
        _client.Dispose();
        CryptographicOperations.ZeroMemory(_fingerprint);
    }
}
