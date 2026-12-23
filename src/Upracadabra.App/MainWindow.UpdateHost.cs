using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Upracadabra.App;

public partial class MainWindow
{
    private void OnDismissReview(object sender, RoutedEventArgs e)
    {
        if (currentModal is { IsInstallReview: true } && ReferenceEquals(currentModal, FlowPresenter.Content))
            CompleteModal(false);
    }

    // Move the *same* control between the side panel and the small-window
    // dialog. Rebuilding a review would lose the terms and approval state.
    private void PositionUpdateHost()
    {
        if (headerClosing) return;
        Control? content = currentModal;
        if (content is null && activeUpdateProgress is { Hidden: false } monitor) content = monitor;
        if (content is null) return;
        var dock = CanDock && content is ModalContent { IsUpdatePanel: true } or UpdateProgressContent;
        var destination = dock ? FlowPresenter : ModalPresenter;
        FlowTitle.Visibility = dock && content is ModalContent { IsInstallReview: true } && Desk.ActualHeight >= 500
            ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(destination.Content, content)) return;
        var focus = content.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
        FlowPresenter.Content = null;
        ModalPresenter.Content = null;

        if (content is ModalContent { IsUpdatePanel: true } page)
        {
            AppUpdateBanner.Visibility = Visibility.Collapsed;
            page.UsePanelLayout(dock);
        }
        if (content is UpdateProgressContent progress) progress.UsePanelLayout(dock);
        ParentSurface.IsEnabled = dock;
        // A prepared approval freezes the set of rows. Progress still lets the
        // user scroll the underlying list, and Hide restores normal browsing.
        var reviewing = dock && content is ModalContent;
        ApplicationsGrid.IsEnabled = Toolbar.IsEnabled = ViewTabs.IsEnabled = HeaderTools.IsEnabled =
            BatchBar.IsEnabled = ColumnTitles.IsEnabled = DetailsStrip.IsEnabled = !reviewing;
        BrowsePanel.Visibility = dock ? Visibility.Collapsed : Visibility.Visible;
        DockFlow.Visibility = dock ? Visibility.Visible : Visibility.Collapsed;
        ModalLayer.Visibility = dock ? Visibility.Collapsed : Visibility.Visible;
        SetInspectorWidth(dock || Wide && !panelClosed && viewModel.GridRows.Count > 0);
        Inspector.VerticalAlignment = dock && content is UpdateProgressContent ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        destination.Content = content;
        if (focus is not null) Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(destination.Content, content)) Keyboard.Focus(focus);
        });
    }

    private void DetachUpdateHost(Control content)
    {
        if (ReferenceEquals(FlowPresenter.Content, content))
        {
            FlowPresenter.Content = null;
            DockFlow.Visibility = Visibility.Collapsed;
            Inspector.VerticalAlignment = VerticalAlignment.Top;
            ApplicationsGrid.IsEnabled = Toolbar.IsEnabled = ViewTabs.IsEnabled = HeaderTools.IsEnabled =
                BatchBar.IsEnabled = ColumnTitles.IsEnabled = DetailsStrip.IsEnabled = true;
            BrowsePanel.Visibility = Visibility.Visible;
            UpdateDetailsVisibility();
        }
        else if (ReferenceEquals(ModalPresenter.Content, content))
        {
            ModalPresenter.Content = null;
            ModalLayer.Visibility = Visibility.Collapsed;
            ParentSurface.IsEnabled = true;
            UpdateDetailsVisibility();
        }
    }
}
