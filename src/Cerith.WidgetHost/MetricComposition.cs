#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.WidgetHost;

internal enum CompositionKind { Text, Bar, Ring, Sparkline }

internal sealed record CompositionRow(CompositionKind Kind, string Id, string Format, double? Minimum = null, double? Maximum = null)
{
    internal void Validate()
    {
        if (Id is null) throw new InvalidDataException("Invalid metric identifier.");
        int bytes;
        try { bytes = new UTF8Encoding(false, true).GetByteCount(Id); }
        catch (EncoderFallbackException error) { throw new InvalidDataException("Invalid metric identifier.", error); }
        if (!Enum.IsDefined(Kind) || Id.Length == 0 || bytes > 256 || Id.Any(char.IsControl))
            throw new InvalidDataException("Invalid metric identifier.");
        try { _ = new MetricId(Id); }
        catch (ArgumentException exception) { throw new InvalidDataException("Invalid metric identifier.", exception); }
        if (Format is not ("0" or "0.0" or "0.00" or "0.000"))
            throw new InvalidDataException("Invalid numeric format.");
        if (Kind == CompositionKind.Text)
        {
            if (Minimum is not null || Maximum is not null) throw new InvalidDataException("Text must have no range.");
        }
        else if (Minimum is not double min || Maximum is not double max || !double.IsFinite(min) ||
                 !double.IsFinite(max) || max <= min || !double.IsFinite(max - min))
            throw new InvalidDataException("Range must have a finite positive span.");
    }
}

// Each temporary page is a separate, bounded composition. Never append its rows to the
// user's layout, or derive an ID from an account, a descriptor label or an unknown grant.
internal sealed record QuotaPreset(string Grant, string Label, MetricComposition Composition)
{
    // Explicit resets only. A billing boundary (Cursor plan) or expiry (Qoder) is not a reset.
    private static readonly (string Grant, string Id)[] ReportedResets =
    [
        ("antigravity-callback", "ai.antigravity-callback.quota.gemini-5h.reset"),
        ("antigravity-callback", "ai.antigravity-callback.quota.gemini-weekly.reset"),
        ("antigravity-callback", "ai.antigravity-callback.quota.3p-5h.reset"),
        ("antigravity-callback", "ai.antigravity-callback.quota.3p-weekly.reset"),
        ("ark-agent-plan", "ai.ark.agent_plan.5h.reset"),
        ("ark-agent-plan", "ai.ark.agent_plan.daily.reset"),
        ("ark-agent-plan", "ai.ark.agent_plan.weekly.reset"),
        ("ark-agent-plan", "ai.ark.agent_plan.monthly.reset"),
        ("ark-coding-plan", "ai.ark-coding-plan.quota.session.reset"),
        ("ark-coding-plan", "ai.ark-coding-plan.quota.weekly.reset"),
        ("ark-coding-plan", "ai.ark-coding-plan.quota.monthly.reset"),
        ("claude-callback", "ai.claude-callback.quota.five_hour.reset"),
        ("claude-callback", "ai.claude-callback.quota.seven_day.reset"),
        ("codex", "ai.codex.quota.primary.reset"),
        ("codex", "ai.codex.quota.secondary.reset"),
        ("command-code", "ai.commandcode.quota.5h.reset"),
        ("command-code", "ai.commandcode.quota.weekly.reset"),
        ("cursor", "ai.cursor.quota.grok_bot.period.reset"),
        ("github-copilot", "ai.github_copilot.quota.account.reset_at"),
        ("github-copilot", "ai.github_copilot.quota.chat.reset_at"),
        ("github-copilot", "ai.github_copilot.quota.completions.reset_at"),
        ("github-copilot", "ai.github_copilot.quota.premium_interactions.reset_at"),
        ("kiro", "ai.kiro.credits.included.reset"),
        ("mistral-billing", "ai.mistral.billing.api.reset"),
        ("mistral-billing", "ai.mistral.billing.vibe.reset"),
        ("opencode-go", "ai.opencode-go.quota.rolling.reset"),
        ("opencode-go", "ai.opencode-go.quota.weekly.reset"),
        ("opencode-go", "ai.opencode-go.quota.monthly.reset"),
        ("zcode", "ai.zcode.coding_plan.five_hour.reset_at"),
        ("zcode", "ai.zcode.coding_plan.weekly.reset_at"),
        ("zcode", "ai.zcode.coding_plan.tools.reset_at")
    ];

