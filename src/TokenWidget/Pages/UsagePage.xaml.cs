using System.ComponentModel;
using System.Diagnostics;
using TokenWidget.Controls;
using TokenWidget.Core.Usage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// The dashboard: the session and weekly rings, per-model weekly limits, extra usage, and this week's shares.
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
    }

    private void Render()
    {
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
        ErrorBar.Message = state.ErrorAdvice + (state.RetryAt is { } at && state.Error == UsageErrorKind.RateLimited
            ? $" Next try {Core.Usage.ResetCountdown.Absolute(at, now)}." : "")
            + (state.Usage is not null ? " The numbers below are from the last good check." : "");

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

        Fill(BreakdownList, summary.Breakdown.Select(r => (Action<MetricRow>)(row =>
            row.Show(r.DisplayName, $"{r.PercentOfLimit:0}% of your weekly limit", r.Percent, $"{r.Percent:0}%", "Neutral"))).ToList());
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
                extra.Percent, $"{extra.Percent}%", extra.Percent >= 85 ? "Critical" : extra.Percent >= 60 ? "Warning" : "Normal");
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
