#nullable enable

using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Cerith.Core;

public static class MetricIpcProtocol
{
    [SupportedOSPlatform("windows")]
    public static string LocalPipeName => InstanceNames.Current.Pipe;
    public static string LaunchArgument => FormattableString.Invariant($"--ipc-version={Version}");
    public const int Version = 2;
    public const string ConsentArgument = "--explicit-sources";
    public const string WidgetControlArgument = "--widget-control=stdin-v1";
    public const byte WidgetStopByte = 1;
    public const int MaxFrameSize = 64 * 1024;

    public static Task WriteSubscribeAsync(Stream stream, MetricId id, CancellationToken cancellationToken = default) =>
        WriteAsync(stream, new Message(Version, "subscribe", id.Value), cancellationToken);

    /// <summary>Asks which metrics exist instead of subscribing to one.</summary>
    public static Task WriteListAsync(Stream stream, CancellationToken cancellationToken = default) =>
        WriteAsync(stream, new Message(Version, "list"), cancellationToken);

    /// <summary>The metric a client subscribes to, or null when it asks which metrics exist.</summary>
    public static async Task<MetricId?> ReadSubscribeAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var message = await ReadAsync(stream, "subscribe", cancellationToken, "list").ConfigureAwait(false);
        if (message.Kind == "list") return null;
        try { return new MetricId(message.MetricId ?? throw new InvalidDataException("Missing metric ID.")); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid metric ID.", ex); }
    }

    public static Task WriteAcceptedAsync(Stream stream, CancellationToken cancellationToken = default) =>
        WriteAcceptedAsync(stream, null, cancellationToken);

    public static Task WriteAcceptedAsync(Stream stream, MetricDescriptor? descriptor,
        CancellationToken cancellationToken = default) =>
        WriteAsync(stream, new Message(Version, "accepted", Descriptor: descriptor), cancellationToken);