    private static readonly QuotaPreset[] Presets =
    [
        Page("antigravity-callback", "Antigravity CLI",
            "ai.antigravity-callback.quota.gemini-5h.remaining", "ai.antigravity-callback.quota.gemini-5h.remaining_count",
            "ai.antigravity-callback.quota.gemini-weekly.remaining", "ai.antigravity-callback.quota.gemini-weekly.remaining_count",
            "ai.antigravity-callback.quota.3p-5h.remaining", "ai.antigravity-callback.quota.3p-5h.remaining_count",
            "ai.antigravity-callback.quota.3p-weekly.remaining", "ai.antigravity-callback.quota.3p-weekly.remaining_count"),
        Page("ark-agent-plan", "Ark Agent Plan", "ai.ark.agent_plan.5h.used_percent", "ai.ark.agent_plan.daily.used_percent",
            "ai.ark.agent_plan.weekly.used_percent", "ai.ark.agent_plan.monthly.used_percent"),
        Page("ark-coding-plan", "Ark Coding Plan", "ai.ark-coding-plan.quota.session.used",
            "ai.ark-coding-plan.quota.weekly.used", "ai.ark-coding-plan.quota.monthly.used"),
        Page("claude-callback", "Claude Code", "ai.claude-callback.quota.five_hour.remaining",
            "ai.claude-callback.quota.seven_day.remaining"),
        Page(ClaudeDesktopUsage.Grant, "Claude Desktop", ClaudeDesktopUsage.FiveHour.Value,
            ClaudeDesktopUsage.SevenDay.Value),
        Page("codex", "Codex", "ai.codex.quota.primary.remaining", "ai.codex.quota.secondary.remaining"),
        Page("command-code", "Command Code", "ai.commandcode.quota.5h.used_percent", "ai.commandcode.quota.weekly.used_percent"),
        Page("cursor", "Cursor", "ai.cursor.quota.plan.total.used_percent", "ai.cursor.quota.plan.auto.used_percent",
            "ai.cursor.quota.plan.api.used_percent", "ai.cursor.quota.grok_bot.period.used_percent"),
        Page("github-copilot", "GitHub Copilot", "ai.github_copilot.quota.chat.percent_remaining",
            "ai.github_copilot.quota.completions.percent_remaining", "ai.github_copilot.quota.premium_interactions.percent_remaining"),
        Page("kiro", "Kiro", "ai.kiro.credits.included.remaining"),
        Page("mistral-billing", "Mistral API and Vibe Code", "ai.mistral.billing.api.used_percent",
            "ai.mistral.billing.vibe.used_percent"),
        Page("opencode-go", "OpenCode Go", "ai.opencode-go.quota.rolling.used",
            "ai.opencode-go.quota.weekly.used", "ai.opencode-go.quota.monthly.used"),
        new(OpenRouterDaily.Grant, "OpenRouter free models",
            new((CompositionRow[])[new CompositionRow(CompositionKind.Text, OpenRouterDaily.Remaining.Value, "0")])),
        Page("qoder-cn", "Qoder CN", "ai.qoder-cn.quota.included.remaining"),
        Page("zcode", "ZCode", "ai.zcode.coding_plan.five_hour.remaining_percent",
            "ai.zcode.coding_plan.weekly.remaining_percent", "ai.zcode.coding_plan.tools.remaining_percent")
    ];

