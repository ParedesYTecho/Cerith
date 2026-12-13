#nullable enable

using System;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.Antigravity;

internal sealed class AntigravityOwnerKey : IEquatable<AntigravityOwnerKey>
{
    public string Email { get; }
    public int ProcessId { get; }
    public string ProcessStartIdentity { get; }
    public string? SessionGeneration { get; }
    public int ListenerPort { get; }

    public AntigravityOwnerKey(string email, int processId, string processStartIdentity,
        string? sessionGeneration, int listenerPort)
    {
        Email = email;
        ProcessId = processId;
        ProcessStartIdentity = processStartIdentity;
        SessionGeneration = sessionGeneration;
        ListenerPort = listenerPort;
    }

    public bool Equals(AntigravityOwnerKey? other) => other is not null &&
        ProcessId == other.ProcessId &&
        StringComparer.Ordinal.Equals(ProcessStartIdentity, other.ProcessStartIdentity) &&
        StringComparer.Ordinal.Equals(SessionGeneration, other.SessionGeneration) &&
        ListenerPort == other.ListenerPort &&
        StringComparer.Ordinal.Equals(Email, other.Email);

    public override bool Equals(object? obj) => obj is AntigravityOwnerKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(ProcessId,
        StringComparer.Ordinal.GetHashCode(ProcessStartIdentity),
        SessionGeneration is null ? 0 : StringComparer.Ordinal.GetHashCode(SessionGeneration),
        StringComparer.Ordinal.GetHashCode(Email), ListenerPort);
}

internal sealed record AntigravityQuotaAcquisition(AntigravityOwnerKey? Owner, AntigravityQuotaReading? Reading,
    MetricState FailureState, string? ErrorCode, TimeSpan? RetryAfter = null)
{
    public static AntigravityQuotaAcquisition Failure(string code, MetricState state,
        AntigravityOwnerKey? owner = null, TimeSpan? retryAfter = null) => new(owner, null, state, code, retryAfter);
}

internal enum AntigravityOwnerVerificationState
{
    Verified,
    Changed,
    Unverifiable
}

internal sealed record AntigravityOwnerVerification(AntigravityOwnerVerificationState State,
    AntigravityOwnerKey? Owner, string? ErrorCode = null,
    MetricState FailureState = MetricState.Unavailable, TimeSpan? RetryAfter = null);
