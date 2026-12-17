using System.ComponentModel;
using System.Diagnostics;
using TokenWidget.Core.Usage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using CommunityToolkit.WinUI.Controls;

namespace TokenWidget.Pages;

/// Settings › Accounts: every Claude Code account (config folder) TokenWidget checks, which one the
/// window, tray, taskbar and widget show, its name and folder, and adding or removing one.
public sealed partial class AccountsSettingsPage : Page
{
    /// The ids and the one shown when the list was built: the list is rebuilt only when they change,
    /// so typing a name never loses its box to a refresh.
    private string _built = "";
    private readonly Dictionary<string, SettingsExpander> _cards = [];

    public AccountsSettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Model.PropertyChanged += OnModelChanged;
            Render();
        };
        Unloaded += (_, _) => App.Model.PropertyChanged -= OnModelChanged;
    }

    private static AppModel Model => App.Model;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.Accounts) or nameof(AppModel.Selected) or nameof(AppModel.State)) Render();
    }

    private void Render()
    {
        var key = string.Join("|", Model.Accounts.Select(a => a.Account.Id)) + "#" + Model.Selected.Account.Id;
        if (key != _built)
        {
            _built = key;
            AccountList.Children.Clear();
            _cards.Clear();
            foreach (var account in Model.Accounts) AccountList.Children.Add(_cards[account.Account.Id] = Card(account));
        }
        foreach (var account in Model.Accounts)
        {
            if (!_cards.TryGetValue(account.Account.Id, out var card)) continue;
            card.Header = account.Name;
            card.Description = Describe(account);
        }
    }

    /// "Team plan · Session 42% · Week 18%", or what is wrong with the sign-in.
    public static string Describe(AccountUsage account)
    {
        var state = account.State;
        var parts = new List<string>();
        if (AppModel.PlanName(state.Plan) is { } plan) parts.Add(plan);
        if (state.Summary is { Main.Count: > 0 } summary) parts.Add(summary.TrayLine());
        parts.Add(state.Error switch
        {
            UsageErrorKind.NoCredentials => "Not signed in",
            UsageErrorKind.TokenExpired => "Sign-in expired",
            UsageErrorKind.RateLimited => "Paused by Anthropic",
            null when state.Summary is null => "Not checked yet",
            null => "",
            _ => "Couldn't update",
        });
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    private SettingsExpander Card(AccountUsage account)
    {
        var id = account.Account.Id;
        var shown = ReferenceEquals(account, Model.Selected);
        var card = new SettingsExpander
        {
            Header = account.Name,
            Description = Describe(account),
            HeaderIcon = new FontIcon { Glyph = "\uE77B" },  // Contact
            Name = $"AccountExpander-{(account.Account.IsDefault ? "default" : id)}",
        };
        if (shown)
        {
            card.Content = new TextBlock { Text = "Shown", Style = (Style)Resources["ShownStyle"] };
        }
        else
        {
            var show = new Button { Content = "Show" };
            ToolTipService.SetToolTip(show, "Show this account in the window, the tray, on the taskbar and in the widget");
            AutomationProperties.SetName(show, $"Show {account.Name}");
            show.Click += (_, _) => Model.Select(id);
            card.Content = show;
        }

        var name = new TextBox { Text = account.Name, MinWidth = 200, MaxLength = 40 };
        AutomationProperties.SetName(name, "Account name");
        void Rename() => Model.RenameAccount(id, name.Text);
        name.LostFocus += (_, _) => Rename();
        name.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Rename(); e.Handled = true; } };
        card.Items.Add(new SettingsCard { Header = "Name", Description = "Shown in the tray menu, on the Usage page and in the widget.", Content = name });

        var open = new Button { Content = "Open folder" };
        open.Click += (_, _) =>
        {
            if (Directory.Exists(account.Account.Folder)) Process.Start(new ProcessStartInfo("explorer.exe", account.Account.Folder) { UseShellExecute = true });
        };
        var custom = account.Account.IsDefault && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"));
        card.Items.Add(new SettingsCard
        {
            Header = "Claude Code folder",
            Description = (custom ? "CLAUDE_CONFIG_DIR: " : "") + account.Account.Folder,
            Content = open,
        });

        if (!account.Account.IsDefault)
        {
            var remove = new Button { Content = "Remove" };
            AutomationProperties.SetName(remove, $"Remove {account.Name}");
            remove.Click += (_, _) => Model.RemoveAccount(id);
            card.Items.Add(new SettingsCard
            {
                Header = "Remove this account",
                Description = "TokenWidget stops checking it. The sign-in itself stays as it is.",
                Content = remove,
            });
        }
        return card;
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(App.MainWindow.AppWindow.Id);
        var result = await picker.PickSingleFolderAsync();
        if (result?.Path is not { Length: > 0 } folder) return;
        Add(folder);
    }

    /// Adds a folder as an account and says how it went. Public for the self-test (no picker there).
    public void Add(string folder)
    {
        var added = Model.AddAccount(folder);
        AddInfo.IsOpen = true;
        if (added is null)
        {
            AddInfo.Severity = InfoBarSeverity.Informational;
            AddInfo.Title = "Already added";
            AddInfo.Message = "That folder is already one of your accounts.";
            return;
        }
        // The approval hook goes into every account's settings once it is on.
        if (ApprovalHookSetup.IsOn) ApprovalHookSetup.Set(true);
        var signedIn = File.Exists(ClaudeCredentialsFile.PathIn(folder));
        AddInfo.Severity = signedIn ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        AddInfo.Title = $"Added {added.Name}";
        AddInfo.Message = signedIn
            ? "TokenWidget checks it from now on. Pick which account to show here, on the Usage page, or from the tray."
            : $"No sign-in in that folder yet. Run Claude Code with CLAUDE_CONFIG_DIR={folder} and sign in with /login.";
    }
}