    private static readonly ILookup<string, string> GrantsByRow = Presets
        .SelectMany(page => page.Composition.Rows.Select(row => (row.Id, page.Grant)))
        .ToLookup(entry => entry.Id, entry => entry.Grant, StringComparer.Ordinal);

    /// <summary>Whether the card of its source shows this metric without a row in the layout.</summary>
    internal static bool HasCard(string id) => GrantsByRow.Contains(id);

    // Unknown rows may belong to a custom source. Never hide them based on an ID prefix.
    internal static bool MayMatchSource(string id, IReadOnlySet<string> enabled) =>
        !HasCard(id) || GrantsByRow[id].Any(enabled.Contains);

    private static QuotaPreset Page(string grant, string label, params string[] ids)
    {
        var dates = ReportedResets.Where(r => r.Grant == grant).Select(r => r.Id);
        return new(grant, label, new(ids.Concat(dates).Select(id => new CompositionRow(CompositionKind.Text, id, "0.00"))));
    }

    private static string? ResetOwner(string id)
    {
        foreach (var reset in ReportedResets)
            if (reset.Id == id) return reset.Grant;
        return null;
    }

    internal static ImmutableArray<QuotaPreset> For(IEnumerable<string> enabled) =>
        Presets.Where(p => enabled.Contains(p.Grant, StringComparer.Ordinal)).ToImmutableArray();

    internal bool IsResetRow(int index) => ResetOwner(Composition.Rows[index].Id) == Grant;

    internal bool CanDisplay(int index, MetricDescriptor? descriptor)
    {
        if (descriptor is null || descriptor.Id.Value != Composition.Rows[index].Id) return false;
        if (descriptor.Id == OpenRouterDaily.Remaining)
            return Grant == OpenRouterDaily.Grant && OpenRouterDaily.MatchesDescriptor(descriptor);
        if (ResetOwner(descriptor.Id.Value) is { } owner)
            return Grant == owner && descriptor is { ValueKind: MetricValueKind.DateTimeOffset, Unit: null } &&
                descriptor.SemanticType == (owner is "command-code" or "cursor" ? "quota_reset" : "timestamp");
        return descriptor.ValueKind is MetricValueKind.Double or MetricValueKind.Decimal or MetricValueKind.Int64;
    }

    internal ImmutableArray<int> VisibleRows(Func<int, bool> hasValue)
    {
        var rows = Composition.Rows;
        var visible = ImmutableArray.CreateBuilder<int>();
        for (int i = 0; i < rows.Length; i++)
        {
            if (ResetOwner(rows[i].Id) is not null && !hasValue(i)) continue;
            // The same group reports a percentage OR an integer. When neither has arrived,
            // show one waiting state, not two empty rows or a guessed percentage.
            if (i + 1 < rows.Length && rows[i + 1].Id == rows[i].Id + "_count")
            {
                visible.Add(!hasValue(i) && hasValue(i + 1) ? i + 1 : i);
                i++;
            }
            else visible.Add(i);
        }
        return visible.ToImmutable();
    }

    // Keep permission checks off the UI thread, not in every subscription callback.
    // No metric is painted until both the saved and running grants have been checked.
    internal Task<bool> WatchAsync(string pipe, Func<bool> confirmed, Action<MetricSubscription[]> render,
        CancellationToken stop, IReadOnlyList<MetricSubscription>? layout = null) =>
        WatchAsync(new[] { this }, pipe, confirmed, render, stop, layout);

