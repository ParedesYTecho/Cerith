#nullable enable

using System;
using System.IO;
using System.Text.Json;

namespace Cerith.WidgetHost;

internal sealed record WindowPlace(int X, int Y, int Width, int Height);

// The widget's own place comes first. Files of earlier versions end at Compact.
internal sealed record WindowState(int X, int Y, int Width, int Height, bool Compact,
    bool Ai = false, bool Pinned = false, WindowPlace? CompactPlace = null, bool CompactSized = false);

internal static class WindowStateStore
{
    private const int MaximumDimension = 32768;

    internal static string DefaultPath => Path.Combine(Path.GetDirectoryName(MetricCompositionStore.DefaultPath)!, "window.json");

    internal static string Serialize(WindowState state) => JsonSerializer.Serialize(state);

    internal static WindowState? Parse(string json)
    {
        try
        {
            var state = JsonSerializer.Deserialize<WindowState>(json);
            if (state is null || !HasSize(state.Width, state.Height)) return null;
            return state.CompactPlace is { } place && !HasSize(place.Width, place.Height) ? state with { CompactPlace = null } : state;
        }
        catch (JsonException) { return null; }

        static bool HasSize(int width, int height) => width is > 0 and <= MaximumDimension && height is > 0 and <= MaximumDimension;
    }

    internal static bool FitsWithin(WindowState state, int minimumWidth, int minimumHeight, int workWidth, int workHeight) =>
        state.Width >= minimumWidth && state.Height >= minimumHeight && state.Width <= workWidth && state.Height <= workHeight;

    internal static WindowState? Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void Save(string path, WindowState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Serialize(state));
    }
}
