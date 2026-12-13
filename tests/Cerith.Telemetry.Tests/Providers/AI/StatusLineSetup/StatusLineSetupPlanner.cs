#nullable enable

using System;
using System.Text.Json;

namespace Cerith.Telemetry.Tests.Providers.AI.StatusLineSetup;

internal enum Client { ClaudeCode = 1, AntigravityCli }

internal readonly record struct SetupContext(
    Version? VerifiedVersion, bool TrustedInteractiveWindows, bool Unmanaged,
    bool StandardSourcesEnabled, bool CustomizationsAllowed, bool CompleteScopeEvidence, bool VerifiedReceiver);

internal enum Decision { Incomplete, Unsupported, Restricted, InvalidFragments, Occupied, PreviewOnly }

internal sealed record Target(string Scope, string Grant, bool? StackWithDefault)
{
    internal string Key => "statusLine";
    internal string Type => "command";
    internal string ImageName => "Cerith.TelemetryService.exe";
    internal string Switch => "--statusline";
}

internal readonly record struct SetupPlan(Decision Decision, Target? Proposed = null);

internal static class StatusLineSetupPlanner
{
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false, MaxDepth = 6 };

    // Fragments are synthetic scope facts, not settings documents or a merge of effective values.
    internal static SetupPlan Preview(Client client, SetupContext context, ReadOnlyMemory<byte> fragments)
    {
        if (context.VerifiedVersion is null || !context.CompleteScopeEvidence || !context.VerifiedReceiver)
            return new(Decision.Incomplete);
        if (!context.TrustedInteractiveWindows || !context.Unmanaged ||
            !context.StandardSourcesEnabled || !context.CustomizationsAllowed)
            return new(Decision.Restricted);

        var supported = client switch
        {
            Client.ClaudeCode => context.VerifiedVersion is { Major: 2, Minor: 1, Build: >= 243, Revision: -1 },
            Client.AntigravityCli => context.VerifiedVersion is { Major: 1, Minor: 5, Build: >= 29, Revision: -1 },
            _ => false
        };
        if (!supported) return new(Decision.Unsupported);
        if (fragments.Length is 0 or > 8192) return new(Decision.InvalidFragments);

        try
        {
            using var document = JsonDocument.Parse(fragments, Options);
            var root = document.RootElement;
            var claude = client == Client.ClaudeCode;
            ReadOnlySpan<string> scopes = claude ? ["user", "project", "local", "session"] : ["profile"];
            if (root.ValueKind != JsonValueKind.Object || root.GetPropertyCount() != scopes.Length)
                return new(Decision.InvalidFragments);

            foreach (var name in scopes)
            {
                if (!root.TryGetProperty(name, out var scope) || scope.ValueKind != JsonValueKind.Object)
                    return new(Decision.InvalidFragments);

                foreach (var field in scope.EnumerateObject())
                {
                    if (field.NameEquals("statusLine")) return new(Decision.Occupied);
                    if (claude && field.NameEquals("allowManagedHooksOnly")) return new(Decision.Restricted);
                    if (!claude || !field.NameEquals("disableAllHooks")) return new(Decision.InvalidFragments);
                    if (field.Value.ValueKind == JsonValueKind.True) return new(Decision.Restricted);
                    if (field.Value.ValueKind != JsonValueKind.False) return new(Decision.InvalidFragments);
                }
            }

            return new(Decision.PreviewOnly, claude
                ? new("user", "claude-callback", null)
                : new("profile", "antigravity-callback", true));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return new(Decision.InvalidFragments);
        }
    }
}
