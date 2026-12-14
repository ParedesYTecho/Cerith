#nullable enable

using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Streams;
using VirtualKey = Windows.System.VirtualKey;

namespace Cerith.WidgetHost;

// Only the tray command can start this ten-second example over Cerith itself.
// No game identity, screen capture, source grant or metric reader is involved.
internal sealed class OverlayPreview(Window owner)
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);
    private DispatcherQueueTimer? _timer;
    private OverlayPopup? _popup;
    private KeyEventHandler? _escape;
    private OverlayPopup.Area _area;
    private long _start;
    private string? _notice;

    internal (bool Enabled, bool Hide, string Label) Menu()
    {
        if (_timer is not null) return (true, true, "Hide overlay preview");
        return OverlayPopup.Current(owner) is null
            ? (false, false, "Overlay preview (bring unpinned Cerith to front)")
            : (true, false, "Preview overlay on Cerith (sample data, 10 s)");
    }

    internal string? TakeNotice()
    {
        var notice = _notice;
        _notice = null;
        return notice;
    }

    internal static bool Eligible(OverlayPopup.Area initial, OverlayPopup.Area? current, TimeSpan elapsed) =>
        current == initial && elapsed >= TimeSpan.Zero && elapsed < Duration;

    private bool Current(DispatcherQueueTimer timer) =>
        _timer == timer && Eligible(_area, OverlayPopup.Current(owner), Stopwatch.GetElapsedTime(_start));

    internal async void Start()
    {
        if (_timer is not null) return;
        DispatcherQueueTimer? timer = null;
        try
        {
            if (OverlayPopup.Current(owner) is not { } area || owner.Content is not FrameworkElement root)
            {
                _notice = "Preview cancelled: keep Cerith in front.";
                return;
            }
            _area = area;
            _start = Stopwatch.GetTimestamp();
            timer = _timer = owner.DispatcherQueue.CreateTimer();
            timer.Interval = Duration;
            timer.IsRepeating = false;
            timer.Tick += OnTimeout;
            owner.Activated += OnActivation;
            owner.AppWindow.Changed += OnChange;
            _escape = OnKeyDown;
            root.AddHandler(UIElement.KeyDownEvent, _escape, true);
            timer.Start();

            var image = await RenderAsync(area, root.ActualTheme);
            if (_timer != timer) return; // closed, cancelled or replaced while rendering
            if (!Current(timer) || image is not { } ready)
            {
                _notice = "Preview cancelled: keep Cerith in front and allow more space.";
                Dismiss();
                return;
            }
            var popup = _popup = new OverlayPopup(owner);
            if (!popup.Stage(area, ready.Width, ready.Height, ready.Pixels) ||
                !Current(timer) || !popup.Present(owner, area))
            {
                if (_timer != timer) return;
                _notice = "Preview unavailable. Keep Cerith visible and unpinned.";
                Dismiss();
            }
        }
        catch (Exception)
        {
            if (_timer != timer) return;
            _notice = "Could not render the overlay preview.";
            Dismiss();
        }
    }

    internal static async Task<(int Width, int Height, byte[] Pixels)?> RenderAsync(
        OverlayPopup.Area area, ElementTheme theme)
    {
        if (area.Dpi is < 96 or > 480 || area.Width <= 0 || area.Height <= 0) return null;
        var hidden = new Window();
        try
        {
            var strip = new OverlayStrip { RequestedTheme = theme };
            var sheet = new Grid
            {
                RequestedTheme = theme,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0))
            };
            sheet.Children.Add(strip);
            var room = new Size(area.Width / area.Scale, area.Height / area.Scale);
            // A hidden window has no useful client extent. Size its root from the measured plate.
            var size = strip.ShowExample(room);
            if (size.Width <= 0 || size.Height <= 0) return null;
            sheet.Width = size.Width;
            sheet.Height = size.Height;
            hidden.Content = sheet;
            sheet.Measure(size);
            sheet.Arrange(new Rect(0, 0, size.Width, size.Height));
            sheet.UpdateLayout();
            int width = (int)Math.Ceiling(sheet.Width * area.Scale), height = (int)Math.Ceiling(sheet.Height * area.Scale);
            if (width is <= 0 or > 4096 || height is <= 0 or > 2048 || width > area.Width || height > area.Height)
                return null;
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(sheet, width, height);
            // Trust the returned pixel extent, not the requested DIP conversion. Never allow
            // rounding to cross the owner or a scaled-down result to distort the preview.
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 || bitmap.PixelWidth > area.Width ||
                bitmap.PixelHeight > area.Height || Math.Abs(bitmap.PixelWidth - width) > 1 ||
                Math.Abs(bitmap.PixelHeight - height) > 1)
                throw new InvalidOperationException(
                    $"Overlay size mismatch: {width}x{height} requested; {bitmap.PixelWidth}x{bitmap.PixelHeight} rendered.");
            width = bitmap.PixelWidth;
            height = bitmap.PixelHeight;
            var buffer = await bitmap.GetPixelsAsync();
            if (buffer.Length != width * height * 4)
                throw new InvalidOperationException("Incomplete overlay bitmap.");
            using var reader = DataReader.FromBuffer(buffer);
            var pixels = new byte[buffer.Length];
            reader.ReadBytes(pixels);
            if (!Array.Exists(pixels, b => b != 0))
                throw new InvalidOperationException("The overlay bitmap was blank.");
            return (width, height, pixels);
        }
        finally { hidden.Close(); }
    }

    private void OnTimeout(DispatcherQueueTimer timer, object args)
    {
        if (timer == _timer) Dismiss();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_timer is null || e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        Dismiss();
    }

    private void OnActivation(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) Revoke();
    }

    private void OnChange(AppWindow sender, AppWindowChangedEventArgs e)
    {
        if (_timer is { } timer && !Current(timer)) Revoke();
    }

    internal void Revoke()
    {
        if (_timer is not null && _popup is null)
            _notice = "Preview cancelled: keep Cerith in front.";
        Dismiss();
    }

    internal void Dismiss()
    {
        if (_timer is not { } timer) return;
        _timer = null;
        _popup?.Dispose();
        _popup = null;
        timer.Stop();
        timer.Tick -= OnTimeout;
        owner.Activated -= OnActivation;
        owner.AppWindow.Changed -= OnChange;
        if (_escape is not null) owner.Content?.RemoveHandler(UIElement.KeyDownEvent, _escape);
        _escape = null;
    }
}
