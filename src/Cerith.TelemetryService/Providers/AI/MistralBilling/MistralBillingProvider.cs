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
            MetricValueKind.Decimal, "Reported API budget for the current billing period, not prepaid credits.", "%"),
        new(new("ai.mistral.billing.api.reset"), "Mistral API budget resets", "timestamp",
            MetricValueKind.DateTimeOffset, "The API budget's reported reset, not the subscription renewal."),
        new(new("ai.mistral.billing.vibe.used_percent"), "Mistral Vibe Code budget used", "quota_used",
            MetricValueKind.Decimal, "Reported Vibe budget for the current billing period, not the API budget.", "%"),
        new(new("ai.mistral.billing.vibe.reset"), "Mistral Vibe Code budget resets", "timestamp",
            MetricValueKind.DateTimeOffset, "The Vibe Code budget's reported reset, not the subscription renewal."),
        new(new("ai.mistral.billing.vibe.user.5h.used_percent"), "Mistral Vibe personal 5h budget used", "quota_used",
            MetricValueKind.Decimal, "Reported usage of the asking user's five-hour Vibe budget.", "%"),
        new(new("ai.mistral.billing.vibe.user.5h.reset"), "Mistral Vibe personal 5h reset", "timestamp",
            MetricValueKind.DateTimeOffset, "Reported five-hour reset, if the window has started."),
        new(new("ai.mistral.billing.vibe.user.weekly.used_percent"), "Mistral Vibe personal weekly budget used", "quota_used",
            MetricValueKind.Decimal, "Reported usage of the asking user's weekly Vibe budget.", "%"),
        new(new("ai.mistral.billing.vibe.user.weekly.reset"), "Mistral Vibe personal weekly reset", "timestamp",
            MetricValueKind.DateTimeOffset, "Reported weekly reset, if the window has started.")
    ];

    private sealed record Observation(MistralBudgets Budgets, DateTimeOffset At, long Timestamp);
    private sealed record Reply(Observation? Data, string? Code, TimeSpan? RetryAfter = null);

    private readonly bool _personalWindows;
    private readonly int _descriptorCount;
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
    private (MistralMonthOwner Api, MistralMonthOwner Vibe)? _monthlyOwners;
    private Observation? _cached;
    private long? _lastPoll;
    private TimeSpan _delay = PollInterval;
    private int _failures;
    private int _running;
    private int _disposed;
    private string? _failure;
    private bool _denied;
    private long? _forbiddenAt;

    internal MistralBillingProvider(MetricRegistry registry, MetricBus bus)
        : this(registry, bus, MistralBillingCredential.Read,
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false },
            TimeProvider.System)
    {
    }

    internal MistralBillingProvider(MetricRegistry registry, MetricBus bus, Func<string?> readKey,
        HttpMessageHandler handler, TimeProvider clock, bool personalWindows = false)
    {
        // The shipping permission covers two billing-period budgets, not the caller's personal windows.
        // Leave the latter inactive until a distinct, disclosed grant is wired by the host.
        _personalWindows = personalWindows;
        _descriptorCount = personalWindows ? Descriptors.Length : 4;
        for (var index = 0; index < _descriptorCount; index++)
            if (!registry.TryRegister(Descriptors[index]))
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
            (_forbiddenAt is not long deniedAt || _clock.GetElapsedTime(deniedAt, now) >= TimeSpan.FromHours(6)) &&
            (_lastPoll is not long previous || _clock.GetElapsedTime(previous, now) >= _delay))
        {
            _requestOwner = _ownerGeneration;
            _requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop, _shutdown.Token);
            _lastPoll = now;
            _request = ReadAsync(key, _requestStop.Token);
            await ApplyCompletedAsync().ConfigureAwait(false);
        }

        for (var index = 0; index < _descriptorCount; index++)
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
            _forbiddenAt = null;
            _failure = null;
            _scope = fingerprint is null ? null : new MetricScope();
            _monthlyOwners = null;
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
        if (reply.Data is { } data)
        {
            _forbiddenAt = null;
            var owners = (data.Budgets.ApiOwner, data.Budgets.VibeOwner);
            if (_monthlyOwners is { } previousOwners && previousOwners != owners) _scope = new MetricScope();
            _monthlyOwners = owners;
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
        _denied = reply.Code == "mistral_key_denied";
        if (reply.Code == "mistral_budget_forbidden")
        {
            // A seat's billing month may not have started. Recheck at most once per six
            // monotonic hours while this reader is still authorized, using the same read-only GET.
            _forbiddenAt = now;
        }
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
                var all = cache.Budgets;
                var api = all.Api?.ResetAt <= at ? null : all.Api;
                var vibe = all.Vibe?.ResetAt <= at ? null : all.Vibe;
                var periodEnded = all.VibePeriodEnd is null || all.VibePeriodEnd <= at;
                var five = periodEnded || all.FiveHour.Budget?.ResetAt <= at ? default : all.FiveHour;
                var week = periodEnded || all.Weekly.Budget?.ResetAt <= at ? default : all.Weekly;
                if (api != all.Api || vibe != all.Vibe || five != all.FiveHour || week != all.Weekly)
                    _cached = cache with { Budgets = all with { Api = api, Vibe = vibe, FiveHour = five, Weekly = week } };
            }
        }
        var current = _cached?.Budgets;
        var window = (index / 2) switch
        {
            0 => new MistralWindow(current?.Api),
            1 => new MistralWindow(current?.Vibe),
            2 => current?.FiveHour ?? default,
            _ => current?.Weekly ?? default
        };
        var budget = window.Budget;
        var unverifiedMonth = current is not null && index < 4 &&
            (index < 2 ? current.ApiOwner : current.VibeOwner) != MistralMonthOwner.Customer;
        var failure = window.Invalid ? "mistral_billing_response_invalid" :
            unverifiedMonth ? "mistral_month_scope_unverified" : _failure;
        MetricValue? value = null;
        if (budget is { } meter)
        {
            if (index % 2 == 0) value = MetricValue.From(meter.UsedPercent);
            else if (meter.ResetAt is { } reset) value = MetricValue.From(reset);
        }
        var snapshot = new MetricSnapshot(Descriptors[index].Id, value, value.HasValue ? _cached!.At : at,
            value.HasValue ? MetricState.Fresh :
                failure is null or "mistral_key_required" or "mistral_month_scope_unverified" ? MetricState.Unavailable : MetricState.Error,
            value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown, Source,
            value.HasValue ? null : failure)
        {
            Scope = _scope,
            WindowDuration = index >= 6 ? TimeSpan.FromDays(7) : index >= 4 ? TimeSpan.FromHours(5) : null
        };

        // A short window also belongs to this billing period, even when its own reset is absent.
        var deadline = budget?.ResetAt;
        if (index >= 4 && current?.VibePeriodEnd is { } monthly && (deadline is null || monthly < deadline))
            deadline = monthly;
        var remaining = value.HasValue && deadline is { } end ? end - at : PublishTimeout;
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
                    HttpStatusCode.Forbidden => "mistral_budget_forbidden",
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
                var budgets = MistralBillingParser.Read(bytes.AsMemory(0, count), _personalWindows);
                var at = _clock.GetUtcNow();
                var stamp = _clock.GetTimestamp();
                return ClockAgrees(started, at, startedAt, stamp)
                    ? new(new(budgets, at, stamp), null) : new(null, "mistral_clock_changed");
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
