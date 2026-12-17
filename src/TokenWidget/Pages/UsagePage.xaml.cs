using System.ComponentModel;
using System.Diagnostics;
using TokenWidget.Controls;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace TokenWidget.Pages;

/// The dashboard: the session and weekly rings and per-model weekly limits, each with the steady pace
/// marked, extra usage, and this week's shares in one split bar.
public sealed partial class UsagePage : Page
{
    public UsagePage()
    {
        InitializeComponent();
        Model.PropertyChanged += OnModelChanged;
        Loaded += (_, _) => Render();
    }

    public AppModel Model => App.Model;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Now)) Render();
        else if (e.PropertyName is nameof(AppModel.Accounts) or nameof(AppModel.Selected)) RenderAccounts();
    }

    private bool _pickingAccount;

    /// One item per account, "Work · 42%" (its fullest limit), the one shown selected. Hidden with one account.
    private void RenderAccounts()
    {
        var accounts = Model.Accounts;
        AccountBar.Visibility = accounts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (accounts.Count < 2) return;
        _pickingAccount = true;
        try
        {
            if (AccountBar.Items.Count != accounts.Count || !AccountBar.Items.Select(i => i.Tag).SequenceEqual(accounts.Select(a => (object)a.Account.Id)))
            {
                AccountBar.Items.Clear();
                foreach (var account in accounts) AccountBar.Items.Add(new SelectorBarItem { Tag = account.Account.Id });
            }
            for (var i = 0; i < accounts.Count; i++)
            {
                var item = AccountBar.Items[i];
                var main = accounts[i].State.Summary?.Main;
                // A sign-in that needs fixing says so: its numbers stop moving until then.
                var state = accounts[i].State;
                item.Text = state.SignInProblem is { } problem ? $"{accounts[i].Name} · {problem}"
                    : main is { Count: > 0 } ? $"{accounts[i].Name} · {main.Max(m => m.Percent)}%" : accounts[i].Name;
                ToolTipService.SetToolTip(item, App.AccountLine(accounts[i]));
                if (ReferenceEquals(accounts[i], Model.Selected) && !item.IsSelected) item.IsSelected = true;
            }
        }
        finally { _pickingAccount = false; }
    }

    private void OnAccountPicked(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
    {
        if (_pickingAccount || sender.SelectedItem?.Tag is not string id) return;
        Model.Select(id);
    }

    private void Render()
    {
        RenderAccounts();
        var state = Model.State;
        var now = Model.Now;
        StatusText.Text = Model.StatusLine;
        RefreshButton.IsEnabled = !state.IsRefreshing && !Model.Poller.IsOffline;

        ErrorBar.IsOpen = state.Error is not null;
        ErrorBar.Title = state.Error switch
        {
            UsageErrorKind.NoCredentials => "Not signed in",
            UsageErrorKind.TokenExpired => "Sign-in expired",
            UsageErrorKind.RateLimited => "Paused",
            _ => "Couldn't update",
        };
        ErrorBar.Message = state.AdviceFor(Model.Selected.Account) + (state.RetryAt is { } at && state.Error == UsageErrorKind.RateLimited
            ? $" Next try {Core.Usage.ResetCountdown.Absolute(at, now)}." : "")
            + (state.Usage is null ? ""
                : state.FromClaudeCode && state.FetchedAt is { } copyAt
                    ? $" The numbers below are from Claude Code's own check at {Core.Usage.ResetCountdown.Absolute(copyAt, now)}."
                    : " The numbers below are from the last good check.");

        var summary = state.Summary;
        var hasData = summary is { Main.Count: > 0 };
        Dashboard.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasData || state.Error == UsageErrorKind.NoCredentials ? Visibility.Collapsed : Visibility.Visible;
        if (!hasData) return;

        // Session and weekly side by side. Claude Ultra has no session window: the week takes the row.
        FirstCard.Show(summary!.Main[0], now);
        if (summary.Main.Count > 1)
        {
            SecondCard.Visibility = Visibility.Visible;
            SecondCard.Show(summary.Main[1], now);
            Grid.SetColumnSpan(FirstCard, 1);
        }
        else
        {
            SecondCard.Visibility = Visibility.Collapsed;
            Grid.SetColumnSpan(FirstCard, 2);
        }

        Fill(ModelsList, summary.Models.Select(m => (Action<MetricRow>)(row => row.Show(m, now))).ToList());
        ModelsGroup.Visibility = summary.Models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (summary.Extra is { } extra)
        {
            ExtraGroup.Visibility = Visibility.Visible;
            ShowExtra(extra);
        }
        else ExtraGroup.Visibility = Visibility.Collapsed;

        ShowShares(summary.Breakdown);
        BreakdownGroup.Visibility = summary.Breakdown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowExtra(ExtraUsage extra)
    {
        var currency = extra.Currency ?? "USD";
        if (!extra.IsEnabled)
        {
            var why = extra.DisabledReason switch
            {
                "out_of_credits" => "Off: no credits left",
                "org_level_disabled" => "Off for your organization",
                "org_level_disabled_until" => "Off until the spending cap resets",
                "member_level_disabled" => "Off for your account",
                "overage_not_provisioned" => "Not set up",
                _ => "Off",
            };
            ExtraRow.Show("Usage credits", why + ". Credits cover you past your plan limits.", 0, "Off", "Neutral", showBar: false);
        }
        else if (extra.IsUncapped)
            ExtraRow.Show("Usage credits", "Spent this month, no monthly limit", 0, Money(extra.SpentMajor, currency), "Neutral", showBar: false);
        else
            ExtraRow.Show("Usage credits", $"{Money(extra.SpentMajor, currency)} of {Money((extra.MonthlyLimit ?? 0) / 100, currency)} this month",
                extra.Percent, $"{extra.Percent}%", UsageColors.Of(extra.Percent).ToString());
    }

    /// This week's shares as one bar split by surface, the largest first and darkest, then a legend row
    /// per surface: its swatch, name, share of the weekly limit, and share of the week.
    private void ShowShares(IReadOnlyList<BreakdownRow> rows)
    {
        var shares = rows.OrderByDescending(r => r.Percent).ToList();
        double Shade(int i) => shares.Count == 1 ? 1 : 1 - 0.6 * i / (shares.Count - 1);

        ShareBar.Children.Clear();
        ShareBar.Children.Add(new Rectangle { Style = (Style)Resources["ShareTrackStyle"] });
        var segments = new Grid { ColumnSpacing = 2 };
        var total = shares.Sum(r => Math.Max(0, r.Percent));
        for (var i = 0; i < shares.Count; i++)
        {
            if (shares[i].Percent <= 0) continue;
            segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(shares[i].Percent, GridUnitType.Star) });
            var segment = new Rectangle { Style = (Style)Resources["ShareStyle"], Opacity = Shade(i), Tag = shares[i].Key };
            ToolTipService.SetToolTip(segment, $"{shares[i].DisplayName}: {shares[i].Percent:0}% of this week");
            Grid.SetColumn(segment, segments.ColumnDefinitions.Count - 1);
            segments.Children.Add(segment);
        }
        // Shares that come to less than 100 leave the rest of the track empty.
        if (total is > 0 and < 100) segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - total, GridUnitType.Star) });
        ShareBar.Children.Add(segments);

        ShareLegend.Children.Clear();
        ShareLegend.RowDefinitions.Clear();
        ShareLegend.ColumnDefinitions.Clear();
        ShareLegend.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ShareLegend.ColumnDefinitions.Add(new ColumnDefinition());
        ShareLegend.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < shares.Count; i++)
        {
            var r = shares[i];
            ShareLegend.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var swatch = new Rectangle
            {
                Style = (Style)Resources["ShareStyle"], Opacity = Shade(i), Width = Space.Md, Height = Space.Md,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(new TextBlock { Text = r.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis });
            name.Children.Add(new TextBlock { Text = $"{r.PercentOfLimit:0}% of your weekly limit", Style = (Style)Resources["ShareCaptionStyle"] });
            var percent = new TextBlock
            {
                Text = $"{r.Percent:0}%", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
            };
            AutomationProperties.SetName(name, $"{r.DisplayName}: {r.Percent:0}% of this week, {r.PercentOfLimit:0}% of your weekly limit");
            foreach (var (element, column) in new (FrameworkElement, int)[] { (swatch, 0), (name, 1), (percent, 2) })
            {
                Grid.SetRow(element, i);
                Grid.SetColumn(element, column);
                ShareLegend.Children.Add(element);
            }
        }
    }

    private static string Money(double amount, string currency) =>
        currency == "USD" ? $"${amount:N2}" : $"{amount:N2} {currency}";

    /// Rows separated by a hairline.
    private void Fill(StackPanel list, List<Action<MetricRow>> rows)
    {
        list.Children.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            // A style, not a brush looked up in code: the style's ThemeResource follows light and dark.
            if (i > 0) list.Children.Add(new Border { Style = (Style)Resources["DividerStyle"] });
            var row = new MetricRow();
            rows[i](row);
            list.Children.Add(row);
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Model.Refresh();

    private void OnOpenClaudeUsage(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true });
}
