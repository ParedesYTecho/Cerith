#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Cerith.Core.History;

public sealed record HistoryAiEvent(
    DateTimeOffset At, string Source, string Model, string Provider,
    long InputTokens, long OutputTokens, long ReasoningTokens, long CacheReadTokens, long CacheWriteTokens);

public sealed partial class HistoryStore
{
    private const string OpenCodePrefix = "ai.opencode.activity.latest.";
    private const string ModelId = OpenCodePrefix + "model.id";
    private const string ProviderId = OpenCodePrefix + "model.provider";
    private const string OpenCodeSource = "opencode";

    private static readonly string[] OpenCodeTokenFields =
        ["tokens.input", "tokens.output", "tokens.reasoning", "tokens.cache.read", "tokens.cache.write"];

    private readonly Dictionary<string, MetricSnapshot> _latestActivity = new(StringComparer.Ordinal);

    private static MetricSnapshot ProtectActivityLabel(MetricSnapshot input)
    {
        if (input.Value is not { Kind: MetricValueKind.String } value) return input;
        var label = input.MetricId.Value switch
        {
            ModelId => OpenCodeActivityFields.PublicModel(value.AsString()),
            ProviderId => OpenCodeActivityFields.PublicProvider(value.AsString()),
            _ => null
        };
        if (label is null || label == value.AsString()) return input;
        return new MetricSnapshot(input.MetricId, MetricValue.From(label), input.ObservedAt, input.State,
            input.Confidence, input.Source, input.ErrorCode) { Scope = input.Scope, WindowDuration = input.WindowDuration };
    }

    // Keep source first so SQLite can walk the (source, at) primary key backwards without sorting.
    // Older private aliases must not even cross the SQLite boundary. Only generate placeholders, never SQL values.
    private static readonly string PublicEventLabels =
        $"CASE WHEN model COLLATE BINARY IN ({Slots(OpenCodeActivityFields.Models.Length)}) THEN model END, " +
        $"CASE WHEN provider COLLATE BINARY IN ({Slots(OpenCodeActivityFields.Providers.Length)}) THEN provider END";

    internal static readonly string RecentOpenCodeSql =
        $"SELECT at, {PublicEventLabels}, input, output, reasoning, cache_read, cache_write FROM ai_event " +
        "WHERE source=? AND at>=? AND at<? ORDER BY at DESC LIMIT ?";

    private static int BindEventLabels(SqliteHandle.Statement query)
    {
        var index = 1;
        foreach (var model in OpenCodeActivityFields.Models) query.Bind(index++, model);
        foreach (var provider in OpenCodeActivityFields.Providers) query.Bind(index++, provider);
        return index;
    }

    private static string Slots(int count) => string.Join(',', Enumerable.Repeat("?", count));

    /// <summary>Saved OpenCode observations in [from, to), latest first. Not a complete activity ledger.</summary>
    public IReadOnlyList<HistoryAiEvent> ReadRecentOpenCodeEvents(
        DateTimeOffset from, DateTimeOffset to, int limit, out bool hasMore)
    {
        if (limit is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(limit));
        using var query = _db.Prepare(RecentOpenCodeSql);
        var index = BindEventLabels(query);
        query.Bind(index++, OpenCodeSource);
        query.Bind(index++, CeilingMilliseconds(from));
        query.Bind(index++, CeilingMilliseconds(to));
        query.Bind(index, limit + 1L);
        var events = new List<HistoryAiEvent>();
        while (events.Count < limit && query.Step())
        {
            if (!query.IsInteger(0)) throw new InvalidDataException("Invalid activity timestamp.");
            events.Add(new HistoryAiEvent(DateTimeOffset.FromUnixTimeMilliseconds(query.Int64(0)), OpenCodeSource,
                OpenCodeActivityFields.PublicModel(query.Text(1)), OpenCodeActivityFields.PublicProvider(query.Text(2)),
                Count(3), Count(4), Count(5), Count(6), Count(7)));
        }
        hasMore = events.Count == limit && query.Step();
        return events;

        static long CeilingMilliseconds(DateTimeOffset at) =>
            at.ToUnixTimeMilliseconds() + (at.UtcTicks % TimeSpan.TicksPerMillisecond == 0 ? 0 : 1);

        long Count(int column)
        {
            if (query.IsInteger(column) && query.Int64(column) is >= 0 and <= OpenCodeActivityFields.MaxExactJsonInteger)
                return query.Int64(column);
            throw new InvalidDataException("Invalid activity token count.");
        }
    }

