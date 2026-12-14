#nullable enable

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.MistralBilling;

internal sealed class MistralBillingProvider : IDisposable
{
    internal const string Source = "Mistral.Billing.Beta.ReadOnly.v1";
    internal static readonly Uri BudgetEndpoint = new("https://api.mistral.ai/v1/billing/budget");
    private const int ResponseLimit = 32 * 1024;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxFreshAge = TimeSpan.FromMinutes(2);

    private static readonly MetricDescriptor[] Descriptors =
    [
        new(new("ai.mistral.billing.api.used_percent"), "Mistral API budget used", "quota_used",
            MetricValueKind.Decimal, "Organization's included API budget for the current period, not prepaid credits.", "%"),
        new(new("ai.mistral.billing.api.reset"), "Mistral API budget resets", "timestamp",
            MetricValueKind.DateTimeOffset, "The API budget's reported reset, not the subscription renewal."),
        new(new("ai.mistral.billing.vibe.used_percent"), "Mistral Vibe Code budget used", "quota_used",
            MetricValueKind.Decimal, "Organization's Vibe Code budget for the current period, not the API budget.", "%"),
        new(new("ai.mistral.billing.vibe.reset"), "Mistral Vibe Code budget resets", "timestamp",
            MetricValueKind.DateTimeOffset, "The Vibe Code budget's reported reset, not the subscription renewal.")
    ];

    private sealed record Observation(MistralBudget? Api, MistralBudget? Vibe, DateTimeOffset At, long Timestamp);
    private sealed record Reply(Observation? Data, string? Code, TimeSpan? RetryAfter = null);

    private readonly MetricBus _bus;
    private readonly Func<string?> _readKey;
    private readonly TimeProvider _clock;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _shutdown = new();
    private Task<Reply>? _request;
    private CancellationTokenSource? _requestStop;
    private long _requestOwner;
    private long _ownerGeneration;
    private string? _owner;
    private MetricScope? _scope;
    private Observation? _cached;
    private long? _lastPoll;
    private TimeSpan _delay = PollInterval;
    private int _failures;
    private int _running;
    private int _disposed;
    private string? _failure;
    private bool _denied;

