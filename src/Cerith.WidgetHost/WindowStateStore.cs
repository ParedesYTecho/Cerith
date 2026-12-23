#nullable enable

using System;
using System.IO;
using System.Text.Json;

namespace Cerith.WidgetHost;

// Pixels, and the display scale (DPI / 96) they were chosen at; 0 when a file of an earlier version did not say.
internal sealed record WindowPlace(int X, int Y, int Width, int Height, double Scale = 0);

// The widget's own place comes first. Files of earlier versions end at Compact.
internal sealed record WindowState(int X, int Y, int Width, int Height, bool Compact,
    bool Ai = false, bool Pinned = false, WindowPlace? CompactPlace = null, bool CompactSized = false,
    double Scale = 0, WindowPlace? DashboardPlace = null, bool DashboardMaximized = false, bool Dashboard = false);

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
            if (state.CompactPlace is { } compact && !HasSize(compact.Width, compact.Height)) state = state with { CompactPlace = null };
            return state.DashboardPlace is { } dashboard && !HasSize(dashboard.Width, dashboard.Height) ? state with { DashboardPlace = null } : state;
        }
        catch (JsonException) { return null; }

        static bool HasSize(int width, int height) => width is > 0 and <= MaximumDimension && height is > 0 and <= MaximumDimension;
    }

    /// <summary>
    /// A remembered place on the display that gets it: the size it had at its own scale, whole inside the work area.
    /// A scale of 0 keeps the size.
    /// </summary>
    internal static WindowPlace Fit(WindowPlace place, WindowPlace work, double scale)
    {
        var factor = place.Scale > 0 && scale > 0 ? scale / place.Scale : 1;
        var width = (int)Math.Min(Math.Round(place.Width * factor), work.Width);
        var height = (int)Math.Min(Math.Round(place.Height * factor), work.Height);
        return new(Math.Clamp(place.X, work.X, work.X + work.Width - width),
            Math.Clamp(place.Y, work.Y, work.Y + work.Height - height), width, height, scale > 0 ? scale : place.Scale);
    }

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
