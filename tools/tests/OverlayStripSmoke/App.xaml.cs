#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace Cerith.WidgetHost;

// A hidden test surface. No game, providers, IPC, window activation or desktop capture.
public partial class App : Application
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddMinutes(1);
    private static readonly Size Room = new(460, 120);
    private int _checks;
    private int _lastCheck;

    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Environment.GetCommandLineArgs() is not [_, "--verify"]) Environment.Exit(2);
        using var limit = new Timer(_ => Environment.Exit(4), null, 30000, Timeout.Infinite);
        var output = Path.Combine(AppContext.BaseDirectory, $"proof-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(output);
            var hidden = new Window();
            VerifyGate(hidden);
            VerifyEscapeOrder();
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            {
                await VerifyAsync(hidden, theme, output);
                await VerifyPopupAsync(hidden, theme, output);
            }
            hidden.Content = null;
            File.WriteAllText(Path.Combine(output, "result.txt"), $"PASS {_checks}");
            Environment.Exit(0);
        }
        catch (Exception e)
        {
            if (Directory.Exists(output))
                File.WriteAllText(Path.Combine(output, "result.txt"),
                    $"FAIL {_checks} at check line {_lastCheck}; {e.GetType().Name} {e.TargetSite?.Name}" +
                    $" exception line {new StackTrace(e, true).GetFrame(0)?.GetFileLineNumber()}" +
                    (e.Message.StartsWith("Overlay size mismatch:", StringComparison.Ordinal) ? " " + e.Message : ""));
            Environment.Exit(1);
        }
    }

    private void Check(bool condition, [CallerLineNumber] int line = 0)
    {
        _checks++;
        _lastCheck = line;
        if (!condition) throw new InvalidOperationException();
    }

    private void VerifyGate(Window hidden)
    {
        var preview = new OverlayPreview(hidden);
        Check(!preview.Menu().Enabled && OverlayPopup.Current(hidden) is null);
        preview.Start();
        Check(preview.TakeNotice() is not null && preview.TakeNotice() is null);
        Check(!preview.Menu().Enabled && !hidden.AppWindow.IsVisible);
        var area = new OverlayPopup.Area(-1000, 40, 412, 310, 96);
        Check(OverlayPreview.Eligible(area, area, TimeSpan.FromMilliseconds(9999)));
        Check(!OverlayPreview.Eligible(area, area, TimeSpan.FromSeconds(10)));
        Check(!OverlayPreview.Eligible(area, area, TimeSpan.FromMilliseconds(-1)));
        Check(!OverlayPreview.Eligible(area, null, TimeSpan.Zero));
        Check(!OverlayPreview.Eligible(area, area with { X = 100 }, TimeSpan.Zero));
        Check(!OverlayPreview.Eligible(area, area with { Dpi = 144 }, TimeSpan.Zero));
        Check(!OverlayPreview.Eligible(area, area with { Height = 50 }, TimeSpan.Zero));
    }

    private void VerifyEscapeOrder()
    {
        bool preview = true;
        int returns = 0;
        bool Dismiss()
        {
            if (!preview) return false;
            preview = false;
            return true;
        }
        void LeaveScreen() => returns++;

        Check(OverlayPreview.HandleEscape(false, Dismiss, LeaveScreen) && !preview && returns == 0);
        Check(!OverlayPreview.HandleEscape(true, Dismiss, LeaveScreen) && returns == 0);
        Check(OverlayPreview.HandleEscape(false, Dismiss, LeaveScreen) && returns == 1);
        Check(!OverlayPreview.HandleEscape(false, Dismiss, null));
        preview = true;
        Check(OverlayPreview.HandleEscape(false, Dismiss, null) && !preview);
    }

    private async Task VerifyPopupAsync(Window hidden, ElementTheme theme, string output)
    {
        var owner = WinRT.Interop.WindowNative.GetWindowHandle(hidden);
        Check(await OverlayPreview.RenderAsync(new(0, 0, 40, 10, 96), theme) is null);
        Check(await OverlayPreview.RenderAsync(new(0, 0, 420, 400, 0), theme) is null);
        foreach (var dpi in new uint[] { 96, 144, 192 })
        foreach (var minimum in new[] { false, true })
        {
            double scale = dpi / 96d;
            var area = new OverlayPopup.Area(minimum ? -700 : 42, 48, (int)((minimum ? 260 : 420) * scale),
                (int)((minimum ? 134 : 410) * scale), dpi);
            var bitmap = await OverlayPreview.RenderAsync(area, theme);
            Check(bitmap.HasValue);
            var (width, height, pixels) = bitmap!.Value;
            Check(width > 0 && width <= area.Width && height > 0 && height <= area.Height);
            Check((width < 300 * scale) == minimum);
            Check(pixels[3] == 0 && Array.Exists(pixels, p => p > 128));
            nint hwnd;
            using (var popup = new OverlayPopup(hidden))
            {
                hwnd = popup.Handle;
                Check(hwnd != 0 && GetWindow(hwnd, 4) == owner && !IsWindowVisible(hwnd));
                const int required = 0x08000000 | 0x80000 | 0x80 | 0x20;
                Check((GetWindowLongW(hwnd, -20) & (required | 8)) == required);
                Check((GetWindowLongW(hwnd, -16) & 0x08000000) != 0);
                Check(!popup.Stage(area, width, height, [0]));
                Check(!popup.Stage(area with { Width = width - 1 }, width, height, pixels));
                Check(popup.Stage(area, width, height, pixels));
                Check(GetWindowRect(hwnd, out var rect) && rect.Left == area.X && rect.Top == area.Y &&
                    rect.Right - rect.Left == width &&
                    rect.Bottom - rect.Top == height);
                Check(!IsWindowVisible(hwnd) && !hidden.AppWindow.IsVisible && OverlayPopup.Current(hidden) is null);
            }
            Check(!IsWindow(hwnd));
            if (theme == ElementTheme.Dark && minimum && dpi == 96)
                VerifyDisposal(hidden, area, width, height, pixels);
            var name = $"{theme}-{(minimum ? "minimum" : "default")}-{dpi}.png";
            await SaveAsync(output, name, width, height, pixels);
        }
    }

    private void VerifyDisposal(Window hidden, OverlayPopup.Area area, int width, int height, byte[] pixels)
    {
        using var process = Process.GetCurrentProcess();
        var gdi = GetGuiResources(process.Handle, 0);
        var user = GetGuiResources(process.Handle, 1);
        Check(gdi > 0 && user > 0);
        for (int i = 0; i < 16; i++)
        {
            using var popup = new OverlayPopup(hidden);
            Check(popup.Stage(area, width, height, pixels) && !IsWindowVisible(popup.Handle));
        }
        Check(GetGuiResources(process.Handle, 0) <= gdi && GetGuiResources(process.Handle, 1) <= user);
    }

    private static async Task SaveAsync(string output, string name, int width, int height, byte[] pixels)
    {
        using var file = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.ReadWrite);
        using var stream = file.AsRandomAccessStream();
        var png = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        png.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)width, (uint)height, 96, 96, pixels);
        await png.FlushAsync();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);

    private static MetricSnapshot Sample(string id, double value, string source = "PresentMon",
        MetricState state = MetricState.Fresh, MetricConfidence confidence = MetricConfidence.Measured,
        int delayMs = 0) => new(new MetricId(id), MetricValue.From(value), Now.AddMilliseconds(-delayMs),
            state, confidence, source);

    private async Task VerifyAsync(Window hidden, ElementTheme theme, string output)
    {
        var backdrop = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, .2) };
        backdrop.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 24, 35, 54) });
        backdrop.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 231, 240, 248) });
        var sheet = new Grid { Width = Room.Width, Height = Room.Height * 2, Background = backdrop, RequestedTheme = theme };
        var strip = new OverlayStrip();
        var wide = new OverlayStrip();
        sheet.RowDefinitions.Add(new());
        sheet.RowDefinitions.Add(new());
        Grid.SetRow(wide, 1);
        sheet.Children.Add(strip);
        sheet.Children.Add(wide);
        hidden.Content = sheet;
        var samples = new OverlayReadings(Sample("game.fps.display", 164.3), Sample("game.frametime.display", 6.14),
            Sample("cpu.total.usage", 32, "hardware"), Sample("ram.usage", 68, "hardware"));

        string Text(OverlayStrip s, string name) => ((TextBlock)s.FindName(name)).Text;
        bool Full(OverlayStrip s) => ((StackPanel)s.FindName("Hardware")).Visibility == Visibility.Visible;
        bool Gone() => strip.Visibility == Visibility.Collapsed && !Full(strip) &&
            Text(strip, "Fps") == "" && Text(strip, "Frame") == "" && Text(strip, "Cpu") == "" &&
            Text(strip, "Ram") == "" && string.IsNullOrEmpty(AutomationProperties.GetName(strip));
        void Layout()
        {
            sheet.Measure(new(sheet.Width, sheet.Height));
            sheet.Arrange(new Rect(0, 0, sheet.Width, sheet.Height));
            sheet.UpdateLayout();
            Check(!hidden.AppWindow.IsVisible);
        }
        Check(!strip.IsTabStop && !strip.IsHitTestVisible && !strip.AllowFocusOnInteraction && Gone());
        strip.Update(samples, Now, Room);
        Check(Gone());
        strip.Update(samples, Now, Room, enabled: true);
        Check(Gone());
        strip.Update(samples, Now, Room, true, true);
        wide.Update(samples, Now, Room, true, true, expanded: true);
        Layout();
        Check(strip.Visibility == Visibility.Visible && !Full(strip) && Full(wide));
        Check(Text(strip, "SampleLabel").Contains("SAMPLE DATA") &&
            AutomationProperties.GetName(wide).StartsWith("PREVIEW", StringComparison.Ordinal));
        Check(Text(strip, "Fps") == "164" && Text(strip, "Frame") == "6.14");
        Check(Text(strip, "Cpu") == "" && Text(wide, "Cpu") == "32%" && Text(wide, "Ram") == "68%");
        Check(!AutomationProperties.GetName(strip).Contains("RAM") && AutomationProperties.GetName(wide).Contains("RAM"));
        Check(strip.ActualWidth > 0 && strip.ActualWidth < wide.ActualWidth && wide.ActualWidth + 24 <= Room.Width);
        Check(wide.ActualHeight + 24 <= Room.Height);
        var anchor = strip.TransformToVisual(sheet).TransformPoint(new Point());
        Check(anchor.X == 12 && anchor.Y == 12);

        // Render control pixels at synthetic scales. Do not change monitor or Windows DPI.
        foreach (var scale in new[] { 1.0, 1.5, 2.0 })
        {
            int width = (int)(sheet.Width * scale), height = (int)(sheet.Height * scale);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(sheet, width, height);
            Check(bitmap.PixelWidth == width && bitmap.PixelHeight == height && !hidden.AppWindow.IsVisible);
            var buffer = await bitmap.GetPixelsAsync();
            using var reader = DataReader.FromBuffer(buffer);
            var pixels = new byte[buffer.Length];
            reader.ReadBytes(pixels);
            Check(pixels.Length == 4 * width * height && Array.Exists(pixels, p => p != 0));
            await SaveAsync(output, $"{theme}-{(int)(100 * scale)}.png", width, height, pixels);
        }

        foreach (var scale in new[] { 1.0, 1.5, 2.0 })
        {
            var room = new Size(640 / scale, 240 / scale);
            strip.Update(samples, Now, room, true, true, true);
            Layout();
            Check(strip.Visibility == Visibility.Visible && Full(strip) == (wide.ActualWidth + 24 <= room.Width));
            Check(strip.ActualWidth + 24 <= room.Width && strip.ActualHeight + 24 <= room.Height);
        }
        foreach (var invalid in new[]
        {
            samples with { Fps = null },
            samples with { Frame = samples.Fps },
            samples with { Fps = Sample("game.fps.display", 90, source: "other") },
            samples with { Frame = Sample("game.frametime.display", 8, delayMs: 1) },
            samples with { Frame = Sample("game.frametime.display", 8, state: MetricState.Stale) },
            samples with { Fps = Sample("game.fps.display", 90, confidence: MetricConfidence.Estimated) },
            samples with { Fps = Sample("game.fps.display", double.NaN) },
            samples with { Frame = Sample("game.frametime.display", 0) }
        })
        {
            strip.Update(samples, Now, Room, true, true, true);
            strip.Update(invalid, Now, Room, true, true, true);
            Check(Gone());
        }
        strip.Update(samples, Now.AddMilliseconds(-1), Room, true, true);
        Check(Gone());
        strip.Update(samples, Now.AddSeconds(2), Room, true, true);
        Check(Gone());
        strip.Update(samples, Now, new Size(60, 300), true, true);
        Check(Gone());
        strip.Update(samples, Now, new Size(500, 35), true, true);
        Check(Gone());
        strip.Update(samples with { Cpu = Sample("cpu.total.usage", 0, "hardware"), Ram = null }, Now, Room, true, true, true);
        Check(Text(strip, "Cpu") == "0%" && Text(strip, "Ram") == "—");
        strip.Update(samples with { Cpu = Sample("cpu.total.usage", .01, "hardware"),
            Ram = Sample("ram.usage", 99.99, "hardware") }, Now, Room, true, true, true);
        Check(Text(strip, "Cpu") == "<1%" && Text(strip, "Ram") == ">99%");
        strip.Update(samples with { Cpu = Sample("cpu.total.usage", 16, "hardware", delayMs: 2200),
            Ram = Sample("ram.usage", 101, "hardware") }, Now, Room, true, true, true);
        Check(Text(strip, "Cpu") == "—" && Text(strip, "Ram") == "—");
        strip.Update(samples, Now, Room, false, true);
        Check(Gone());
        strip.Update(samples, Now, Room, true, true);
        strip.Update(samples, Now, Room, true, false);
        Check(Gone());
        strip.Update(samples, Now, Room, true, true, true);
        strip.Dismiss();
        Check(Gone());
        Check(!hidden.AppWindow.IsVisible);
        hidden.Content = null;
    }
}
