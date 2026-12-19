using Henkan.App.Views;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Henkan.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["queue"] = typeof(QueuePage),
        ["conversions"] = typeof(ConversionsPage),
        ["about"] = typeof(AboutPage),
        ["settings"] = typeof(SettingsPage),
    };

    public MainWindow()
    {
        this.InitializeComponent();

        this.ExtendsContentIntoTitleBar = true;
        this.SetTitleBar(this.AppTitleBar);
        this.AppWindow.SetIcon("Assets/Henkan.ico");
        this.PlaceOnScreen();

        if (this.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 560;
            presenter.PreferredMinimumHeight = 480;
        }

        this.Navigation.SelectedItem = this.Navigation.MenuItems[0];
    }

    /// <summary>
    /// Opens at 1100 by 760 at the display's scale, made smaller to fit a small
    /// screen, and centred on it rather than hanging off its edge.
    /// </summary>
    private void PlaceOnScreen()
    {
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
        RectInt32 work = DisplayArea.GetFromWindowId(this.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;

        int width = Math.Min((int)(1100 * scale), work.Width);
        int height = Math.Min((int)(760 * scale), work.Height);

        this.AppWindow.MoveAndResize(new RectInt32(
            work.X + ((work.Width - width) / 2),
            work.Y + ((work.Height - height) / 2),
            width,
            height));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    public void BringToFront()
    {
        if (this.AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        this.Activate();
    }

    public void NavigateTo(string tag)
    {
        foreach (object item in this.Navigation.MenuItems.Concat(this.Navigation.FooterMenuItems))
        {
            if (item is NavigationViewItem entry && entry.Tag is string entryTag && entryTag.Equals(tag, StringComparison.OrdinalIgnoreCase))
            {
                this.Navigation.SelectedItem = entry;
                return;
            }
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || item.Tag is not string tag || !Pages.TryGetValue(tag, out Type? page))
        {
            return;
        }

        Type? current = this.ContentFrame.Content?.GetType();

        if (current == page)
        {
            return;
        }

        // The new page slides in from the side it sits on in the menu, as in Windows Settings.
        int from = current is null ? -1 : Pages.Values.ToList().IndexOf(current);
        int to = Pages.Values.ToList().IndexOf(page);
        this.ContentFrame.Navigate(page, null, Controls.Motion.PageTransition(from, to));
    }
}
