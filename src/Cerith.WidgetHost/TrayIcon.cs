#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Cerith.WidgetHost;

internal sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = 0x8000 + 1;
    private const uint NimAdd = 0, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4;
    private const uint WmLButtonUp = 0x202, WmRButtonUp = 0x205, WmNull = 0;
    private const uint WmActivate = 0x6, WmClose = 0x10, WmEndSession = 0x16, WmDisplayChange = 0x7E, WmDpiChanged = 0x2E0;
    private const uint MfString = 0, MfGray = 1, MfChecked = 0x8, MfSeparator = 0x800;
    private const uint TpmRightButton = 2, TpmReturnCmd = 0x100;
    private const uint IdToggleVisible = 1, IdToggleCompact = 2, IdQuit = 3, IdStartup = 4, IdHistory = 5;
    private const uint IdPreview = 6, IdHidePreview = 7, IdSetDashboard = 8;
    private static readonly IntPtr IdiApplication = 32512;
    private static readonly UIntPtr SubclassId = 1;

    private readonly Window _window;
    private readonly OverlayPreview _preview;
    private readonly Func<bool> _isCompact;
    private readonly Action _toggleCompact;
    private readonly Action _showHistory;
    private readonly Func<(bool Available, bool Open)> _dashboardState;
    private readonly Func<bool, bool> _trySetDashboard;
    private readonly Action _saveWindow;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly SubclassProc _callback;
    private bool _disposed;

    internal TrayIcon(Window window, Func<bool> isCompact, Action toggleCompact, Action showHistory,
        Func<(bool Available, bool Open)> dashboardState, Func<bool, bool> trySetDashboard, Action saveWindow)
    {
        _window = window;
        _preview = new OverlayPreview(window);
        _isCompact = isCompact;
        _toggleCompact = toggleCompact;
        _showHistory = showHistory;
        _dashboardState = dashboardState;
        _trySetDashboard = trySetDashboard;
        _saveWindow = saveWindow;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _ownsIcon = ExtractIconExW(Environment.ProcessPath, 0, IntPtr.Zero, out _icon, 1) > 0 && _icon != IntPtr.Zero;
        if (!_ownsIcon) _icon = LoadIconW(IntPtr.Zero, IdiApplication);
        _callback = OnMessage;
        SetWindowSubclass(_hwnd, _callback, SubclassId, UIntPtr.Zero);
        AddIcon();
    }

    internal bool DismissPreview() => _preview.Dismiss();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _preview.Dismiss();
        var data = NewData();
        Shell_NotifyIconW(NimDelete, ref data);
        RemoveWindowSubclass(_hwnd, _callback, SubclassId);
        if (_ownsIcon) DestroyIcon(_icon);
    }

    private NotifyIconData NewData() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Hwnd = _hwnd,
        Id = 1,
        Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = CallbackMessage,
        Icon = _icon,
        Tip = "Cerith",
    };

    private void AddIcon()
    {
        var data = NewData();
        Shell_NotifyIconW(NimAdd, ref data);
    }

    private IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (message is WmClose or WmDisplayChange or WmDpiChanged ||
            (message == WmActivate && (wParam.ToInt64() & 0xFFFF) == 0)) _preview.Revoke();
        if (message == CallbackMessage)
        {
            var mouse = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouse == WmLButtonUp) ApplyVisibility(VisibilityAction());
            else if (mouse == WmRButtonUp) ShowMenu();
        }
        else if (message == _taskbarCreated) AddIcon();
        // Windows signs out or shuts down without closing the window first.
        else if (message == WmEndSession && wParam != IntPtr.Zero) _saveWindow();
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private TrayVisibilityAction VisibilityAction() => TrayWindowVisibility.Next(_window.AppWindow.IsVisible,
        _window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized });

    private void ApplyVisibility(TrayVisibilityAction action)
    {
        if (_disposed) return;
        if (action != TrayVisibilityAction.Hide) Show();
        else if (VisibilityAction() == TrayVisibilityAction.Hide) _window.AppWindow.Hide();
    }

    internal void Show()
    {
        if (_window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        _window.AppWindow.Show();
        SetForegroundWindow(_hwnd);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var visibility = VisibilityAction();
            AppendMenuW(menu, MfString, IdToggleVisible, visibility.ToString());
            AppendMenuW(menu, MfString, IdHistory, "History");
            AppendMenuW(menu, MfString, IdToggleCompact, _isCompact() ? "Expand" : "Compact");
            var dashboard = _dashboardState();
            AppendMenuW(menu, dashboard.Available ? MfString : MfGray, IdSetDashboard,
                dashboard.Open ? "Back to widget" : "Show dashboard");
            var startsWithWindows = StartupRegistration.IsEnabled();
            AppendMenuW(menu, startsWithWindows ? MfChecked : MfString, IdStartup, "Start with Windows");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, IdQuit, "Quit");
            GetCursorPos(out var point);
            SetForegroundWindow(_hwnd);
            // Check focus after the tray's normal foreground request. The preview never requests it.
            var preview = _preview.Menu();
            if (_preview.TakeNotice() is { } notice) InsertMenuW(menu, IdStartup, MfGray, 0, notice);
            InsertMenuW(menu, IdStartup, preview.Enabled ? MfString : MfGray,
                preview.Hide ? IdHidePreview : IdPreview, preview.Label);
            var command = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd, point.X, point.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);
            if (command == IdToggleVisible) ApplyVisibility(visibility);
            else if (command == IdHistory) _showHistory();
            else if (command is IdToggleCompact or IdSetDashboard)
            {
                // A minimized window has no place to remember or change, so it comes back first.
                if (VisibilityAction() == TrayVisibilityAction.Restore) Show();
                if (command == IdToggleCompact) _toggleCompact();
                else ApplyDashboard(!dashboard.Open);
            }
            else if (command == IdPreview && !_disposed) _preview.Start();
            else if (command == IdHidePreview) _preview.Dismiss();
            else if (command == IdStartup) ToggleStartup(!startsWithWindows);
            else if (command == IdQuit) _window.Close();
        }
        finally { DestroyMenu(menu); }
    }

    private void ApplyDashboard(bool show)
    {
        if (_disposed || !_trySetDashboard(show)) return;
        if (VisibilityAction() != TrayVisibilityAction.Hide) Show();
    }

    private static void ToggleStartup(bool enabled)
    {
        // The menu shows the real registry state, so a refused write is visible the next time it opens.
        try { StartupRegistration.Set(enabled, Environment.ProcessPath!); }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Debug.WriteLine(error);
        }
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string? file, int index, IntPtr large, out IntPtr small, uint count);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id, UIntPtr refData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, nuint id, string? text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool InsertMenuW(IntPtr menu, uint before, uint flags, nuint id, string text);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
