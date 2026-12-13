#nullable enable

namespace Cerith.Core;

/// <summary>Apply the same public-label policy to current OpenCode samples and older local observations.</summary>
public static class OpenCodeActivityFields
{
    public const long MaxExactJsonInteger = 9_007_199_254_740_991;
    public const string Redacted = "[redacted]";

    public static string PublicModel(string? id) =>
        id is "gpt-6.3-astra" or "gpt-6.2-astra" or "gpt-6.2-sol" or "gpt-6.1-sol"
            or "claude-sonnet-5-5" or "claude-opus-5-5" or "claude-fable-5-2" or "gemini-3.5-flash"
            ? id : Redacted;

    public static string PublicProvider(string? id) =>
        id is "openai" or "anthropic" or "opencode" ? id : Redacted;
}
