#nullable enable

using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using System;
using System.Diagnostics;
using System.Linq;
using Cerith.Core;
using Windows.Graphics;

namespace Cerith.WidgetHost;

public partial class App : Application
{
    private MainWindow? _window;
    private SingleInstance? _instance;

    public App()
    {
        InitializeComponent();
        if (!WidgetThemeArguments.TryParse(Environment.GetCommandLineArgs().Skip(1), out var theme))
        {
            Debug.WriteLine("Invalid or repeated --theme option; using the system theme.");
            return;
        }
        if (theme == WidgetThemePreference.Light)
            RequestedTheme = ApplicationTheme.Light;
        else if (theme == WidgetThemePreference.Dark)
            RequestedTheme = ApplicationTheme.Dark;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var secondaryOnly = Environment.GetCommandLineArgs().Skip(1).Contains("--secondary-display", StringComparer.Ordinal);
        if (!WidgetLaunchGate.TryStart(secondaryOnly, () => DisplayArea.FindAll().FirstOrDefault(d => !d.IsPrimary),
            () => (_instance = SingleInstance.TryAcquire(SingleInstance.AppName,
                () => dispatcher.TryEnqueue(() => _window?.BringForward()))) is not null,
            () => SingleInstance.Signal(SingleInstance.AppName), out DisplayArea? display))
        {
            Exit();
            return;
        }
        _window = new MainWindow(display);
        if (display is not null)
            _window.AppWindow.MoveAndResize(new RectInt32(display.WorkArea.X, display.WorkArea.Y,
                Math.Min(_window.AppWindow.Size.Width, display.WorkArea.Width),
                Math.Min(_window.AppWindow.Size.Height, display.WorkArea.Height)));
        _window.Activate();
    }
}
