#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ActivityHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 13, 30, 0, TimeSpan.Zero);
    private const string Model = "gpt-6.3-astra";
    private const string Other = "claude-sonnet-5-5";
    private string _directory = "";
    private string FileName => Path.Combine(_directory, "history.db");

    [TestInitialize]
    public void Init()
    {
        _directory = Directory.CreateTempSubdirectory("cerith-activity-view-").FullName;
        using var store = HistoryStore.OpenWriter(FileName);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (_directory.Length > 0) Directory.Delete(_directory, recursive: true);
    }

    private static List<MetricSnapshot> Poll(DateTimeOffset at, int delay, string model, long input)
    {
        MetricSnapshot Field(string field, MetricValue value) =>
            new(new MetricId("ai.opencode.activity.latest." + field), value, at.AddSeconds(delay),
                MetricState.Fresh, MetricConfidence.Measured);
        return [
            Field("tokens.input", MetricValue.From(input)),
            Field("tokens.output", MetricValue.From(20L)),
            Field("tokens.reasoning", MetricValue.From(7L)),
            Field("tokens.cache.read", MetricValue.From(11L)),
            Field("tokens.cache.write", MetricValue.From(3L)),
            Field("model.id", MetricValue.From(model)),
            Field("model.provider", MetricValue.From("openai")),
            Field("occurred_at", MetricValue.From(at))
        ];
    }

    private ActivityHistory View(string? selected = null, string? provider = null) =>
        ActivityHistory.Read(FileName, Start, Start.AddMinutes(15), selected, provider);

    [TestMethod]
    public void ShowsDistinctCompleteObservationsByCompletionTimeNotPollOrQuota()
    {
        using (var store = HistoryStore.OpenWriter(FileName))
        {
            store.Append(Poll(Start, 3, Model, 42));
            store.Append(Poll(Start, 5, Model, 42));
            var partial = Poll(Start.AddMinutes(1), 5, Model, 999);
            partial.RemoveAt(2);
            store.Append(partial);
            store.Append([new MetricSnapshot(new MetricId("ai.opencode-go.quota.weekly.remaining"),
                MetricValue.From(91d), Start.AddMinutes(4), MetricState.Fresh, MetricConfidence.Measured)]);
            store.Append(Poll(Start.AddMinutes(14), 90, Other, 52));
        }

        var view = View();
        Assert.AreEqual(2, view.Rows.Length);
        StringAssert.Contains(view.Rows[0].Heading, Other);
        StringAssert.Contains(view.Rows[1].Heading, Model);
        StringAssert.Contains(view.Rows[1].Heading, "openai");
        StringAssert.Contains(view.Rows[1].Heading, $"{Start.ToLocalTime():d MMM yyyy HH:mm:ss.fff zzz}");
        Assert.AreEqual("Input 42 · Output 20 · Reasoning 7 · Cache read 11 · Cache write 3", view.Rows[1].Tokens);
        Assert.AreEqual(1, View(Model).Rows.Length);
        StringAssert.Contains(View(Model).Rows[0].Heading, Model);
        var absent = View("gemini-3.5-flash");
        Assert.AreEqual(0, absent.Rows.Length);
        Assert.AreEqual("gemini-3.5-flash", absent.Selected);
        CollectionAssert.Contains(absent.Models, absent.Selected);
    }

    [TestMethod]
    public void FiltersSourceBeforeLimitAndIncludesOnlyHalfOpenIntervalNewestFirst()
    {
        using (var db = new SqliteHandle(FileName, false, 500))
        {
            Insert(db, -1, Model);
            Insert(db, 0, Model);
            Insert(db, 1, Other);
            Insert(db, 2, Other, source: "other");
            Insert(db, 3, Model, source: "opencode-go");
            Insert(db, 4, Model);
        }

        using var store = HistoryStore.OpenReader(FileName);
        var to = Start.AddMilliseconds(4);
        var result = store.ReadRecentOpenCodeEvents(Start, to, 2, out var more);
        Assert.IsFalse(more);
        CollectionAssert.AreEqual(new[] { Start.AddMilliseconds(1), Start }, result.Select(e => e.At).ToArray());
        var fractional = store.ReadRecentOpenCodeEvents(Start.AddTicks(1), Start.AddMilliseconds(1).AddTicks(1), 2, out _);
        Assert.AreEqual(1, fractional.Count);
        Assert.AreEqual(Other, fractional[0].Model);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => store.ReadRecentOpenCodeEvents(Start, to, -1, out _));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => store.ReadRecentOpenCodeEvents(Start, to, 129, out _));
    }

    [TestMethod]
    public void UsesSourceTimePrimaryKeyWithoutTemporarySort()
    {
        using var db = new SqliteHandle(FileName, true, 500);
        using var query = db.Prepare("EXPLAIN QUERY PLAN " + HistoryStore.RecentOpenCodeSql);
        var plan = new List<string>();
        while (query.Step()) plan.Add(query.Text(3)!);
        Assert.AreEqual(1, plan.Count);
        StringAssert.Contains(plan[0], "SEARCH ai_event USING PRIMARY KEY");
        StringAssert.Contains(plan[0], "source=?");
        StringAssert.Contains(plan[0], "at>?");
        StringAssert.Contains(plan[0], "at<?");
    }

    [TestMethod]
    public void BothHistoryReadsHideOldAliasesAndNewWritesExcludeThem()
    {
        const string alias = "private-canary";
        var poll = Poll(Start, 1, alias, 17);
        using (var store = HistoryStore.OpenWriter(FileName))
        {
            Assert.AreEqual(8, store.Append(poll).Written);
            Assert.AreEqual("openai", store.ReadRaw(poll[6].MetricId, Start, Start.AddMinutes(1)).Single().Value!.Value.AsString());
        }
        using (var db = new SqliteHandle(FileName, false, 500))
        {
            Assert.AreEqual(0L, db.ScalarInt64("SELECT count(*) FROM sample WHERE txt='private-canary'"));
            Assert.AreEqual(0L, db.ScalarInt64("SELECT count(*) FROM ai_event WHERE model='private-canary'"));
            Insert(db, 2, Model, alias);
            Insert(db, 3, alias, alias, alias);
            db.Execute("UPDATE sample SET txt='private-canary' WHERE txt='openai'");
        }
        using var reader = HistoryStore.OpenReader(FileName);
        var end = Start.AddMinutes(1);
        var events = reader.ReadAiEvents(Start, end);
        Assert.AreEqual(3, events.Count);
        Assert.AreEqual(17L, events[0].InputTokens);
        Assert.AreEqual("openai", events[0].Provider);
        Assert.AreEqual(Model, events[1].Model);
        Assert.IsFalse(string.Join("|", events).Contains(alias, StringComparison.Ordinal));
        foreach (var point in poll.Skip(5).Take(2))
            Assert.AreEqual(OpenCodeActivityFields.Redacted, reader.ReadRaw(point.MetricId, Start, end).Single().Value!.Value.AsString());
    }

    [TestMethod]
    public void SqliteNeverReturnsHistoricalAliasesToManagedCode()
    {
        using var db = new SqliteHandle(FileName, false, 500);
        Insert(db, 0, "private-canary", "team-canary");
        Insert(db, 1, Model + "\0private", "OPENAI");
        using var query = db.Prepare(HistoryStore.RecentOpenCodeSql);
        var index = 1;
        foreach (var label in OpenCodeActivityFields.Models.Concat(OpenCodeActivityFields.Providers))
            query.Bind(index++, label);
        query.Bind(index++, "opencode");
        query.Bind(index++, Start.ToUnixTimeMilliseconds());
        query.Bind(index++, Start.AddMinutes(1).ToUnixTimeMilliseconds());
        query.Bind(index, 2L);
        for (var i = 0; i < 2; i++)
        {
            Assert.IsTrue(query.Step());
            Assert.IsTrue(query.IsNull(1));
            Assert.IsTrue(query.IsNull(2));
        }
    }

    [TestMethod]
    public void OldCustomAliasesAreHiddenInRowsAndModelChoicesAndNeverBecomeAFilterGroup()
    {
        using (var db = new SqliteHandle(FileName, false, 500))
        {
            Insert(db, 0, "private-canary", "team-canary");
            Insert(db, 1, "GPT-6.3-astra", "OPENAI");
            Insert(db, 2, Model + "\0private", "openai");
            Insert(db, 3, Model, "private-canary");
        }

        var view = View();
        CollectionAssert.AreEqual(new[] { ActivityHistory.AllModels, Model }, view.Models);
        CollectionAssert.AreEqual(new[] { ActivityHistory.AllProviders, "openai" }, view.Providers);
        Assert.ThrowsExactly<ArgumentException>(() => View(provider: "team-canary"));
        Assert.ThrowsExactly<ArgumentException>(() => View(provider: "[redacted]"));
        Assert.AreEqual(4, view.Rows.Length);
        Assert.AreEqual(3, view.Rows.Count(row => row.Heading.Contains("Model hidden", StringComparison.Ordinal)));
        Assert.AreEqual(3, view.Rows.Count(row => row.Heading.Contains("Provider hidden", StringComparison.Ordinal)));
        Assert.IsFalse(view.Rows.Any(row => row.Heading.Contains("private", StringComparison.Ordinal)));
        Assert.AreEqual(1, View(Model).Rows.Length);
        Assert.ThrowsExactly<ArgumentException>(() => View("[redacted]"));
        Assert.ThrowsExactly<ArgumentException>(() => View("private-canary"));
    }

    [TestMethod]
    public void ReportedProviderAndModelIntersectWithoutLosingChoicesWhenRangeChanges()
    {
        using (var db = new SqliteHandle(FileName, false, 500))
        {
            Insert(db, 0, Model, "opencode");
            Insert(db, 1, Other, "opencode");
            Insert(db, 2, Model, "openai");
            Insert(db, 3, Other, "openai");
        }

        Assert.AreEqual(4, View().Rows.Length);
        Assert.AreEqual(2, View(provider: "opencode").Rows.Length);
        var both = View(Model, "opencode");
        Assert.AreEqual(1, both.Rows.Length);
        StringAssert.Contains(both.Rows[0].Heading, Model);
        StringAssert.EndsWith(both.Rows[0].Heading, "opencode");
        CollectionAssert.AreEqual(new[] { ActivityHistory.AllProviders, "openai", "opencode" }, both.Providers);
        CollectionAssert.Contains(both.Models, Other);

        var narrow = ActivityHistory.Read(FileName, Start.AddMilliseconds(2), Start.AddSeconds(1), Model, "opencode");
        Assert.AreEqual(0, narrow.Rows.Length);
        Assert.AreEqual("opencode", narrow.SelectedProvider);
        CollectionAssert.Contains(narrow.Providers, narrow.SelectedProvider);
        StringAssert.Contains(narrow.Summary, "No observations matched");
    }

    [TestMethod]
    public void ModelFilterSearchesBeyondEightButNotPastTheNewest128()
    {
        using (var db = new SqliteHandle(FileName, false, 500))
        {
            db.Execute("BEGIN");
            Insert(db, 0, "gemini-3.5-flash", "anthropic");
            Insert(db, 1, Other, "opencode");
            for (var i = 2; i < 129; i++) Insert(db, i, Model);
            db.Execute("COMMIT");
        }

        var view = View();
        Assert.AreEqual(8, view.Rows.Length);
        StringAssert.Contains(view.Summary, "128");
        CollectionAssert.DoesNotContain(view.Models, "gemini-3.5-flash");
        CollectionAssert.DoesNotContain(view.Providers, "anthropic");
        Assert.AreEqual(0, View(provider: "anthropic").Rows.Length);
        Assert.AreEqual(1, View(provider: "opencode").Rows.Length);
        Assert.AreEqual(1, View(Other).Rows.Length);
        Assert.AreEqual(0, View("gemini-3.5-flash").Rows.Length);
        var bounded = ActivityHistory.Read(FileName, Start, Start.AddMilliseconds(128), null);
        CollectionAssert.Contains(bounded.Models, "gemini-3.5-flash");
        Assert.IsFalse(bounded.Summary.Contains("128", StringComparison.Ordinal));
        using (var db = new SqliteHandle(FileName, false, 500))
            db.Execute("UPDATE ai_event SET input=-1 WHERE at=(SELECT min(at) FROM ai_event)");
        // The extra row indicates truncation only. Its data must not prevent reading the newest 128.
        Assert.AreEqual(8, View().Rows.Length);
        StringAssert.Contains(View().Summary, "128");
    }

    [TestMethod]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow("invalid")]
    [DataRow("9007199254740992")]
    public void MalformedCountsDoNotTurnIntoObservedTokens(string value)
    {
        using (var db = new SqliteHandle(FileName, false, 500))
        {
            Insert(db, 0, Model);
            using var update = db.Prepare("UPDATE ai_event SET cache_write=?1");
            update.Bind(1, value);
            update.StepDone();
        }
        Assert.ThrowsExactly<InvalidDataException>(() => View());
    }

    private static void Insert(SqliteHandle db, int ms, string model, string provider = "openai", string source = "opencode")
    {
        using var insert = db.Prepare("INSERT INTO ai_event VALUES(?1,?2,?3,?4,10,20,7,11,3)");
        insert.Bind(1, source);
        insert.Bind(2, Start.AddMilliseconds(ms).ToUnixTimeMilliseconds());
        insert.Bind(3, model);
        insert.Bind(4, provider);
        insert.StepDone();
    }
}
