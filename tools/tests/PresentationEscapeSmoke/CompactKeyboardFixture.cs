#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public sealed partial class MainWindow
{
    internal async Task<int> VerifyCompactKeyboard(
        Action<MetricSubscription, string, string, double> seed,
        Func<FrameworkElement, string, Task> capture, string? output)
    {
        Install(Prepare(new MetricComposition([
            new(CompositionKind.Text, "game.fps.display.interval", "0"),
            new(CompositionKind.Text, "game.frametime.display.interval.max", "0.00"),
            new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0.0"),
            new(CompositionKind.Text, "ai.codex.quota.secondary.remaining", "0.0")
        ])));
        int checks = 0;
        var options = new FindNextElementOptions { SearchRoot = Root };
        foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
        foreach (var space in new[] { WidgetWorkspace.Game, WidgetWorkspace.Ai })
        {
            ChangeWorkspace(space);
            Root.RequestedTheme = theme;
            ToggleCompact();
            var game = space == WidgetWorkspace.Game;
            var rows = CompactPanel.Children.OfType<MetricReadout>().ToArray();
            Require(rows.Length == 2);
            var firstIndex = game ? 0 : 2;
            Apply(0, game ? "Display rate" : "Remaining · five hours", game ? "FPS" : "%", game ? 118 : 75);
            Apply(1, game ? "Longest display interval" : "Remaining · seven days", game ? "ms" : "%", game ? 24.36 : 52);

            await Size(300, 250);
            Require(CompactShell.ScrollableHeight == 0 && !CompactShell.IsTabStop);
            Require(ExpandButton.Focus(FocusState.Keyboard));
            var fitsDestination = FocusManager.FindNextElement(FocusNavigationDirection.Next, options);
            Require(fitsDestination is not null && !ReferenceEquals(fitsDestination, CompactShell));
            await Capture("fit");

            await Size(260, 170);
            Require(CompactShell.ScrollableHeight > 0 && CompactShell.IsTabStop);
            Require(Focused(ExpandButton)); // resizing alone does not move focus into the scroller
            Require(ReferenceEquals(FocusManager.FindNextElement(FocusNavigationDirection.Next, options), CompactShell));
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(CompactShell);
            Require(peer is not null && peer.GetName() == "Compact readings" && peer.GetHelpText().Contains("Escape", StringComparison.Ordinal));
            await Capture("enter");

            Require(CompactShell.Focus(FocusState.Keyboard) && Focused(CompactShell));
            await Capture("focus");
            CompactShell.ChangeView(null, CompactShell.ScrollableHeight, null, true);
            await Size(260, 170);
            Require(CompactShell.VerticalOffset > 0 && Focused(CompactShell));
            await Capture("bottom");

            await Size(300, 250);
            Require(CompactShell.ScrollableHeight == 0 && CompactShell.IsTabStop && Focused(CompactShell));
            Require(CompactPinButton.Focus(FocusState.Keyboard));
            await Size(300, 250);
            Require(!CompactShell.IsTabStop && Focused(CompactPinButton));
            await Size(260, 170);
            Require(Focused(CompactPinButton)); // don't displace a different target
            Require(CompactShell.Focus(FocusState.Keyboard) && Focused(CompactShell));
            Require(HandlePresentationEscape(false, () => false));
            Require(!_compact && !CompactShell.IsTabStop && Focused(CompactReturnTarget));
            Require(!AppWindow.IsVisible && _tray is null && _readTask.IsCompleted);

            void Apply(int row, string label, string unit, double value)
            {
                var subscription = _subscriptions[firstIndex + row];
                seed(subscription, label, unit, value);
                rows[row].Apply(subscription);
            }

            Task Capture(string key) => output is null
                ? Task.CompletedTask
                : capture(Root, Path.Combine(output, $"{theme}-{space}-{key}.png"));
        }
        _closing = true;
        _compositionStop?.Dispose();
        return checks;

        bool Focused(DependencyObject target) => ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), target);
        async Task Size(int width, int height)
        {
            var size = new Size(width, height);
            Root.Width = width;
            Root.Height = height;
            for (int i = 0; i < 3; i++)
            {
                Root.Measure(size);
                Root.Arrange(new Rect(0, 0, width, height));
                Root.UpdateLayout();
                await Task.Delay(35);
            }
        }
        void Require(bool pass, [CallerArgumentExpression(nameof(pass))] string? assertion = null)
        {
            if (!pass) throw new InvalidOperationException($"Failed: {assertion}");
            checks++;
        }
    }
}