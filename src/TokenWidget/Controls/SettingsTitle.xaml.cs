using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Controls;

public sealed partial class SettingsTitle : UserControl
{
    public SettingsTitle() => InitializeComponent();

    public static readonly DependencyProperty SectionProperty =
        DependencyProperty.Register(nameof(Section), typeof(string), typeof(SettingsTitle), new PropertyMetadata(""));

    /// The pane's name after "Settings ›".
    public string Section
    {
        get => (string)GetValue(SectionProperty);
        set => SetValue(SectionProperty, value);
    }
}
