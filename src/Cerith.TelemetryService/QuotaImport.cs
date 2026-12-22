#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI.AntigravityCli;
using Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;
using Cerith.TelemetryService.Providers.AI.ClaudeStatusline;
using Cerith.TelemetryService.Providers.AI.ClaudeUsageReport;
using Cerith.TelemetryService.Providers.AI.DeepSeek;
using Cerith.TelemetryService.Providers.AI.Kimi;
using Cerith.TelemetryService.Providers.AI.Muse;

namespace Cerith.TelemetryService;

internal sealed record QuotaImport(string Grant, string Source, IReadOnlyList<MetricDescriptor> Descriptors,
    Func<JsonElement, DateTimeOffset, DateTimeOffset, MetricScope, IReadOnlyList<MetricSnapshot>> Project)
{
    internal static IReadOnlyList<QuotaImport> Routes { get; } =
    [
        new("antigravity-cli", AntigravityCliProjection.Source, AntigravityCliProjection.Descriptors, AntigravityCliProjection.Project),
        new("claude-statusline", ClaudeStatuslineProjection.Source, ClaudeStatuslineProjection.Descriptors, ClaudeStatuslineProjection.Project),
        new("muse-import", MuseUsageProjection.Source, MuseUsageProjection.Descriptors, MuseUsageProjection.Project),
        new("kimi-snapshot", KimiUsageProjection.Source, KimiUsageProjection.Descriptors, KimiUsageProjection.Project),
        new("antigravity-statusline", AntigravityStatusLineProjection.Source, AntigravityStatusLineProjection.Descriptors, AntigravityStatusLineProjection.Project),
        new("claude-usage-report", ClaudeUsageReportProjection.Source, ClaudeUsageReportProjection.Descriptors, ClaudeUsageReportProjection.Project),
        new("deepseek-balance-import", DeepSeekBalanceProjection.Source, DeepSeekBalanceProjection.Descriptors, DeepSeekBalanceProjection.Project)
    ];

    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false, MaxDepth = 16 };
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private static bool BadInput(Exception ex) => ex is JsonException or FormatException or InvalidDataException
        or InvalidOperationException or ArgumentException or KeyNotFoundException or OverflowException;

    private static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or NotSupportedException;

    private static DateTimeOffset Timestamp(string? text)
    {
        if (text is not { Length: >= 20 and <= 28 } || text.Length != 20 && (text.Length < 22 || text[19] != '.') ||
            !DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp))
            throw new InvalidDataException();
        return stamp;
    }

    private (DateTimeOffset Observed, JsonElement Payload) Envelope(JsonElement root, bool stored)
    {
        if (root.ValueKind != JsonValueKind.Object || root.GetPropertyCount() != (stored ? 5 : 4) ||
            root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("source").GetString() != Grant ||
            root.GetProperty("payload").ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();
        if (stored && (root.GetProperty("epoch").GetString() is not { Length: 32 } epoch ||
            !Guid.TryParseExact(epoch, "N", out var value) || value == Guid.Empty))
            throw new InvalidDataException();
        return (Timestamp(root.GetProperty("observedAt").GetString()), root.GetProperty("payload"));
    }

    // Preview accepts a projected payload, not a whole status line or CLI output.
    // Commit accepts only the validated preview, then creates a new local epoch. Never print the epoch.
    internal static int Command(string[] args, Stream input, TextWriter output, string local, DateTimeOffset? instant = null)
    {
        if (args is not ["--import", var grant, var when] ||
            Routes.SingleOrDefault(r => r.Grant == grant) is not { } route) return 2;
        try
        {
            var bytes = new byte[QuotaImportFile.MaximumSize + 1];
            var count = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count == bytes.Length) return 2;
            using var doc = JsonDocument.Parse(bytes.AsMemory(0, count), Options);
            var now = instant ?? DateTimeOffset.UtcNow;
            var commit = when == "--commit";
            var (observed, payload) = commit ? route.Envelope(doc.RootElement, false) : (Timestamp(when), doc.RootElement);
            if (observed > now || now - observed >= Lifetime || route.Project(payload, observed, now, new()).Count == 0)
                return 2;
            string observedAt = observed.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            if (!commit)
            {
                var preview = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, source = grant, observedAt, payload });
                if (preview.Length > QuotaImportFile.MaximumSize - 64) return 2;
                output.WriteLine(Encoding.UTF8.GetString(preview));
                return 0;
            }

            var envelope = JsonSerializer.SerializeToUtf8Bytes(new
                { schema = 1, source = grant, observedAt, epoch = Guid.NewGuid().ToString("N"), payload });
            if (envelope.Length > QuotaImportFile.MaximumSize) return 2;
            using var file = new QuotaImportFile(local, grant, createImports: true);
            file.Publish(envelope, previous =>
            {
                using var old = JsonDocument.Parse(previous, Options);
                var (at, data) = route.Envelope(old.RootElement, true);
                if (observed <= at) throw new InvalidDataException();
                _ = route.Project(data, at, at, new());
            });
            return 0;
        }
        catch (Exception ex) when (BadInput(ex) || FileError(ex)) { return 2; }
    }

    internal sealed class Reader(QuotaImport route, string local)
    {
        private byte[]? _fingerprint;
        private MetricScope _scope = new();

        internal async Task RunAsync(MetricRegistry registry, MetricBus bus, CancellationToken stop)
        {
            foreach (var descriptor in route.Descriptors)
                if (!ManualQuota.Matches(descriptor.Id, route.Source) || !registry.TryRegister(descriptor))
                    throw new InvalidOperationException("Invalid import descriptor.");
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            do
            {
                stop.ThrowIfCancellationRequested();
                foreach (var snapshot in Read(DateTimeOffset.UtcNow))
                    await bus.PublishAsync(snapshot, stop).ConfigureAwait(false);
            } while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
        }

        internal IReadOnlyList<MetricSnapshot> Read(DateTimeOffset now)
        {
            MetricSnapshot Missing(MetricDescriptor d, string code, MetricState state = MetricState.Unavailable) =>
                new(d.Id, null, now, state, MetricConfidence.Unknown, route.Source, code);
            MetricSnapshot[] Absent(string code, MetricState state = MetricState.Unavailable) =>
                route.Descriptors.Select(d => Missing(d, code, state)).ToArray();

            try
            {
                using var file = new QuotaImportFile(local, route.Grant);
                var bytes = file.Read();
                using var doc = JsonDocument.Parse(bytes, Options);
                var (observed, payload) = route.Envelope(doc.RootElement, true);
                if (observed > now) throw new InvalidDataException();
                if (now - observed >= Lifetime) return Absent("import_expired");

                // File identity cannot prove an account. Even edits reusing the epoch must not join an older series.
                var fingerprint = SHA256.HashData(bytes);
                if (!_fingerprint.AsSpan().SequenceEqual(fingerprint))
                {
                    _scope = new();
                    _fingerprint = fingerprint;
                }
                var byId = route.Project(payload, observed, now, _scope).ToDictionary(sample => sample.MetricId);
                return route.Descriptors.Select(descriptor =>
                {
                    if (!byId.TryGetValue(descriptor.Id, out var point)) return Missing(descriptor, "import_missing_meter");
                    if (route.Grant is "antigravity-cli" or "antigravity-statusline" &&
                        AntigravityProjectionFields.HasPrecisionGap(point)) return point;
                    return new MetricSnapshot(descriptor.Id, point.Value, observed, MetricState.Stale, MetricConfidence.Unknown,
                        route.Source) { Scope = _scope, WindowDuration = point.WindowDuration };
                }).ToArray();
            }
            catch (FileNotFoundException) { return Absent("import_missing"); }
            catch (Exception ex) when (BadInput(ex)) { return Absent("import_invalid", MetricState.Error); }
            catch (Exception ex) when (FileError(ex)) { return Absent("import_unreadable", MetricState.Error); }
        }
    }
}
