#nullable enable
using System;

namespace Cerith.Core;

/// <summary>Observation lifetime of Cerith's ordinary read-only Codex source, not a provider quota window.</summary>
public static class CodexReceiptLifetime
{
    public const string Source = "Codex.Usage.ReadOnly.v1";
    public static TimeSpan StaleAfter { get; } = TimeSpan.FromMinutes(2);
    public static TimeSpan MaximumAge { get; } = TimeSpan.FromMinutes(15);
}
