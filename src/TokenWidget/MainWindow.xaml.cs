using TokenWidget.Pages;
using TokenWidget.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace TokenWidget;

public sealed partial class MainWindow : Window
{
    public MainWindow(AppModel model)
    {
        Model = model;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        // Standard (32 epx) caption buttons, like Windows Settings: Tall ones fill the whole 48 epx bar
        // and their hover looks oversized next to the pane toggle.
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        this.SizeAndCenter(1000, 760);
        this.MinimumSize(720, 480);
        ApplyTheme(Prefs.Current.Theme);

        foreach (var page in Enum.GetValues<SidebarPage>())
        {
            Nav.MenuItems.Add(new NavigationViewItem
            {
                Content = page.Title(),
                Icon = new FontIcon { Glyph = page.Glyph() },
                Tag = page.Id(),
            });
        }
        // Settings sits under the pages, not in the footer: one pane per group, like Windows Settings.
        // Clicking the parent only opens and closes the list.
        _settingsItem = new NavigationViewItem
        {
            Content = "Settings",
            Icon = new FontIcon { Glyph = "" },  // Settings
            Tag = SettingsSections.ParentId,
            SelectsOnInvoked = false,
        };
        foreach (var section in SettingsSections.All)
        {
            _settingsItem.MenuItems.Add(new NavigationViewItem
            {
                Content = section.Title,
                Icon = new FontIcon { Glyph = section.Glyph },
                Tag = section.Id,
            });
        }
        Nav.MenuItems.Add(_settingsItem);
        Show(model.Page.Id());
    }

    public AppModel Model { get; }

    private readonly NavigationViewItem _settingsItem;

    /// Opens a page by id: a SidebarPage id, a settings pane id, or "settings" for the first pane.
    public void Show(string id)
    {
        if (id == SettingsSections.ParentId) id = SettingsSections.All[0].Id;
        var target = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == id)
            ?? _settingsItem.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == id);
        if (target is null) return;
        // A pane inside a closed Settings list would be selected out of sight.
        if (_settingsItem.MenuItems.Contains(target)) _settingsItem.IsExpanded = true;
        if (!ReferenceEquals(Nav.SelectedItem, target)) Nav.SelectedItem = target;
    }

    /// The pane that shows now, or null on a SidebarPage.
    public SettingsSection? ShownSettings => ContentFrame.Content is Page page ? SettingsSections.All.FirstOrDefault(s => s.Page == page.GetType()) : null;

    /// "system", "light", or "dark". Also sets the caption buttons to match.
    public void ApplyTheme(string mode)
    {
        Root.RequestedTheme = Theme.Element(mode);
        AppWindow.TitleBar.PreferredTheme = mode switch
        {
            "light" => TitleBarTheme.Light,
            "dark" => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    public void ReapplyAccent() => Theme.Reapply(Root);

    public FrameworkElement RootElement => Root;

    public void DrawGridOverlay()
    {
        if (GridOverlay.Enabled) GridOverlay.Draw(GridCanvas, Root);
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var transition = new SuppressNavigationTransitionInfo();
        if (args.SelectedItem is NavigationViewItem { Tag: string pane } && SettingsSections.FromId(pane) is { } section)
        {
            Title = $"Settings - {section.Title} - TokenWidget";
            if (ContentFrame.Content?.GetType() != section.Page) ContentFrame.Navigate(section.Page, null, transition);
            return;
        }
        if (args.SelectedItem is NavigationViewItem { Tag: string id } && SidebarPages.FromId(id) is { } page)
        {
            Model.Page = page;
            Title = $"{page.Title()} - TokenWidget";
            var type = page switch
            {
                SidebarPage.Activity => typeof(ActivityPage),
                _ => typeof(UsagePage),
            };
            if (ContentFrame.Content?.GetType() != type) ContentFrame.Navigate(type, null, transition);
        }
    }

    private void OnPaneToggleRequested(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;
}
