#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Cerith.WidgetHost;

// An owned, non-activating layered popup, never a global topmost window. With
// WS_EX_LAYERED, WS_EX_TRANSPARENT passes clicks across process boundaries.
internal sealed class OverlayPopup : IDisposable
{
    private const uint ExLayered = 0x80000, ExTransparent = 0x20, ExToolWindow = 0x80, ExNoActivate = 0x08000000;
    private const uint RequiredStyles = ExLayered | ExTransparent | ExToolWindow | ExNoActivate;
    private const uint Popup = 0x80000000, Disabled = 0x08000000;
    private const int ExStyle = -20, ExTopmost = 8;
    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10, ShowWindow = 0x40, HideWindow = 0x80, NoOwnerZOrder = 0x200;
    private const uint KeepPosition = NoSize | NoMove | NoZOrder | NoActivate | NoOwnerZOrder;
    private const uint Owner = 4;
    private readonly nint _owner;
    private Area? _staged;
    internal nint Handle { get; private set; }

    internal readonly record struct Area(int X, int Y, int Width, int Height, uint Dpi)
    {
        internal double Scale => Dpi / 96d;
    }

    internal static Area? Current(Window window)
    {
        var owner = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (owner == 0 || !IsWindowVisible(owner) || IsIconic(owner) || GetForegroundWindow() != owner ||
            (GetWindowLongW(owner, ExStyle) & ExTopmost) != 0 || !GetClientRect(owner, out var rect)) return null;
        var dpi = GetDpiForWindow(owner);
        var origin = new Point { Y = (int)Math.Ceiling(36 * dpi / 96d) }; // keep the title bar clear
        var height = rect.Bottom - origin.Y;
        if (dpi is < 96 or > 480 || rect.Right <= 0 || height <= 0 || !ClientToScreen(owner, ref origin)) return null;
        return new(origin.X, origin.Y, rect.Right, height, dpi);
    }

    internal OverlayPopup(Window window)
    {
        _owner = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (_owner != 0)
            Handle = CreateWindowExW(RequiredStyles, "STATIC", null, Popup | Disabled, 0, 0, 0, 0, _owner, 0, 0, 0);
    }

    private bool Safe => Handle != 0 && GetWindow(Handle, Owner) == _owner &&
        (GetWindowLongW(Handle, ExStyle) & (RequiredStyles | ExTopmost)) == RequiredStyles;

    private bool Within(Area area) => GetWindowRect(Handle, out var bounds) &&
        bounds.Left == area.X && bounds.Top == area.Y &&
        bounds.Right > bounds.Left && (long)bounds.Right - bounds.Left <= area.Width &&
        bounds.Bottom > bounds.Top && (long)bounds.Bottom - bounds.Top <= area.Height;

    // RenderTargetBitmap returns premultiplied BGRA, matching a top-down 32-bit DIB.
    internal bool Stage(Area area, int width, int height, byte[] pixels)
    {
        _staged = null;
        if (!Safe || IsWindowVisible(Handle) || width is <= 0 or > 4096 || height is <= 0 or > 2048 ||
            width > area.Width || height > area.Height || pixels.Length != width * height * 4) return false;
        var dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint bitmap = 0, previous = 0;
        try
        {
            var header = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) return false;
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            previous = SelectObject(dc, bitmap);
            if (previous == 0) return false;
            var at = new Point { X = area.X, Y = area.Y };
            var size = new Point { X = width, Y = height };
            var from = new Point();
            var blend = new Blend { ConstantAlpha = 255, AlphaFormat = 1 };
            if (!UpdateLayeredWindow(Handle, 0, ref at, ref size, dc, ref from, 0, ref blend, 2) ||
                !Within(area)) return false;
            _staged = area;
            return true;
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            DeleteDC(dc);
            if (bitmap != 0) DeleteObject(bitmap);
        }
    }

    internal bool Present(Window window, Area area) =>
        _staged == area && Safe && Within(area) &&
        WinRT.Interop.WindowNative.GetWindowHandle(window) == _owner && Current(window) == area &&
        SetWindowPos(Handle, 0, 0, 0, 0, 0, KeepPosition | ShowWindow) &&
        Safe && Within(area) && Current(window) == area;

    public void Dispose()
    {
        var handle = Handle;
        Handle = 0;
        if (handle == 0 || GetWindow(handle, Owner) != _owner) return;
        if (IsWindowVisible(handle)) SetWindowPos(handle, 0, 0, 0, 0, 0, KeepPosition | HideWindow);
        DestroyWindow(handle);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Operation, Flags, ConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPels, YPels;
        public uint Colors, Important, Rgb;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string cls, string? title, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint dest, ref Point at, ref Point size, nint source,
        ref Point from, uint key, ref Blend blend, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint colors, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
}