    internal MistralBillingProvider(MetricRegistry registry, MetricBus bus)
        : this(registry, bus, MistralBillingCredential.Read,
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false },
            TimeProvider.System)
    {
    }

    internal MistralBillingProvider(MetricRegistry registry, MetricBus bus, Func<string?> readKey,
        HttpMessageHandler handler, TimeProvider clock)
    {
        foreach (var descriptor in Descriptors)
            if (!registry.TryRegister(descriptor))
                throw new InvalidOperationException("Mistral billing metric registration failed.");
        _bus = bus;
        _readKey = readKey;
        _clock = clock;
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("The billing reader has already run.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        using var timer = new PeriodicTimer(PublishInterval, _clock);
        try
        {
            do { await StepAsync(lifetime.Token).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            if (_request is { } pending)
            {
                try { await pending.WaitAsync(RequestTimeout).ConfigureAwait(false); }
                catch (TimeoutException) { _ = pending.ContinueWith(static task => task.Exception,
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default); }
            }
            _requestStop?.Dispose();
            _requestStop = null;
            _request = null;
        }
    }

    // One writer owns both acquisition and cache publication. A slow request cannot prevent refresh/expiry of the widget.
    internal async Task StepAsync(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        CheckOwner();
        await ApplyCompletedAsync().ConfigureAwait(false);
        var key = CheckOwner();
        var now = _clock.GetTimestamp();
        if (key is not null && !_denied && _request is null &&
            (_lastPoll is not long previous || _clock.GetElapsedTime(previous, now) >= _delay))
        {
            _requestOwner = _ownerGeneration;
            _requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop, _shutdown.Token);
            _lastPoll = now;
            _request = ReadAsync(key, _requestStop.Token);
            await ApplyCompletedAsync().ConfigureAwait(false);
        }

        for (var index = 0; index < Descriptors.Length; index++)
        {
            stop.ThrowIfCancellationRequested();
            CheckOwner();
            await PublishAsync(index, stop).ConfigureAwait(false);
        }
    }

    private string? CheckOwner()
    {
        string? key;
        try { key = _readKey(); }
        catch (Exception) { key = ""; }

        var missing = key is null;
        if (key is not null && !ValidKey(key)) key = null;
        var fingerprint = key is null ? null : Fingerprint(key);
        if (!StringComparer.Ordinal.Equals(_owner, fingerprint))
        {
            _requestStop?.Cancel();
            _owner = fingerprint;
            _ownerGeneration++;
            _cached = null;
            _denied = false;
            _failure = null;
            _scope = fingerprint is null ? null : new MetricScope();
        }
        if (key is null) _failure = missing ? "mistral_key_required" : "mistral_key_invalid";
        return key;
    }

    private static bool ValidKey(string key)
    {
        if (key.Length is < 1 or > 4096) return false;
        foreach (var c in key)
            if (c is < '!' or > '~') return false;
        return true;
    }

    private static string Fingerprint(string key)
    {
        var bytes = Encoding.ASCII.GetBytes(key);
        try
        {
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(bytes, digest);
            var fingerprint = Convert.ToHexString(digest);
            CryptographicOperations.ZeroMemory(digest);
            return fingerprint;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private async Task ApplyCompletedAsync()
    {
        if (_request is not { IsCompleted: true } task) return;
        var reply = await task.ConfigureAwait(false);
        _requestStop!.Dispose();
        _requestStop = null;
        _request = null;
        CheckOwner();
        var now = _clock.GetTimestamp();
        if (_owner is null || _requestOwner != _ownerGeneration)
        {
            // A previous owner cannot change the active view or failure count. Respect explicit host throttling.
            if (reply.Code == "rate_limited" && reply.RetryAfter is TimeSpan retry && retry > TimeSpan.Zero)
            {
                var remaining = _lastPoll is long last ? _delay - _clock.GetElapsedTime(last, now) : TimeSpan.Zero;
                if (retry > remaining)
                {
                    _lastPoll = now;
                    _delay = retry;
                }
            }
            return;
        }
        if (reply.Data is not null)
        {
            _failures = 0;
            _delay = PollInterval;
        }
        else
        {
            _failures = Math.Min(4, _failures + 1);
            _delay = TimeSpan.FromMinutes(1 << _failures);
            if (reply.RetryAfter is TimeSpan after && after > _delay) _delay = after;
        }
        _lastPoll = now;
        _cached = reply.Data;
        _failure = reply.Code;
        _denied = reply.Code is "mistral_key_denied" or "mistral_usage_permission_required";
    }

    private async Task PublishAsync(int index, CancellationToken stop)
    {
        var at = _clock.GetUtcNow();
        var stamp = _clock.GetTimestamp();
        if (_cached is { } cache)
        {
            if (!ClockAgrees(cache.At, at, cache.Timestamp, stamp) ||
                _clock.GetElapsedTime(cache.Timestamp, stamp) >= MaxFreshAge)
            {
                _cached = null;
                _failure = "mistral_receipt_expired";
            }
            else
            {
                // Expiry is irreversible for this receipt, including a small backward wall-clock adjustment.
                var api = cache.Api is { } a && a.ResetAt <= at ? null : cache.Api;
                var vibe = cache.Vibe is { } v && v.ResetAt <= at ? null : cache.Vibe;
                if (api != cache.Api || vibe != cache.Vibe) _cached = cache with { Api = api, Vibe = vibe };
            }
        }
        var budget = index < 2 ? _cached?.Api : _cached?.Vibe;
        MetricValue? value = null;
        if (budget is { } meter)
            value = index % 2 == 0 ? MetricValue.From(meter.UsedPercent) : MetricValue.From(meter.ResetAt);
        var snapshot = new MetricSnapshot(Descriptors[index].Id, value, value.HasValue ? _cached!.At : at,
            value.HasValue ? MetricState.Fresh :
                _failure is null || _failure == "mistral_key_required" ? MetricState.Unavailable : MetricState.Error,
            value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown, Source,
            value.HasValue ? null : _failure) { Scope = _scope };

        var remaining = value.HasValue ? budget!.Value.ResetAt - at : PublishTimeout;
        var safeDelay = remaining < PublishTimeout ? remaining : PublishTimeout;
        if (safeDelay <= TimeSpan.Zero) return;
        using var timeout = new CancellationTokenSource(safeDelay, _clock);
        using var publication = CancellationTokenSource.CreateLinkedTokenSource(stop, timeout.Token);
        try { await _bus.PublishAsync(snapshot, publication.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !stop.IsCancellationRequested) { return; }
    }

    private async Task<Reply> ReadAsync(string key, CancellationToken stop)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, _clock);
        using var requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop, timeout.Token);
        var started = _clock.GetUtcNow();
        var startedAt = _clock.GetTimestamp();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BudgetEndpoint);
            request.Headers.Add("x-api-key", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                requestStop.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var elapsed = _clock.GetElapsedTime(startedAt);
                var receipt = elapsed >= TimeSpan.Zero && elapsed <= RequestTimeout ? started + elapsed : started;
                var after = retry?.Delta ?? (retry?.Date is DateTimeOffset retryDate
                    ? retryDate - (response.Headers.Date ?? receipt) : (TimeSpan?)null);
                return new(null, "rate_limited", after);
            }

            if (response.StatusCode != HttpStatusCode.OK)
                return new(null, response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "mistral_key_denied",
                    HttpStatusCode.Forbidden => "mistral_usage_permission_required",
                    HttpStatusCode.NotFound => "mistral_billing_unavailable",
                    _ => "mistral_billing_request_failed"
                });

            if (response.Content.Headers.ContentLength > ResponseLimit) return new(null, "mistral_billing_response_invalid");
            using var stream = await response.Content.ReadAsStreamAsync(requestStop.Token).ConfigureAwait(false);
            var bytes = new byte[ResponseLimit + 1];
            try
            {
                var count = await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false,
                    requestStop.Token).ConfigureAwait(false);
                requestStop.Token.ThrowIfCancellationRequested();
                if (count > ResponseLimit) return new(null, "mistral_billing_response_invalid");
                var (api, vibe) = MistralBillingParser.Read(bytes.AsMemory(0, count));
                var at = _clock.GetUtcNow();
                var stamp = _clock.GetTimestamp();
                return ClockAgrees(started, at, startedAt, stamp)
                    ? new(new(api, vibe, at, stamp), null) : new(null, "mistral_clock_changed");
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (OperationCanceledException) { return new(null, "mistral_billing_request_cancelled"); }
        catch (JsonException) { return new(null, "mistral_billing_response_invalid"); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or FormatException)
        {
            return new(null, "mistral_billing_request_failed");
        }
    }

    private bool ClockAgrees(DateTimeOffset first, DateTimeOffset last, long then, long now)
    {
        var elapsed = _clock.GetElapsedTime(then, now);
        return elapsed >= TimeSpan.Zero && (last - first - elapsed).Duration() <= ClockTolerance;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.Cancel();
        _client.Dispose();
    }
}