    internal static async Task<bool> WatchAsync(IEnumerable<QuotaPreset> pages, string pipe, Func<bool> confirmed,
        Action<MetricSubscription[]> render, CancellationToken stop, IReadOnlyList<MetricSubscription>? layout = null)
    {
        if (stop.IsCancellationRequested) return true;
        if (!await Task.Run(confirmed)) return false;
        if (stop.IsCancellationRequested) return true;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        // Inspecting a quota must not restart a live widget row or disarm its session alert.
        // Own only the selected pages' missing IDs; never cancel or detach a borrowed reader.
        var connection = new MetricConnectionAttempt();
        var readings = pages.SelectMany(p => p.Composition.Rows).Select(r => new MetricId(r.Id)).Distinct()
            .Select(id => layout?.FirstOrDefault(s => s.IsReading(id, pipe)) ??
                new MetricSubscription(id, connection, pipe)).ToArray();
        var readers = Task.WhenAll(readings.Except(layout ?? Array.Empty<MetricSubscription>())
            .Select(r => r.RunAsync(lifetime.Token)));
        try
        {
            // The first check comes sooner so an opening view does not sit empty for a whole second.
            for (var wait = TimeSpan.FromMilliseconds(250); !stop.IsCancellationRequested; wait = TimeSpan.FromSeconds(1))
            {
                await Task.Delay(wait, stop);
                if (!await Task.Run(confirmed)) return false;
                if (!stop.IsCancellationRequested) render(readings);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            await readers;
        }
        return true;
    }
}

internal sealed class MetricComposition
{
    // Each distinct metric is one pipe connection. A second graphics card, several disks and every AI row fit.
    internal const int MaximumRows = 32;

    internal ImmutableArray<CompositionRow> Rows { get; }

    internal MetricComposition(IEnumerable<CompositionRow> rows)
    {
        Rows = rows.ToImmutableArray();
        if (Rows.Length is < 1 or > MaximumRows) throw new InvalidDataException($"Composition must have 1–{MaximumRows} rows.");
        foreach (var row in Rows) row.Validate();
    }

    internal static MetricComposition Default => new((CompositionRow[])[
        new(CompositionKind.Text, "cpu.total.usage", "0"),
        new(CompositionKind.Text, "gpu.0.usage", "0"),
        new(CompositionKind.Text, "ram.usage", "0"),
        new(CompositionKind.Text, "ram.used.bytes", "0.0"),
        new(CompositionKind.Text, "ram.total.bytes", "0.0"),
        new(CompositionKind.Text, "gpu.0.vram.used.bytes", "0.0"),
        new(CompositionKind.Text, "gpu.0.vram.total.bytes", "0.0"),
        new(CompositionKind.Text, "gpu.0.temperature.core", "0"),
        new(CompositionKind.Text, "gpu.0.clock.core", "0"),
        new(CompositionKind.Text, "game.session.application", "0"),
        new(CompositionKind.Text, "game.fps.display.interval", "0"),
        new(CompositionKind.Text, "game.fps.display.p01", "0"),
        new(CompositionKind.Text, "game.frametime.display.interval", "0.0"),
        new(CompositionKind.Text, "game.frametime.display.interval.max", "0.0"),
        new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0"),
        new(CompositionKind.Text, "ai.codex.quota.secondary.remaining", "0")
    ]);

