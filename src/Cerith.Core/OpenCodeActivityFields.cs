#nullable enable

using System.Collections.Immutable;

namespace Cerith.Core;

/// <summary>Apply the same public-label policy to current OpenCode samples and older local observations.</summary>
public static class OpenCodeActivityFields
{
    public const long MaxExactJsonInteger = 9_007_199_254_740_991;
    public const string Redacted = "[redacted]";

    internal static readonly ImmutableArray<string> Models =
        ["gpt-6.3-astra", "gpt-6.2-astra", "gpt-6.2-sol", "gpt-6.1-sol",
         "claude-sonnet-5-5", "claude-opus-5-5", "claude-fable-5-2", "gemini-3.5-flash"];
    internal static readonly ImmutableArray<string> Providers = ["openai", "anthropic", "opencode"];

    public static string PublicModel(string? id) => id is not null && Models.Contains(id) ? id : Redacted;
    public static string PublicProvider(string? id) => id is not null && Providers.Contains(id) ? id : Redacted;
}
