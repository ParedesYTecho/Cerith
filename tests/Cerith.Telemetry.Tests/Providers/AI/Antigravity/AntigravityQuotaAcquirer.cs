#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.Antigravity;

internal sealed record AntigravityProcessOwner(int ProcessId, string ProcessStartIdentity, string CsrfToken,
    int[] ListenerPorts)
{
    public override string ToString() => nameof(AntigravityProcessOwner);
}

// Historical wire fixtures only. The test supplies both the in-memory handler and synthetic owners.
internal sealed class AntigravityQuotaAcquirer : IDisposable
{
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    internal const int MaxResponseBytes = 1024 * 1024;
    private const string StatusPath = "/exa.language_server_pb.LanguageServerService/GetUserStatus";
    private const string SummaryPath = "/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary";

    private static readonly byte[] RequestBody = Encoding.UTF8.GetBytes(
        "{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\",\"ideVersion\":\"unknown\",\"locale\":\"en\"}}");

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CancellationToken, Task<AntigravityProcessOwner[]>> _ownerReader;
    private int _disposed;

    internal AntigravityQuotaAcquirer(HttpClient httpClient, TimeProvider timeProvider,
        Func<CancellationToken, Task<AntigravityProcessOwner[]>> ownerReader)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _ownerReader = ownerReader ?? throw new ArgumentNullException(nameof(ownerReader));
    }

    public async Task<AntigravityQuotaAcquisition> AcquireOnceAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var deadline = new CancellationTokenSource(RequestTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        try
        {
            var candidates = await _ownerReader(linked.Token).ConfigureAwait(false);
            if (candidates.Length == 0)
                return AntigravityQuotaAcquisition.Failure("source_unavailable", MetricState.Unavailable);
            if (candidates.Length != 1)
                return AntigravityQuotaAcquisition.Failure("source_ambiguous", MetricState.Error);

            var owner = candidates[0];
            if (!IsValidOwner(owner))
                return AntigravityQuotaAcquisition.Failure("source_unavailable", MetricState.Unavailable);

            string? lastCode = null;
            var lastState = MetricState.Unavailable;
            foreach (var port in owner.ListenerPorts)
            {
                string email;
                try
                {
                    email = await ReadAccountEmailAsync(owner, port, linked.Token).ConfigureAwait(false);
                }
                catch (SourceException exception) when (exception.ErrorCode == "route_not_found")
                {
                    lastCode = exception.ErrorCode;
                    lastState = exception.State;
                    continue;
                }

                if (!IsValidEmail(email))
                    return AntigravityQuotaAcquisition.Failure("identity_unavailable", MetricState.Error);

                var key = CreateOwnerKey(email, owner, port);
                AntigravityQuotaReading? reading = null;
                string? failureCode = null;
                TimeSpan? retryAfter = null;
                var failureState = MetricState.Error;
                try
                {
                    var body = await SendJsonAsync(owner, port, SummaryPath, owner.CsrfToken, linked.Token)
                        .ConfigureAwait(false);
                    reading = AntigravityQuotaParser.Parse(body, _timeProvider.GetUtcNow());
                    if (reading.Points.All(point => point.State == MetricState.Error))
                        failureCode = reading.Points[0].ErrorCode ?? "schema_invalid";
                }
                catch (SourceException exception)
                {
                    failureCode = exception.ErrorCode;
                    retryAfter = exception.RetryAfter;
                    failureState = exception.State;
                }

                var current = await ReadSingleOwnerAsync(linked.Token).ConfigureAwait(false);
                if (current is null || !SameSource(owner, current) || !current.ListenerPorts.Contains(port))
                    return AntigravityQuotaAcquisition.Failure("identity_mismatch", MetricState.Error);

                var verifiedEmail = await ReadAccountEmailAsync(current, port, linked.Token).ConfigureAwait(false);
                var finalOwner = await ReadSingleOwnerAsync(linked.Token).ConfigureAwait(false);
                if (!StringComparer.Ordinal.Equals(email, verifiedEmail) || finalOwner is null ||
                    !SameSource(current, finalOwner) || !finalOwner.ListenerPorts.Contains(port))
                    return AntigravityQuotaAcquisition.Failure("identity_mismatch", MetricState.Error);

                if (failureCode is not null)
                    return AntigravityQuotaAcquisition.Failure(failureCode, failureState, key, retryAfter);
                return new AntigravityQuotaAcquisition(key, reading, MetricState.Error, null);
            }

            return AntigravityQuotaAcquisition.Failure(lastCode ?? "source_unavailable", lastState);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return AntigravityQuotaAcquisition.Failure("timeout", MetricState.Unavailable);
        }
        catch (SourceException exception)
        {
            return AntigravityQuotaAcquisition.Failure(exception.ErrorCode, exception.State,
                retryAfter: exception.RetryAfter);
        }
        catch (HttpRequestException)
        {
            return AntigravityQuotaAcquisition.Failure("offline", MetricState.Unavailable);
        }
        catch (IOException)
        {
            return AntigravityQuotaAcquisition.Failure("offline", MetricState.Unavailable);
        }
        catch (Exception)
        {
            return AntigravityQuotaAcquisition.Failure("source_unavailable", MetricState.Unavailable);
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    public async Task<AntigravityOwnerVerification> VerifyOwnerAsync(AntigravityOwnerKey expected,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var deadline = new CancellationTokenSource(RequestTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var candidates = await _ownerReader(linked.Token).ConfigureAwait(false);
            if (candidates.Length != 1)
                return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                    "identity_unavailable");

            var current = candidates[0];
            if (!IsValidOwner(current))
                return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                    "identity_unavailable");
            if (!SameSource(current, expected) || !current.ListenerPorts.Contains(expected.ListenerPort))
                return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Changed, null);

            var email = await ReadAccountEmailAsync(current, expected.ListenerPort, linked.Token)
                .ConfigureAwait(false);
            if (!IsValidEmail(email))
                return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                    "identity_unavailable", MetricState.Error);

            var finalCandidates = await _ownerReader(linked.Token).ConfigureAwait(false);
            if (finalCandidates.Length != 1 || !IsValidOwner(finalCandidates[0]))
                return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                    "identity_unavailable");

            var finalOwner = finalCandidates[0];
            if (!SameSource(current, finalOwner) || !finalOwner.ListenerPorts.Contains(expected.ListenerPort))
                return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Changed, null);

            var owner = CreateOwnerKey(email, current, expected.ListenerPort);
            return new AntigravityOwnerVerification(expected.Equals(owner)
                ? AntigravityOwnerVerificationState.Verified
                : AntigravityOwnerVerificationState.Changed, owner);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                "timeout");
        }
        catch (SourceException exception) when (exception.ErrorCode == "identity_mismatch")
        {
            return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Changed, null);
        }
        catch (SourceException exception)
        {
            return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                exception.ErrorCode, exception.State, exception.RetryAfter);
        }
        catch (HttpRequestException)
        {
            return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                "offline");
        }
        catch (IOException)
        {
            return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                "offline");
        }
        catch (Exception)
        {
            return new AntigravityOwnerVerification(AntigravityOwnerVerificationState.Unverifiable, null,
                "identity_unavailable");
        }
    }

    private async Task<string> ReadAccountEmailAsync(AntigravityProcessOwner owner, int port,
        CancellationToken cancellationToken)
    {
        var body = await SendJsonAsync(owner, port, StatusPath, owner.CsrfToken, cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions
            {
                MaxDepth = 24, AllowDuplicateProperties = false
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !HasSuccessfulCode(root) ||
                !root.TryGetProperty("userStatus", out var status) || status.ValueKind != JsonValueKind.Object ||
                !status.TryGetProperty("email", out var email) || email.ValueKind != JsonValueKind.String)
                throw new SourceException("identity_unavailable", MetricState.Error);
            return email.GetString() ?? string.Empty;
        }
        catch (JsonException)
        {
            throw new SourceException("schema_invalid", MetricState.Error);
        }
    }

    private async Task<byte[]> SendJsonAsync(AntigravityProcessOwner expectedOwner, int port, string path,
        string csrfToken,
        CancellationToken cancellationToken)
    {
        // Recheck the listener owner immediately before sending its process-scoped CSRF token.
        var owners = await _ownerReader(cancellationToken).ConfigureAwait(false);
        if (owners.Length != 1 || !IsValidOwner(owners[0]))
            throw new SourceException("identity_unavailable", MetricState.Unavailable);
        if (!SameSource(expectedOwner, owners[0]) || !owners[0].ListenerPorts.Contains(port))
            throw new SourceException("identity_mismatch", MetricState.Error);

        var uri = new UriBuilder(Uri.UriSchemeHttps, "127.0.0.1", port, path).Uri;
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(RequestBody)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
        request.Headers.TryAddWithoutValidation("X-Codeium-Csrf-Token", csrfToken);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new SourceException("offline", MetricState.Unavailable);
        }
        catch (IOException)
        {
            throw new SourceException("offline", MetricState.Unavailable);
        }

        using (response)
        {
            if (response.RequestMessage?.RequestUri is Uri actual && actual != uri)
                throw new SourceException("redirect_rejected", MetricState.Error);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new SourceException(response.StatusCode == HttpStatusCode.Unauthorized ? "auth_required" : "auth_forbidden",
                    MetricState.Error);
            if ((int)response.StatusCode == 429)
                throw new SourceException("rate_limited", MetricState.Unavailable,
                    ReadRetryAfter(response, _timeProvider.GetUtcNow()));
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new SourceException("redirect_rejected", MetricState.Error);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new SourceException("route_not_found", MetricState.Error);
            if (!response.IsSuccessStatusCode)
                throw new SourceException((int)response.StatusCode >= 500 ? "upstream_unavailable" : "http_failure",
                    (int)response.StatusCode >= 500 ? MetricState.Unavailable : MetricState.Error);

            return await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is long declared && declared > MaxResponseBytes)
            throw new SourceException("response_too_large", MetricState.Error);

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return output.ToArray();
            if (output.Length + read > MaxResponseBytes)
                throw new SourceException("response_too_large", MetricState.Error);
            output.Write(buffer, 0, read);
        }
    }

    private static bool HasSuccessfulCode(JsonElement root)
    {
        if (!root.TryGetProperty("code", out var code) || code.ValueKind == JsonValueKind.Null)
            return true;
        if (code.ValueKind == JsonValueKind.Number)
            return code.TryGetInt32(out var number) && number == 0;
        if (code.ValueKind != JsonValueKind.String)
            return false;
        var text = code.GetString();
        return StringComparer.OrdinalIgnoreCase.Equals(text, "OK") ||
            StringComparer.OrdinalIgnoreCase.Equals(text, "SUCCESS") ||
            StringComparer.Ordinal.Equals(text, "0");
    }

    private static TimeSpan? ReadRetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        try
        {
            var retry = response.Headers.RetryAfter;
            if (retry?.Delta is TimeSpan delta)
                return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
            if (retry?.Date is DateTimeOffset date)
                return date <= now ? TimeSpan.Zero : date - now;
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool IsValidEmail(string email) => email.Length is > 0 and <= 320 &&
        StringComparer.Ordinal.Equals(email, email.Trim()) && !email.Any(char.IsControl);

    private static AntigravityOwnerKey CreateOwnerKey(string email, AntigravityProcessOwner owner, int listenerPort) =>
        new(email, owner.ProcessId, owner.ProcessStartIdentity, CreateSessionGeneration(owner.CsrfToken), listenerPort);

    private static string CreateSessionGeneration(string csrfToken)
    {
        var token = Encoding.UTF8.GetBytes(csrfToken);
        try
        {
            return Convert.ToHexString(SHA256.HashData(token));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(token);
        }
    }

    private static bool IsValidOwner(AntigravityProcessOwner owner) => owner.ProcessId > 0 &&
        !string.IsNullOrWhiteSpace(owner.ProcessStartIdentity) && !string.IsNullOrWhiteSpace(owner.CsrfToken) &&
        owner.CsrfToken.Length <= 4096 && !owner.CsrfToken.Any(char.IsControl) &&
        owner.ListenerPorts.Length > 0 && owner.ListenerPorts.All(port => port is > 0 and <= 65535);

    private async Task<AntigravityProcessOwner?> ReadSingleOwnerAsync(CancellationToken cancellationToken)
    {
        var owners = await _ownerReader(cancellationToken).ConfigureAwait(false);
        return owners.Length == 1 ? owners[0] : null;
    }

    private static bool SameSource(AntigravityProcessOwner left, AntigravityProcessOwner right) =>
        left.ProcessId == right.ProcessId &&
        StringComparer.Ordinal.Equals(left.ProcessStartIdentity, right.ProcessStartIdentity) &&
        StringComparer.Ordinal.Equals(left.CsrfToken, right.CsrfToken);

    private static bool SameSource(AntigravityProcessOwner source, AntigravityOwnerKey expected) =>
        source.ProcessId == expected.ProcessId &&
        StringComparer.Ordinal.Equals(source.ProcessStartIdentity, expected.ProcessStartIdentity) &&
        StringComparer.Ordinal.Equals(CreateSessionGeneration(source.CsrfToken), expected.SessionGeneration);

    private sealed class SourceException(string errorCode, MetricState state, TimeSpan? retryAfter = null) : Exception
    {
        public string ErrorCode { get; } = errorCode;
        public MetricState State { get; } = state;
        public TimeSpan? RetryAfter { get; } = retryAfter;
    }
}
