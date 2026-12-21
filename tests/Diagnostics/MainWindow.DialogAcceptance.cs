using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

// Run only in the injected, offline handoff fixture. Exercise the window's real
// controls with synthetic inventory and no mouse, keyboard or clipboard access.
public partial class MainWindow
{
    private async Task VerifyInformationPagesAsync(string directory, Action<bool, string> check)
    {
        async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        static void Click(UIElement target) => target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Press(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = MouseLeftButtonDownEvent });
        void Escape() => OnKeyDown(this, new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0,
            Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        async Task CheckPage(string title)
        {
            await Idle();
            var panel = currentModal;
            check(panel?.Heading == title && panel.DismissOnBackdrop && !ParentSurface.IsEnabled &&
                panel.ConfirmButton.Visibility == Visibility.Collapsed && panel.CancelButton.Content.ToString() == "Close",
                title + " has one Close and a disabled parent");
            var close = panel!.CancelButton;
            var center = close.TranslatePoint(new Point(close.ActualWidth / 2, 0), ModalCard);
            check(Math.Abs(center.X - ModalCard.ActualWidth / 2) <= 1 && close.IsVisible && close.IsDefault &&
                close.Background == FindResource("Gold"), title + " has a centered primary Close");
            Press(ModalCard);
            check(currentModal == panel && modalCompletion?.Task.IsCompleted == false, title + " ignores inside presses");
        }

        Click(ScanDetailsButton);
        await CheckPage("Scan details");
        Press(ModalLayer);
        await Idle();
        check(!ModalActive && ParentSurface.IsEnabled, "Scan details closes on backdrop without a second action");

        Click(SettingsButton);
        await CheckPage("Settings");
        Escape();
        await Idle();
        check(!ModalActive && ParentSurface.IsEnabled, "Settings closes on Escape");

        var app = MockupRows().First() with { IsStale = false, FollowUp = PreviousUpdate.Restart };
        var details = ModalContent.AppDetails(app, DateTimeOffset.UtcNow);
        var detailsTask = ShowModalAsync(details);
        await CheckPage(details.Heading);
        Press(ModalLayer);
        check(!await detailsTask.WaitAsync(TimeSpan.FromSeconds(3)), "App details backdrop cannot accept an action");

        var about = ShowAboutAsync();
        await CheckPage("About Upracadabra!");
        foreach (var title in new[] { "License", "Third-party notices", "Privacy" })
        {
            var link = title switch
            {
                "License" => hostedAbout!.LicenseLink,
                "Privacy" => hostedAbout!.PrivacyLink,
                _ => hostedAbout!.ThirdPartyLink
            };
            link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            await CheckPage(title);
            if (title == "Privacy")
                SaveWindowScreenshot(this, Path.Combine(directory, "privacy.png"));
            if (title == "License") Click(currentModal!.CancelButton);
            else if (title == "Privacy") Press(ModalLayer);
            else Escape();
            await CheckPage("About Upracadabra!");
        }
        Press(ModalLayer);
        check(!await about.WaitAsync(TimeSpan.FromSeconds(3)) && ParentSurface.IsEnabled, "About backdrop returns to apps");
    }

    private static bool HasRenderedIcon(DependencyObject root, AppRow row)
    {
        if (root is AppBadge badge && ReferenceEquals(badge.DataContext, row) &&
            VisualTreeHelper.GetDrawing(badge)?.Children.OfType<ImageDrawing>().Any() == true) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (HasRenderedIcon(VisualTreeHelper.GetChild(root, i), row)) return true;
        return false;
    }
}
