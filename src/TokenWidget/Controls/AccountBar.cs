using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Controls;

/// The account picker under a page title, with several Claude Code accounts: one item per account,
/// "Work · 72%" (its fullest limit) or "Work · sign-in expired", the one shown selected. Picking one
/// shows it everywhere (AppModel.Select). With OffersAll (the Activity page), a last item, "All accounts",
/// shows every account's activity there (Prefs.ActivityAllAccounts). Hidden with one account.
public sealed partial class AccountBar : UserControl
{
    public const string AllTag = "*";

    public AccountBar()
    {
        Selector = new SelectorBar();
        AutomationProperties.SetName(Selector, "Account");
        Selector.SelectionChanged += OnPicked;
        Content = Selector;
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            App.Model.PropertyChanged += OnModelChanged;
            Render();
        };
        Unloaded += (_, _) => App.Model.PropertyChanged -= OnModelChanged;
    }

    public SelectorBar Selector { get; }

    /// Adds "All accounts" after the accounts.
    public bool OffersAll { get; set; }

    /// "All accounts" was picked or left: the page shows other answers.
    public event Action? AllChanged;

    private bool _rendering;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.Accounts) or nameof(AppModel.Selected) or nameof(AppModel.State) or nameof(AppModel.Now)) Render();
    }

    public void Render()
    {
        var model = App.Model;
        var accounts = model.Accounts;
        Visibility = accounts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (accounts.Count < 2) return;
        _rendering = true;
        try
        {
            var tags = accounts.Select(a => (object)a.Account.Id).Concat(OffersAll ? [AllTag] : []).ToList();
            if (!Selector.Items.Select(i => i.Tag).SequenceEqual(tags))
            {
                Selector.Items.Clear();
                foreach (var tag in tags) Selector.Items.Add(new SelectorBarItem { Tag = tag });
            }
            for (var i = 0; i < accounts.Count; i++)
            {
                var item = Selector.Items[i];
                var state = accounts[i].State;
                var main = state.Summary?.Main;
                // A sign-in that needs fixing says so: its numbers stop moving until then.
                item.Text = state.SignInProblem is { } problem ? $"{accounts[i].Name} · {problem}"
                    : main is { Count: > 0 } ? $"{accounts[i].Name} · {main.Max(m => m.Percent)}%" : accounts[i].Name;
                ToolTipService.SetToolTip(item, App.AccountLine(accounts[i]));
            }
            if (OffersAll)
            {
                var all = Selector.Items[^1];
                all.Text = "All accounts";
                ToolTipService.SetToolTip(all, "Claude Code's activity on every account together");
            }
            var shown = OffersAll && Prefs.Current.ActivityAllAccounts ? Selector.Items[^1]
                : Selector.Items.FirstOrDefault(i => Equals(i.Tag, model.Selected.Account.Id));
            if (shown is { IsSelected: false }) shown.IsSelected = true;
        }
        finally { _rendering = false; }
    }

    private void OnPicked(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
    {
        if (_rendering || sender.SelectedItem?.Tag is not string tag) return;
        var all = tag == AllTag;
        if (OffersAll && Prefs.Current.ActivityAllAccounts != all)
        {
            Prefs.Current.ActivityAllAccounts = all;
            Prefs.Current.Save();
            if (all || App.Model.Selected.Account.Id == tag) AllChanged?.Invoke();
        }
        if (!all) App.Model.Select(tag);
    }
}