    public static async Task<MetricDescriptor?> ReadAcceptedAsync(Stream stream,
        CancellationToken cancellationToken = default)
    {
        var message = await ReadAsync(stream, "accepted", cancellationToken).ConfigureAwait(false);
        try { return ValidateDescriptor(message.Descriptor, null); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid metric descriptor.", ex); }
    }

    public static Task WriteSnapshotAsync(Stream stream, MetricSnapshot snapshot, CancellationToken cancellationToken = default)
        => WriteSnapshotAsync(stream, snapshot, null, cancellationToken);

    public static Task WriteSnapshotAsync(Stream stream, MetricSnapshot snapshot, MetricDescriptor? descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateDescriptor(descriptor, snapshot.MetricId.Value);
        if (snapshot.WindowDuration is { Ticks: <= 0 }) throw new InvalidDataException("Invalid window duration.");
        var value = snapshot.Value;
        if (descriptor is not null && value.HasValue && descriptor.ValueKind != value.Value.Kind)
            throw new InvalidDataException("Snapshot value kind does not match its metric descriptor.");
        return WriteAsync(stream, new Message(Version, "snapshot", snapshot.MetricId.Value,
            value?.Kind, value is null ? null : Format(value.Value), snapshot.ObservedAt,
            snapshot.State, snapshot.Confidence, snapshot.Source, snapshot.ErrorCode, descriptor,
            snapshot.WindowDuration?.Ticks), cancellationToken);
    }

    public static async Task<MetricSnapshot> ReadSnapshotAsync(Stream stream, CancellationToken cancellationToken = default)
        => (await ReadSnapshotFrameAsync(stream, cancellationToken).ConfigureAwait(false)).Snapshot;

    public static async Task<(MetricSnapshot Snapshot, MetricDescriptor? Descriptor)> ReadSnapshotFrameAsync(
        Stream stream, CancellationToken cancellationToken = default)
    {
        var message = await ReadAsync(stream, "snapshot", cancellationToken).ConfigureAwait(false);
        try
        {
            var id = new MetricId(message.MetricId ?? throw new InvalidDataException("Missing metric ID."));
            var descriptor = ValidateDescriptor(message.Descriptor, id.Value);
            MetricValue? value = message.ValueKind is null ? null : Parse(message.ValueKind.Value,
                message.Value ?? throw new InvalidDataException("Missing value."));
            if (message.ValueKind is null && message.Value is not null)
                throw new InvalidDataException("Value kind is missing.");
            if (descriptor is not null && value.HasValue && descriptor.ValueKind != value.Value.Kind)
                throw new InvalidDataException("Snapshot value kind does not match its metric descriptor.");
            if (message.WindowTicks is <= 0) throw new InvalidDataException("Invalid window duration.");
            return (new MetricSnapshot(id,
                value, message.ObservedAt ?? throw new InvalidDataException("Missing timestamp."),
                message.State ?? throw new InvalidDataException("Missing state."),
                message.Confidence ?? throw new InvalidDataException("Missing confidence."),
                message.Source, message.ErrorCode)
            {
                WindowDuration = message.WindowTicks is long ticks ? TimeSpan.FromTicks(ticks) : null
            }, descriptor);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidDataException("Invalid snapshot payload.", ex);
        }
    }

    private static MetricDescriptor? ValidateDescriptor(MetricDescriptor? descriptor, string? metricId)
    {
        if (descriptor is not null && metricId is not null &&
            !StringComparer.Ordinal.Equals(descriptor.Id.Value, metricId))
            throw new InvalidDataException("Descriptor MetricId does not match the message.");
        return descriptor;
    }

    private static string Format(MetricValue value) => value.Kind switch
    {
        MetricValueKind.Double => value.AsDouble().ToString("R", CultureInfo.InvariantCulture),
        MetricValueKind.Int64 => value.AsInt64().ToString(CultureInfo.InvariantCulture),
        MetricValueKind.Decimal => value.AsDecimal().ToString(CultureInfo.InvariantCulture),
        MetricValueKind.Boolean => value.AsBoolean() ? "true" : "false",
        MetricValueKind.String => value.AsString(),
        MetricValueKind.DateTimeOffset => value.AsDateTimeOffset().ToString("O", CultureInfo.InvariantCulture),
        MetricValueKind.TimeSpan => value.AsTimeSpan().ToString("c", CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException("Unknown value kind.")
    };

    private static MetricValue Parse(MetricValueKind kind, string text) => kind switch
    {
        MetricValueKind.Double => MetricValue.From(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)),
        MetricValueKind.Int64 => MetricValue.From(long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
        MetricValueKind.Decimal => MetricValue.From(decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture)),
        MetricValueKind.Boolean => MetricValue.From(bool.Parse(text)),
        MetricValueKind.String => MetricValue.From(text),
        MetricValueKind.DateTimeOffset => MetricValue.From(DateTimeOffset.ParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None)),
        MetricValueKind.TimeSpan => MetricValue.From(TimeSpan.ParseExact(text, "c", CultureInfo.InvariantCulture)),
        _ => throw new InvalidDataException("Unknown value kind.")
    };

    private static async Task WriteAsync(Stream stream, Message message, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        if (bytes.Length > MaxFrameSize) throw new InvalidDataException("Frame exceeds limit.");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Message> ReadAsync(Stream stream, string expectedKind, CancellationToken cancellationToken,
        string? otherKind = null)
    {
        var header = new byte[4];
        if (await stream.ReadAsync(header.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) == 0)
            throw new EndOfStreamException();
        try { await stream.ReadExactlyAsync(header.AsMemory(1), cancellationToken).ConfigureAwait(false); }
        catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated frame header.", ex); }
        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameSize) throw new InvalidDataException("Invalid frame length.");
        var payload = new byte[length];
        try { await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false); }
        catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated frame payload.", ex); }
        Message message;
        try { message = JsonSerializer.Deserialize<Message>(payload) ?? throw new InvalidDataException("Empty message."); }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Invalid frame payload.", ex);
        }
        if (message.Version != Version) throw new InvalidDataException("Unsupported protocol version.");
        if (message.Kind != expectedKind && (otherKind is null || message.Kind != otherKind)) throw new InvalidDataException("Unexpected message kind.");
        return message;
    }

    private sealed record Message(int Version, string Kind, string? MetricId = null,
        MetricValueKind? ValueKind = null, string? Value = null, DateTimeOffset? ObservedAt = null,
        MetricState? State = null, MetricConfidence? Confidence = null, string? Source = null,
        string? ErrorCode = null, MetricDescriptor? Descriptor = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? WindowTicks = null);
}
