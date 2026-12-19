using Henkan.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Henkan.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        this.InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; } = new();

    public static bool Not(bool value) => !value;

    public static Visibility Shown(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A setting that applies at all and is not fixed by a policy.</summary>
    public static bool Editable(bool applies, bool locked) => applies && !locked;

    /// <summary>A check for what works, a warning for what does not.</summary>
    public static Style StateIconStyle(bool works) =>
        (Style)Application.Current.Resources[works ? "AvailableIconStyle" : "WarningIconStyle"];
}
