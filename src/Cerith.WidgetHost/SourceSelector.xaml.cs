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
    private readonly Dictionary<string, StackPanel> _rows = new(StringComparer.Ordinal);
    // How to prepare a source, shown under it once it is chosen.
    private readonly Dictionary<string, Expander> _guides = new(StringComparer.Ordinal);
    // An old grant is shown only while it is on.
    private readonly StackPanel _retired = new();
    private SourcePermissions? _policy;
    // What was open before a search unfolded or folded the two lists.
    private (bool MoreAi, bool Imports)? _unsearched;
    internal event Action<string[]?>? Completed;

    public SourceSelector()
    {
        InitializeComponent();
        foreach (var id in SourcePermissions.Supported.OrderBy(id => id is "hardware" or "gaming" or "history" ? "" : Describe(id).Name, StringComparer.Ordinal))
        {
            var (name, detail) = Describe(id);
            var box = new CheckBox { Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap }, MinWidth = 0 };
            AutomationProperties.SetAutomationId(box, "Source-" + id);
            AutomationProperties.SetName(box, name);
            AutomationProperties.SetHelpText(box, Group(id) == ImportChoices ? $"{detail} {ImportConsent.Text}" : detail);
            box.Click += (_, _) => DescribeDraft();
            _boxes.Add(id, box);
            // Beside the text of its own box, so the square stays level with the name.
            var note = new TextBlock
            {
                Text = detail, Style = (Style)Application.Current.Resources["CerithCaptionTextStyle"], FontSize = 12, Margin = new(28, -4, 0, 6)
            };
            note.Tapped += (_, _) =>
            {
                if (!box.IsEnabled) return;
                box.IsChecked = box.IsChecked != true;
                DescribeDraft();
            };
            var row = id == "antigravity" ? _retired : new StackPanel();
            row.Children.Add(box);
            row.Children.Add(note);
            if (Guide(id) is { } steps)
            {
                _guides.Add(id, SetupGuide(id + "-guide", "Set up " + name, steps));
                row.Children.Add(_guides[id]);
            }
            Group(id).Children.Add(row);
            _rows.Add(id, row);
        }
    }

    private StackPanel Group(string id) => id switch
    {
        "hardware" or "gaming" or "history" => PcChoices,
        "codex" or "cursor" or "github-copilot" or "opencode-activity" or "antigravity" or ClaudeDesktopUsage.Grant => AiChoices,
        _ when ManualQuota.IsCallbackGrant(id) => AiChoices,
        _ when ManualQuota.IsGrant(id) => ImportChoices,
        _ => MoreAiChoices
    };

    private static string? Guide(string id) => id switch
    {
        "claude-callback" => """
            You need Claude Code 2.1.273 or later on PATH, signed in from a terminal. The sign-in of Claude Desktop does not count.

            After saving, Cerith asks it about every 30 minutes while AI is open and the display is on. Refresh on the card asks at once.

            Optional, to see each change while you work, and only if your status line is free and not managed: in Claude Code settings, add a statusLine object of type "command". Its command is the trusted full path to Cerith.TelemetryService.exe (forward slashes, no spaces or shell symbols) followed by:
            --statusline claude-callback

            It displays no text and needs Cerith open. Updates can arrive after a response in a trusted project.
            """,
        "antigravity-callback" => """
            You need agy 1.6.0 or later on PATH, signed in. Cerith cannot read the panel of the desktop app.

            After saving, Cerith asks it about every 30 minutes while AI is open and the display is on. Refresh on the card asks at once. Google advises other apps to ask only when a person requests it, because each time contacts its servers.

            Optional, to see each change during interactive CLI sessions, and only if your status line is free: in the CLI settings, add a statusLine object of type "command" with stack_with_default set to true. Its command is the trusted full path to Cerith.TelemetryService.exe (no spaces or shell symbols) followed by:
            --statusline antigravity-callback
            """,
        OpenRouterDaily.Grant => $"""
            In Windows Credential Manager > Windows Credentials, add a generic credential:

            Address: {OpenRouterDaily.CredentialTarget}
            User name: Cerith
            Password: a regular OpenRouter API key, never a management key.

            Cerith checks openrouter.ai at most once a minute and never runs a model. Some accounts and endpoints are exempt from this daily allowance.
            """,
        "mistral-billing" => """
            In Windows Credential Manager > Windows Credentials, add a generic credential:

            Address: Cerith/Mistral/Billing
            User name: Cerith
            Password: a Mistral API key with permission to read your organization's usage.

            Cerith checks mistral.ai at most once a minute and never runs a model.
            """,
        _ => null
    };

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

    private static Visibility MoreBelow(double scrollable, double offset) => scrollable - offset > 1 ? Visibility.Visible : Visibility.Collapsed;

    internal void Open(SourcePermissions policy, bool confirmed, bool atAi = false)
    {
        _policy = policy;
        bool editable = policy.State != SourcePolicyState.Invalid;
        foreach (var (id, box) in _boxes)
        {
            box.IsChecked = policy.Enabled.Contains(id);
            box.IsEnabled = editable;
            if (id == "antigravity")
            {
                // Preserve an old grant until explicitly removed, but never offer it as a new source.
                _retired.Visibility = Chosen(id) ? Visibility.Visible : Visibility.Collapsed;
                box.IsEnabled = editable && box.IsChecked == true;
            }
        }
        Save.IsEnabled = editable;
        PolicyNote.Text = !editable
            ? "Cerith cannot read sources.json. The file was kept; repair it before saving. An earlier service may still be collecting."
            : confirmed ? "" : "The local service has not confirmed your saved choices. An older Cerith, or one in another Windows session, may still be collecting. Close it first.";
        PolicyNote.Visibility = PolicyNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Search.Text = "";
        Filter();
        // A source that is on is never hidden.
        MoreAi.IsExpanded = _boxes.Keys.Any(id => Chosen(id) && Group(id) == MoreAiChoices);
        Imports.IsExpanded = _boxes.Keys.Any(id => Chosen(id) && Group(id) == ImportChoices);
        DescribeDraft();
        if (!editable) Summary.Text = "Saving is off.";
        UpdateLayout();
        // Who comes from the empty AI page finds the plans in sight, unless there is a warning to read first.
        Scroll.ChangeView(null, atAi && PolicyNote.Text.Length == 0 ? AiTitle.ActualOffset.Y : 0, null, true);
        // At large text sizes the first option can be entirely below the disclosure.
        AutomationProperties.SetHelpText(Scroll, $"{PolicyNote.Text} {Consent.Text} {AiConsent.Text}".Trim());
        Scroll.Focus(FocusState.Programmatic);
    }

    // Recording and the retired RPC grant remain valid choices on disk, not reading sources.
    internal static bool CountsAsSource(string id) => id is not ("history" or "antigravity");

    private void DescribeDraft()
    {
        foreach (var (id, guide) in _guides) guide.Visibility = Chosen(id) ? Visibility.Visible : Visibility.Collapsed;
        var count = _boxes.Keys.Count(id => Chosen(id) && CountsAsSource(id));
        Summary.Text = (_boxes.Keys.Any(id => Chosen(id) != _policy!.Enabled.Contains(id)) ? "After saving: " : "") +
            (count switch { 0 => "No sources on", 1 => "1 source on", _ => $"{count} sources on" }) +
            (Chosen("history") ? " · Recording history" : " · Not recording");
    }

    private bool Chosen(string id) => _boxes[id].IsChecked == true;

    private void OnSearch(object sender, TextChangedEventArgs args) => Filter();

    // Hiding a row never changes its choice: Save still reads every box.
    private void Filter()
    {
        var query = Search.Text.Trim();
        foreach (var (id, row) in _rows)
        {
            var (name, detail) = Describe(id);
            row.Visibility = (id != "antigravity" || _policy!.Enabled.Contains(id)) &&
                (name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || detail.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    ? Visibility.Visible : Visibility.Collapsed;
        }
        static bool Any(StackPanel group) => group.Children.Any(row => row.Visibility == Visibility.Visible);
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        var (pc, ai, more, imports) = (Any(PcChoices), Any(AiChoices), Any(MoreAiChoices), Any(ImportChoices));
        Consent.Visibility = Shown(query.Length == 0);
        PcTitle.Visibility = PcChoices.Visibility = Shown(pc);
        AiTitle.Visibility = AiConsent.Visibility = Shown(ai || more);
        AiChoices.Visibility = Shown(ai);
        MoreAi.Visibility = Shown(more);
        Imports.Visibility = Shown(imports);
        NoMatches.Visibility = Shown(!(pc || ai || more || imports));
        if (query.Length > 0)
        {
            _unsearched ??= (MoreAi.IsExpanded, Imports.IsExpanded);
            (MoreAi.IsExpanded, Imports.IsExpanded) = (more, imports);
            Scroll.ChangeView(null, 0, null, true);
        }
        else if (_unsearched is var (wasMore, wasImports))
        {
            // A source chosen during the search stays in sight.
            MoreAi.IsExpanded = wasMore || _boxes.Keys.Any(id => Chosen(id) && Group(id) == MoreAiChoices);
            Imports.IsExpanded = wasImports || _boxes.Keys.Any(id => Chosen(id) && Group(id) == ImportChoices);
            _unsearched = null;
        }
    }

    private void OnSave(object sender, RoutedEventArgs args) =>
        Completed?.Invoke(SourcePermissions.Supported.Where(Chosen).ToArray());

    private void OnCancel(object sender, RoutedEventArgs args) => Completed?.Invoke(null);

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape) return;
        args.Handled = true;
        Escape();
    }

    // Escape empties the search first.
    private void Escape()
    {
        if (Search.Text.Length == 0) Completed?.Invoke(null);
        else
        {
            Search.Text = "";
            Filter();
        }
    }

    // Every text says what is read, how, and who is contacted, because choosing a source is the consent to it.
    private static (string Name, string Detail) Describe(string id) => id switch
    {
        "hardware" => ("Hardware", "CPU, graphics card, memory, disks, network, battery and uptime."),
        "gaming" => ("Gaming", "FPS and frame times of full-screen games, through PresentMon. It can also see which other app is in front."),
        "history" => ("Record local history", "Saves the readings of your sources, and which games you play and when, in a database on this PC. It may upgrade an older one. Turning it off keeps past data."),
        "opencode-activity" => ("OpenCode activity", "Model, provider, time and token counts, read from its database on this PC."),
        ClaudeDesktopUsage.Grant => ("Claude Desktop", "5-hour and weekly percentages the app saved on this PC in the last 30 minutes. No reset times, network or history. Cerith cannot check whose account they belong to."),
        "claude-callback" => ("Claude Code", "5-hour and weekly limits with reset times. Runs your signed-in Claude Code about every 30 minutes while AI is open and the display is on. It contacts Anthropic."),
        "antigravity-callback" => ("Antigravity CLI", "Limits of Gemini and other models with reset times. Runs your signed-in CLI (agy) about every 30 minutes while AI is open and the display is on. It contacts Google."),
        "codex" => ("Codex", "Plan limits with reset times. Uses the ChatGPT sign-in file saved by Codex to ask OpenAI. API keys are not supported."),
        "cursor" => ("Cursor", "Usage of individual plans. Uses the sign-in of the Cursor app to ask Cursor's servers."),
        "github-copilot" => ("GitHub Copilot", "Plan quota. Uses GitHub CLI (gh), signed in to github.com, to check your account and ask GitHub."),
        "antigravity" => ("Antigravity (retired permission)", "Nothing is read. Turn it off and save to remove this old permission. No replacement is enabled."),
        "ark-coding-plan" => ("Ark Coding Plan", "Plan limits. Runs the Ark CLI every 30 seconds with a personal SSO profile. It may contact Ark and renew its session."),
        "ark-agent-plan" => ("Ark Agent Plan", "Plan limits. Runs the signed Ark CLI from the default Windows npm location every minute. It may contact Ark."),
        "zcode" => ("ZCode", "Coding plan limits. Uses the selected Z.ai or BigModel API key to ask that service."),
        "opencode-go" => ("OpenCode Go", "Plan quota. Uses your configured OpenCode Go API key to ask OpenCode."),
        "kiro" => ("Kiro", "Credits left in your plan. Runs kiro-cli 3.9.0 or later every minute with its existing sign-in. It may contact Kiro. The IDE alone is not enough."),
        "command-code" => ("Command Code", "Quota and plan. Uses an API key from the environment or the CLI's file to ask Command Code."),
        "qoder-cn" => ("Qoder CN", "Credits left in your plan. Runs the signed Qoder CN CLI on PATH every 5 minutes. It may contact Qoder. Not for Qoder International."),
        "mistral-billing" => ("Mistral API and Vibe Code", "Budgets of your organization. Asks Mistral with an API key you save in Windows."),
        OpenRouterDaily.Grant => ("OpenRouter free models", "Free requests left today (UTC), not credits or guaranteed access. Asks OpenRouter with an API key you save in Windows."),
        "antigravity-cli" => ("Antigravity CLI import", "Quota groups from the CLI."),
        "antigravity-statusline" => ("Antigravity status line import", "Percentages or counts per group."),
        "claude-statusline" => ("Claude status line import", "Shared plan limits."),
        "claude-usage-report" => ("Claude weekly report import", "Shared or per-model weekly limits."),
        "muse-import" => ("Muse Code import", "Percentage used in each limit window."),
        "kimi-snapshot" => ("Kimi Code import", "Percentage used in each limit window."),
        "deepseek-balance-import" => ("DeepSeek API balance import", "Private amounts in USD or CNY. Record local history can keep them."),
        _ => throw new InvalidOperationException("Missing source disclosure.")
    };
}
