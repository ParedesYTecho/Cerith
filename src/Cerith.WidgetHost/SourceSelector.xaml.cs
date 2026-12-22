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
            var group = id switch
            {
                "hardware" or "gaming" or "opencode-activity" or "history" or "antigravity" or ClaudeDesktopUsage.Grant => LocalChoices,
                _ when ManualQuota.IsCallbackGrant(id) => LocalChoices,
                _ when ManualQuota.IsGrant(id) => ImportChoices,
                _ => AccountChoices
            };
            group.Children.Add(box);
            if (id == "claude-callback") group.Children.Add(ClaudeGuide());
            if (id == "antigravity-callback") group.Children.Add(AntigravityGuide());
            if (id == OpenRouterDaily.Grant) group.Children.Add(OpenRouterGuide());
        }
    }

    private static Expander ClaudeGuide() => SetupGuide("ClaudeGuide", "Claude: Desktop or Code?", """
        Desktop only? Select Claude Desktop cache and save. No reset times. Samples expire after 30 minutes.

        For reset times, select Claude Code and save. Then press Refresh on its card in AI. Needs Claude Code 2.1.273 or later on PATH, signed in from a terminal: the Desktop sign-in is separate.

        Optional automatic updates: only if your status line is free and not managed. In Claude Code settings, use a statusLine object of type "command". Use a trusted full path to Cerith.TelemetryService.exe (forward slashes, no spaces or shell symbols) followed by:
        --statusline claude-callback

        The command displays no text. Keep Cerith open. Updates can arrive after a response in a trusted project.
        """);

    private static Expander AntigravityGuide() => SetupGuide("AntigravityGuide", "Antigravity: setup and widget IDs", """
        Select Antigravity CLI and save. Then press Refresh on its card in AI. Needs agy 1.5.29 or later on PATH, signed in. Cerith cannot read the Desktop app's panel.

        Optional automatic updates during interactive CLI sessions: keep any existing custom status line. If the slot is free, in CLI settings, use a statusLine object of type "command" with stack_with_default set to true. Use a trusted full path to Cerith.TelemetryService.exe without spaces or shell symbols followed by:
        --statusline antigravity-callback

        To keep a pool in your layout, add a Text row with its ID:

        ai.antigravity-callback.quota.gemini-5h.remaining
        ai.antigravity-callback.quota.gemini-weekly.remaining
        ai.antigravity-callback.quota.3p-5h.remaining
        ai.antigravity-callback.quota.3p-weekly.remaining

        For counts or reset times, replace .remaining with .remaining_count or .reset. Missing values are not zero.
        """);

    private static Expander OpenRouterGuide() => SetupGuide("OpenRouterGuide", "OpenRouter: one-time setup", $"""
        In Windows Credential Manager > Windows Credentials, add a generic credential:

        Address: {OpenRouterDaily.CredentialTarget}
        User name: Cerith
        Password: a regular OpenRouter API key, never a management key.

        Select OpenRouter and save. Cerith checks openrouter.ai at most once a minute. It never runs a model.

        See AI > Quotas. To keep it in your layout, add a Text row:
        {OpenRouterDaily.Remaining.Value}

        This daily allowance is not credit or guaranteed access. Some accounts and endpoints are exempt.
        """);

    private static Expander SetupGuide(string id, string title, string instructions)
    {
        var guide = new Expander
        {
            Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new TextBlock
            {
                Style = (Style)Application.Current.Resources["CerithLabelTextStyle"], IsTextSelectionEnabled = true,
                Text = instructions
            }
        };
        AutomationProperties.SetAutomationId(guide, id);
        AutomationProperties.SetName(guide, title);
        return guide;
    }

    internal void Open(SourcePermissions policy, bool confirmed)
    {
        bool editable = policy.State != SourcePolicyState.Invalid;
        foreach (var (id, box) in _boxes)
        {
            box.IsChecked = policy.Enabled.Contains(id);
            box.IsEnabled = editable;
            if (id == "antigravity")
            {
                // Preserve an old grant until explicitly removed, but never offer it as a new source.
                box.Visibility = box.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                box.IsEnabled = editable && box.IsChecked == true;
            }
        }
        Save.IsEnabled = editable;
        PolicyNote.Text = !editable
            ? "Cannot read sources.json. It was preserved. Repair it before saving. An earlier service may still be collecting."
            : confirmed ? "Saved choices loaded here. Changes wait for Save."
            : "Unconfirmed. A previous service may still collect. Stop older versions and other sessions first.";
        AutomationProperties.SetHelpText(Summary, editable ? "The draft count excludes recording and retired methods." : PolicyNote.Text);
        if (editable) DescribeDraft();
        else Summary.Text = "Saving disabled.";
        Scroll.ChangeView(null, 0, null, true);
        // At large text sizes the first option can be entirely below the disclosure.
        AutomationProperties.SetHelpText(Scroll, PolicyNote.Text);
        Scroll.Focus(FocusState.Programmatic);
    }

    // Recording and the retired RPC grant remain valid choices on disk, not reading sources.
    internal static bool CountsAsSource(string id) => id is not ("history" or "antigravity");

    private void DescribeDraft()
    {
        var count = _boxes.Count(pair => pair.Value.IsChecked == true && CountsAsSource(pair.Key));
        var recording = _boxes["history"].IsChecked == true ? "History on" : "No recording";
        Summary.Text = $"Draft: {count} · {recording}";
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
        "hardware" => ("Hardware", "Read sensors, memory, disks, network counters, system battery charge and Windows uptime.\n" +
            "For battery charge, use Configure metrics > Gaming layouts > Add battery charge. " +
            $"For uptime, add a {MetricComposition.UptimeExample.Kind} row with MetricId {MetricComposition.UptimeExample.Id} and format {MetricComposition.UptimeExample.Format}."),
        "gaming" => ("Gaming", "PresentMon can identify non-game foreground apps."),
        "opencode-activity" => ("OpenCode activity", "Read local model, provider, time and token counts."),
        "history" => ("Record local history", "Open or upgrade the database. Save eligible readings. Turning this off keeps past data."),
        ClaudeDesktopUsage.Grant => ("Claude Desktop cache", "Read cached 5h and 7d remaining percentages. No CLI needed. Account unverified. No network or history."),
        "antigravity-cli" => ("Antigravity CLI import", "Read a local snapshot only. No CLI, account or network access."),
        "claude-callback" => ("Claude Code", "5h and 7d plan limits with reset times. Refresh in AI asks your signed-in Claude Code once, and it contacts Anthropic. The status line is optional."),
        "claude-statusline" => ("Claude status line import", "Read a local snapshot only. No hook or account access."),
        "muse-import" => ("Muse Code import", "Read a local snapshot only. No CLI, account or network access."),
        "kimi-snapshot" => ("Kimi Code import", "Read a local snapshot only. No CLI, account or network access."),
        "antigravity-callback" => ("Antigravity CLI", "Gemini and third-party limits. Refresh in AI asks your signed-in agy CLI once, and it contacts Google. The status line is optional."),
        "antigravity-statusline" => ("Antigravity status line import", "Read local group percentages or counts. No hook or account access."),
        "claude-usage-report" => ("Claude weekly report import", "Read a local shared or per-model quota snapshot. No account access."),
        "deepseek-balance-import" => ("DeepSeek API balance import", "Read private USD or CNY amounts locally. History can keep them. No account access."),
        "codex" => ("Codex", "Use the ChatGPT sign-in file saved by Codex to request quota from OpenAI. API keys are not supported."),
        "cursor" => ("Cursor", "Use your Cursor desktop sign-in to request usage from Cursor. Plan limits are for individual plans only."),
        "antigravity" => ("Antigravity (retired permission)", "No quota is read. Uncheck and save to remove this old permission. No replacement is enabled."),
        "ark-coding-plan" => ("Ark Coding Plan", "Run Ark CLI with a personal SSO profile. It may contact Ark and renew its session."),
        "ark-agent-plan" => ("Ark Agent Plan", "Run the signed Ark CLI from the default Windows npm location. It may contact Ark."),
        "zcode" => ("ZCode", "Use the selected Z.ai or BigModel API key to request coding plan limits."),
        "github-copilot" => ("GitHub Copilot", "Use GitHub CLI (gh) signed in to github.com to check your account and request quota."),
        "opencode-go" => ("OpenCode Go", "Use your configured OpenCode Go API key to request quota from OpenCode."),
        "kiro" => ("Kiro", "Run kiro-cli 3.9.0+ with its existing sign-in. It may contact Kiro. The IDE alone is not enough."),
        "command-code" => ("Command Code", "Use an API key from the environment or CLI auth file to request quota and plan details from Command Code."),
        "qoder-cn" => ("Qoder CN", "Run the signed Qoder CN CLI on PATH, not Qoder International. It may contact Qoder."),
        "mistral-billing" => ("Mistral API and Vibe Code", "Uses the Cerith/Mistral/Billing generic credential from Windows Credential Manager. The API key needs organization usage permission. Reads budgets, never runs a model."),
        OpenRouterDaily.Grant => ("OpenRouter free models", "Check daily requests left (UTC) with OpenRouter using a dedicated Windows credential. Not credits or guaranteed access."),
        _ => throw new InvalidOperationException("Missing source disclosure.")
    };
}