    /// <summary>
    /// Activity events observed in the range, oldest first. An event is one distinct "latest activity" the OpenCode collector
    /// reported; activities that happened and were superseded between two polls are not observed and are not recorded.
    /// </summary>
    public IReadOnlyList<HistoryAiEvent> ReadAiEvents(DateTimeOffset from, DateTimeOffset to, int limit = 100_000)
    {
        var events = new List<HistoryAiEvent>();
        using var statement = _db.Prepare($"SELECT at, {PublicEventLabels}, CASE WHEN source=? THEN source END, " +
            "input, output, reasoning, cache_read, cache_write FROM ai_event WHERE at>=? AND at<? ORDER BY at LIMIT ?");
        var index = BindEventLabels(statement);
        statement.Bind(index++, OpenCodeSource);
        statement.Bind(index++, from.ToUnixTimeMilliseconds());
        statement.Bind(index++, to.ToUnixTimeMilliseconds());
        statement.Bind(index, (long)limit);
        while (statement.Step())
            events.Add(new HistoryAiEvent(DateTimeOffset.FromUnixTimeMilliseconds(statement.Int64(0)),
                statement.Text(3) ?? OpenCodeActivityFields.Redacted, OpenCodeActivityFields.PublicModel(statement.Text(1)),
                OpenCodeActivityFields.PublicProvider(statement.Text(2)), statement.Int64(4), statement.Int64(5),
                statement.Int64(6), statement.Int64(7), statement.Int64(8)));
        return events;
    }

    // The collector publishes its eight values in one round with one ObservedAt, occurred_at last. A new occurred_at with a complete
    // Fresh round is a new activity; (source, at) is unique, so polls that repeat the same activity add nothing, even across restarts.
    private void TrackAiEvent(MetricSnapshot snapshot)
    {
        var name = snapshot.MetricId.Value;
        if (!name.StartsWith(OpenCodePrefix, StringComparison.Ordinal)) return;
        if (snapshot.State != MetricState.Fresh)
        {
            _latestActivity.Remove(name);
            return;
        }

        _latestActivity[name] = snapshot;
        if (name != OpenCodePrefix + "occurred_at" || snapshot.Value is not { Kind: MetricValueKind.DateTimeOffset } occurred) return;

        var tokens = new long[OpenCodeTokenFields.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            if (!TryRound(OpenCodePrefix + OpenCodeTokenFields[i], snapshot.ObservedAt, MetricValueKind.Int64, out var value)) return;
            tokens[i] = value!.Value.AsInt64();
        }

        if (!TryRound(ModelId, snapshot.ObservedAt, MetricValueKind.String, out var model) ||
            !TryRound(ProviderId, snapshot.ObservedAt, MetricValueKind.String, out var provider)) return;

        using var statement = _db.Prepare("INSERT OR IGNORE INTO ai_event(source, at, model, provider, input, output, reasoning, cache_read, cache_write) " +
                                          "VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9)");
        statement.Bind(1, OpenCodeSource);
        statement.Bind(2, occurred.AsDateTimeOffset().ToUnixTimeMilliseconds());
        statement.Bind(3, model!.Value.AsString());
        statement.Bind(4, provider!.Value.AsString());
        for (var i = 0; i < tokens.Length; i++) statement.Bind(5 + i, tokens[i]);
        statement.StepDone();
    }

    private bool TryRound(string name, DateTimeOffset observedAt, MetricValueKind kind, out MetricValue? value)
    {
        value = null;
        if (!_latestActivity.TryGetValue(name, out var snapshot) || snapshot.ObservedAt != observedAt) return false;
        if (snapshot.Value is not { } present || present.Kind != kind) return false;
        value = present;
        return true;
    }

    private void PruneAiEvents(long cutoff)
    {
        using var statement = _db.Prepare("DELETE FROM ai_event WHERE at < ?1");
        statement.Bind(1, cutoff);
        statement.StepDone();
    }
}
