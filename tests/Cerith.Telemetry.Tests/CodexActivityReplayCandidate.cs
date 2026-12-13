#nullable enable

using System;
using System.Collections.Generic;

namespace Cerith.Telemetry.Tests;

// Test assembly only. One synthetic source and one bounded batch; no account or coverage claim.
internal static class CodexActivityReplayCandidate
{
    internal const int MaxRows = 1024;
    internal const int MaxKeys = 256;

    internal enum Decision { Ignore, Reject, Candidate, Duplicate, Quarantine }
    internal readonly record struct Verdict(Decision AtRead, Decision AfterReplay);

    internal readonly struct Observation(bool isUsageRecord, long? origin, long? turn, long? response,
        long? writtenMs, long? input, long? output, long? total)
    {
        internal bool IsUsageRecord { get; } = isUsageRecord;
        internal long? Response { get; } = response;
        private long? Origin { get; } = origin;
        private long? Turn { get; } = turn;
        private long? Input { get; } = input;
        private long? Output { get; } = output;
        private long? Total { get; } = total;

        internal bool Valid => Origin is > 0 && Turn is > 0 && Response is > 0 &&
            writtenMs is >= 0 and <= 253402300799999 && Input is >= 0 && Output is >= 0 && Total is >= 0;

        internal bool AgreesWith(in Observation other) =>
            Origin == other.Origin && Turn == other.Turn &&
            Input == other.Input && Output == other.Output && Total == other.Total;
    }

    internal static bool TryReduce(ReadOnlySpan<Observation> rows, out Verdict[] verdicts)
    {
        verdicts = [];
        if (rows.Length > MaxRows) return false;

        const int quarantined = -1;
        var firstByResponse = new Dictionary<long, int>();
        var decisions = new Verdict[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly var row = ref rows[i];
            Decision decision;
            if (!row.IsUsageRecord) decision = Decision.Ignore;
            else if (!row.Valid || row.Response is not long key) decision = Decision.Reject;
            else if (!firstByResponse.TryGetValue(key, out int first))
            {
                // A tombstone costs the same slot as a candidate. Never evict one to admit a new key.
                if (firstByResponse.Count == MaxKeys) return false;
                firstByResponse.Add(key, i);
                decision = Decision.Candidate;
            }
            else if (first != quarantined && row.AgreesWith(rows[first])) decision = Decision.Duplicate;
            else
            {
                firstByResponse[key] = quarantined;
                decision = Decision.Quarantine;
            }
            decisions[i] = new(decision, decision);
        }

        // A late conflict also invalidates the first occurrence and all earlier copies.
        for (int i = 0; i < rows.Length; i++)
        {
            var initial = decisions[i].AtRead;
            if (initial is Decision.Candidate or Decision.Duplicate &&
                firstByResponse[rows[i].Response!.Value] == quarantined)
            {
                decisions[i] = new(initial, Decision.Quarantine);
            }
        }
        verdicts = decisions;
        return true;
    }
}
