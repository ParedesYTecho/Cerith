#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cerith.Telemetry.Tests.CodexActivityReplayCandidate;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class CodexActivityReplayTests
{
    [TestMethod]
    public void PinnedOracleMatchesEveryDecisionAndOnlyTheSurvivingCandidates()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "Codex", "activity.v1.synthetic.fixture.json")));
        var fixture = doc.RootElement;
        Assert.AreEqual("cerith.codex.activity-projection.v1", fixture.GetProperty("contract").GetString());
        Assert.AreEqual("rust-v0.177.4", fixture.GetProperty("release").GetString());
        Assert.AreEqual("50c90d2e9294930c2a5ee77eb106498f1e2a096e", fixture.GetProperty("revision").GetString());
        Assert.IsTrue(fixture.GetProperty("synthetic").GetBoolean());
        Assert.IsFalse(fixture.GetProperty("proven_account").GetBoolean());
        Assert.IsFalse(fixture.GetProperty("proven_success").GetBoolean());
        Assert.IsFalse(fixture.GetProperty("publishable").GetBoolean());

        var vectors = fixture.GetProperty("sequence").EnumerateArray().ToArray();
        Assert.AreEqual(15, vectors.Length);
        static long? Scalar(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetInt64();
        var rows = vectors.Select(v => new Observation(v[1].ValueEquals("token_usage_record"),
            Scalar(v[2]), Scalar(v[3]), Scalar(v[4]), Scalar(v[5]), Scalar(v[6][0]), Scalar(v[6][1]), Scalar(v[6][2]))).ToArray();
        Assert.IsTrue(TryReduce(rows, out var verdicts));
        Assert.AreEqual(rows.Length, verdicts.Length);
        for (int i = 0; i < rows.Length; i++)
            Assert.AreEqual(vectors[i][7].GetString(), verdicts[i].AtRead.ToString().ToLowerInvariant(), $"Vector {i}");

        var survivors = fixture.GetProperty("surviving_candidates").EnumerateArray().Select(v => v.GetInt64()).ToArray();
        CollectionAssert.AreEqual(survivors, Enumerable.Range(0, rows.Length)
            .Where(i => verdicts[i].AfterReplay == Decision.Candidate).Select(i => rows[i].Response!.Value).ToArray());
    }

    [TestMethod]
    public void AConflictRevokesPriorDuplicatesAndEveryFutureCopyInEitherOrder()
    {
        var first = Sample();
        foreach (var other in new[] { Sample(origin: 2), Sample(turn: 2), Sample(input: 9),
                                     Sample(output: 3), Sample(total: 11) })
        {
            foreach (var (a, b) in new[] { (first, other), (other, first) })
            {
                Assert.IsTrue(TryReduce([a, a, b, a, b, Sample(response: 2)], out var verdicts));
                CollectionAssert.AreEqual(new[]
                {
                    Decision.Candidate, Decision.Duplicate, Decision.Quarantine,
                    Decision.Quarantine, Decision.Quarantine, Decision.Candidate
                }, verdicts.Select(v => v.AtRead).ToArray());
                Assert.IsTrue(verdicts.Take(5).All(v => v.AfterReplay == Decision.Quarantine));
                Assert.AreEqual(Decision.Candidate, verdicts[5].AfterReplay);
            }
        }
    }

    [TestMethod]
    public void SameMillisecondIsNotIdentityAndReportedCountsAreNotReconstructedOrSummed()
    {
        Assert.IsTrue(TryReduce([
            Sample(input: long.MaxValue, output: 1, total: long.MaxValue),
            Sample(response: 2, input: long.MaxValue, output: 1, total: long.MaxValue),
            Sample(at: 0, input: long.MaxValue, output: 1, total: long.MaxValue),
            Sample(response: 3, at: 253402300799999, input: 0, output: 0, total: 0)
        ], out var verdicts));
        CollectionAssert.AreEqual(new[] { Decision.Candidate, Decision.Candidate, Decision.Duplicate, Decision.Candidate },
            verdicts.Select(v => v.AfterReplay).ToArray());
    }

    [TestMethod]
    public void InvalidAndUnqualifiedRowsNeverBecomeKeysOrConflicts()
    {
        Observation[] invalid =
        [
            Sample(origin: null), Sample(origin: 0), Sample(turn: null), Sample(turn: -1),
            Sample(response: null), Sample(response: 0), Sample(at: null), Sample(at: -1), Sample(at: 253402300800000),
            Sample(input: null), Sample(output: null), Sample(total: null),
            Sample(input: -1), Sample(output: -1), Sample(total: -1)
        ];
        Assert.IsTrue(TryReduce([Sample(), .. invalid, Sample(eligible: false, turn: 8), Sample(at: 8)], out var verdicts));
        Assert.AreEqual(Decision.Candidate, verdicts[0].AfterReplay);
        Assert.IsTrue(verdicts[1..^2].All(v => v.AfterReplay == Decision.Reject));
        Assert.AreEqual(Decision.Ignore, verdicts[^2].AfterReplay);
        Assert.AreEqual(Decision.Duplicate, verdicts[^1].AfterReplay);
    }

    [TestMethod]
    public void AFullKeySetStillHandlesReplaysButNeverEvictsQuarantinedKeys()
    {
        var rows = Enumerable.Range(1, MaxKeys).Select(i => Sample(response: i)).ToArray();
        Assert.IsTrue(TryReduce([.. rows, Sample(), Sample(origin: 2), Sample()], out var full));
        Assert.AreEqual(Decision.Quarantine, full[0].AfterReplay);
        Assert.AreEqual(Decision.Duplicate, full[^3].AtRead);
        Assert.AreEqual(Decision.Quarantine, full[^1].AtRead);
        Assert.IsFalse(TryReduce([.. rows, Sample(origin: 2), Sample(response: MaxKeys + 1)], out var over));
        Assert.AreEqual(0, over.Length);
    }

    [TestMethod]
    public void RowBudgetIncludesCopiesAndDiscardsTheEntirePrefixOnOverflow()
    {
        var copies = Enumerable.Repeat(Sample(), MaxRows).ToArray();
        Assert.IsTrue(TryReduce(copies, out var full));
        Assert.AreEqual(MaxRows, full.Length);
        Assert.AreEqual(Decision.Duplicate, full[^1].AfterReplay);
        Assert.IsFalse(TryReduce([.. copies, Sample(eligible: false)], out var over));
        Assert.AreEqual(0, over.Length);
        Assert.IsTrue(TryReduce([], out var empty));
        Assert.AreEqual(0, empty.Length);
    }

    [TestMethod]
    public void NeitherInputNorOutputFormatsExposeOpaqueTagsOrCounters()
    {
        var row = Sample(origin: 12345678, input: 87654321);
        Assert.AreEqual("{}", JsonSerializer.Serialize(row));
        Assert.AreEqual(typeof(Observation).FullName, row.ToString());
        Assert.IsTrue(TryReduce([row], out var verdicts));
        Assert.AreEqual(1, verdicts.Length);
        var json = JsonSerializer.Serialize(verdicts);
        Assert.IsFalse(json.Contains("12345678", StringComparison.Ordinal));
        Assert.IsFalse(json.Contains("87654321", StringComparison.Ordinal));
    }

    private static Observation Sample(bool eligible = true, long? origin = 1, long? turn = 1, long? response = 1,
        long? at = 1000, long? input = 8, long? output = 2, long? total = 10) =>
        new(eligible, origin, turn, response, at, input, output, total);
}
