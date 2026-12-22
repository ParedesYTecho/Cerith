#nullable enable

using System;

namespace Cerith.TelemetryService.Providers.AI.MistralBilling;

internal static class MistralBillingCredential
{
    internal const string Target = "Cerith/Mistral/Billing";

    internal static string? Read() => WindowsQuotaCredential.ReadMistralBilling();
    internal static string DecodePassword(ReadOnlySpan<byte> bytes) => WindowsQuotaCredential.DecodePassword(bytes);
}