    // Starting rows of earlier versions. A saved layout equal to one of them holds no choice of its own,
    // so the widget shows the current starting rows instead. The file changes only when the user saves.
    private static readonly CompositionRow[][] FormerDefaults = new[]
    {
        new[] { "game.fps.display" },
        new[] { "game.fps.display.interval", "game.frametime.display.interval" }
    }.Select(game => new[]
    {
        new CompositionRow(CompositionKind.Text, "cpu.total.usage", "0.0"),
        new CompositionRow(CompositionKind.Bar, "cpu.total.usage", "0.0", 0, 100),
        new CompositionRow(CompositionKind.Ring, "cpu.total.usage", "0.0", 0, 100),
        new CompositionRow(CompositionKind.Text, "ram.usage", "0.0")
    }.Concat(game.Select(id => new CompositionRow(CompositionKind.Text, id, "0.0"))).Concat(new[]
    {
        new CompositionRow(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0.0"),
        new CompositionRow(CompositionKind.Bar, "ai.codex.quota.primary.remaining", "0.0", 0, 100)
    }).ToArray()).Append(
    [
        // The starting rows before RAM said how much of it is used.
        new(CompositionKind.Text, "cpu.total.usage", "0"),
        new(CompositionKind.Text, "gpu.0.usage", "0"),
        new(CompositionKind.Text, "ram.usage", "0"),
        new(CompositionKind.Text, "gpu.0.vram.used.bytes", "0.0"),
        new(CompositionKind.Text, "gpu.0.vram.total.bytes", "0.0"),
        new(CompositionKind.Text, "gpu.0.temperature.core", "0"),
        new(CompositionKind.Text, "gpu.0.clock.core", "0"),
        new(CompositionKind.Text, "game.session.application", "0"),
        new(CompositionKind.Text, "game.fps.display.interval", "0"),
        new(CompositionKind.Text, "game.fps.display.p01", "0"),
        new(CompositionKind.Text, "game.frametime.display.interval", "0.0"),
        new(CompositionKind.Text, "game.frametime.display.interval.max", "0.0"),
        new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0"),
        new(CompositionKind.Text, "ai.codex.quota.secondary.remaining", "0")
    ]).ToArray();

    internal MetricComposition OrCurrentDefault() => FormerDefaults.Any(rows => Rows.SequenceEqual(rows)) ? Default : this;

    internal ImmutableArray<CompositionRow> OverviewRows() =>
        Rows.DistinctBy(row => row.Id, StringComparer.Ordinal).ToImmutableArray();

    internal string Serialize()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("rows");
            foreach (var row in Rows)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", row.Kind.ToString());
                writer.WriteString("id", row.Id);
                writer.WriteString("format", row.Format);
                if (row.Minimum is double min) writer.WriteNumber("min", min);
                if (row.Maximum is double max) writer.WriteNumber("max", max);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        if (stream.Length > 65536) throw new InvalidDataException("Composition exceeds 64 KiB.");
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static MetricComposition Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is 0 or > 65536) throw new InvalidDataException("Invalid composition size.");
        try
        {
            using var document = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = 6 });
            var root = document.RootElement;
            RequireProperties(root, "version", "rows");
            if (root.GetProperty("version").ValueKind != JsonValueKind.Number ||
                !root.GetProperty("version").TryGetInt32(out int version) || version != 1)
                throw new NotSupportedException("Unsupported composition version.");
            var rows = root.GetProperty("rows");
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > MaximumRows)
                throw new InvalidDataException("Invalid composition row count.");
            var values = new List<CompositionRow>();
            foreach (var element in rows.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid row.");
                var kindString = element.GetProperty("kind").GetString();
                if (kindString is not ("Text" or "Bar" or "Ring" or "Sparkline"))
                    throw new InvalidDataException("Unknown composition kind.");
                var kind = Enum.Parse<CompositionKind>(kindString);
                RequireProperties(element, kind == CompositionKind.Text
                    ? ["kind", "id", "format"] : ["kind", "id", "format", "min", "max"]);
                values.Add(new CompositionRow(kind, element.GetProperty("id").GetString()!,
                    element.GetProperty("format").GetString()!,
                    kind == CompositionKind.Text ? null : element.GetProperty("min").GetDouble(),
                    kind == CompositionKind.Text ? null : element.GetProperty("max").GetDouble()));
            }
            return new MetricComposition(values);
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid composition JSON.", error); }
        catch (KeyNotFoundException error) { throw new InvalidDataException("Missing composition property.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid composition property type.", error); }
        catch (FormatException error) { throw new InvalidDataException("Invalid composition number.", error); }
    }

    private static void RequireProperties(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                throw new InvalidDataException("Unknown or duplicate composition property.");
        if (seen.Count != names.Length) throw new InvalidDataException("Missing composition property.");
    }
}
