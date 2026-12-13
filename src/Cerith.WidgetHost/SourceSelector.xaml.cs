#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Cerith.WidgetHost;

public sealed partial class SourceSelector : UserControl
{
    private readonly Dictionary<string, CheckBox> _boxes = new(StringComparer.Ordinal);
    internal event Action<string[]?>? Completed;

    public SourceSelector()
    {
        InitializeComponent();
        foreach (var id in SourcePermissions.Supported)
        {
            var (name, detail) = Describe(id);
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock
            {
                Text = detail, Style = (Style)Application.Current.Resources["CerithCaptionTextStyle"], FontSize = 12
            });
            var box = new CheckBox
            {
                Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, MinWidth = 0, Padding = new Thickness(8, 5, 0, 5)
            };
            AutomationProperties.SetAutomationId(box, "Source-" + id);
            AutomationProperties.SetName(box, name);
            AutomationProperties.SetHelpText(box, detail);
            box.Click += (_, _) => DescribeDraft();
            _boxes.Add(id, box);
            var group = id is "hardware" or "gaming" or "opencode-activity" or "history" ? LocalChoices : AccountChoices;
            group.Children.Add(box);
        }
    }

    internal void Open(SourcePermissions policy, bool confirmed)
    {
        bool editable = policy.State != SourcePolicyState.Invalid;
        foreach (var (id, box) in _boxes)
        {
            box.IsChecked = policy.Enabled.Contains(id);
            box.IsEnabled = editable;
        }
        Save.IsEnabled = editable;
        PolicyNote.Text = !editable
            ? "Cannot read sources.json. It was preserved. Repair it before saving. An earlier service may still be collecting."
            : confirmed ? "This session loaded the saved choices. Changes below are a draft until you save."
            : "Saved choices only. An earlier service may still be collecting. Stop older versions and other sessions before switching.";
        if (editable) DescribeDraft();
        else Summary.Text = "Settings unavailable. Saving disabled.";
        Scroll.ChangeView(null, 0, null, true);
        (editable ? (Control)_boxes["hardware"] : Cancel).Focus(FocusState.Programmatic);
    }

    private void DescribeDraft()
    {
        var count = _boxes.Count(pair => pair.Value.IsChecked == true && pair.Key != "history");
        Summary.Text = $"Draft: {count} selected · " + (_boxes["history"].IsChecked == true
            ? "Record all locally" : "No new history") + ". Restarts telemetry here; existing history stays.";
    }

    private void OnSave(object sender, RoutedEventArgs args) =>
        Completed?.Invoke(_boxes.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray());

    private void OnCancel(object sender, RoutedEventArgs args) => Completed?.Invoke(null);

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape) return;
        args.Handled = true;
        Completed?.Invoke(null);
    }

    private static (string Name, string Detail) Describe(string id) => id switch
    {
        "hardware" => ("Hardware", "Read device sensors, memory, disks and network counters."),
        "gaming" => ("Gaming", "Use PresentMon and identify the foreground app, even if it is not a game."),
        "opencode-activity" => ("OpenCode activity", "Read local model, provider, time and token counts. Separate from quota access."),
        "history" => ("Record local history", "Open or upgrade the database and keep all selected readings. Turning this off keeps past data."),
        "codex" => ("Codex", "Read local authorization and request quota from OpenAI."),
        "cursor" => ("Cursor", "Use local sign-in to request usage from Cursor."),
        "antigravity" => ("Antigravity", "Find the running client and query its local service."),
        "ark-coding-plan" => ("Ark Coding Plan", "Run the local CLI. It may contact the provider."),
        "ark-agent-plan" => ("Ark Agent Plan", "Run the local CLI. It may contact the provider."),
        "zcode" => ("ZCode", "Use the configured API key to request plan limits."),
        "github-copilot" => ("GitHub Copilot", "Use GitHub CLI to check your account and request quota."),
        "opencode-go" => ("OpenCode Go", "Use local authorization for an online quota request."),
        "kiro" => ("Kiro", "Run the local CLI. It may contact the provider."),
        "command-code" => ("Command Code", "Use local authorization for an online quota request."),
        "qoder-cn" => ("Qoder CN", "Run the local CLI. It may contact the provider."),
        _ => throw new InvalidOperationException("Missing source disclosure.")
    };
}
