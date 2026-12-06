using Henkan.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace Henkan.App.Views;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        this.InitializeComponent();
    }

    public AboutViewModel ViewModel { get; } = new();
}
