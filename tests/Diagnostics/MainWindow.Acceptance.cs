using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Text.Json;
using Upracadabra.Core.Refresh;

namespace Upracadabra.App;

public partial class MainWindow
{
    private async Task RunInstalledAcceptanceAsync()
    {
        try
        {
            Title = $"Upracadabra! {InstalledUpdateAcceptance.CurrentVersion} - installed acceptance";
            if (acceptance!.Restarted)
            {
                acceptance.VerifyRestart();
                await viewModel.InitializeAsync(); viewModel.UpdatesOnly = true;
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveScreenshot(Path.Combine(acceptance.Directory, "final-product.png"));
                var aboutTask=ShowAboutAsync();var about=hostedAbout!; await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                SaveWindowScreenshot(this, Path.Combine(acceptance.Directory, "about-installed-final-version.png")); CompleteModal(false);await aboutTask;
                viewModel.UpdatesOnly = false;
                await RunIsolatedPresentationAcceptanceAsync(acceptance.Directory);
                acceptance.Write("presentation-complete.json", new { Passed = true, ActualInstalledProduct = true, Version = InstalledUpdateAcceptance.CurrentVersion,
                    ActualMonitorDpi = VisualTreeHelper.GetDpi(this).DpiScaleX, HighContrast = "App resource preview; Windows setting unchanged", Scales = "144/192 DPI raster renders; monitor DPI unchanged", NoGlobalSettingsChanged = true });
            }
            else
            {
                if (await new SnapshotCache(App.LocalDataDirectory()).LoadAsync(CancellationToken.None) is { } saved) viewModel.SetSnapshot(saved);
                AboutButton.RaiseEvent(new(Button.ClickEvent));
            }
        }
        catch (Exception error) { acceptance!.Write("main-error.json", new { Passed = false, Error = error.ToString() }); }
        finally { Close(); }
    }

    private async Task RunIsolatedPresentationAcceptanceAsync(string directory)
    {
        await RunIconAcceptanceAsync(directory);
        Activate(); SearchBox.Focus();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var order = new List<string>();
        var visited = new HashSet<object>();
        SearchBox.MoveFocus(new(FocusNavigationDirection.Previous));
        if (Keyboard.FocusedElement is { } previous) { visited.Add(previous); order.Add("Reverse Tab: " + previous.GetType().Name); }
        UpdatesToggle.Focus();
        for (var i = 0; i < 80; i++)
        {
            if (Keyboard.FocusedElement is not DependencyObject focused) break;
            order.Add(focused is FrameworkElement element && element.Name.Length > 0 ? element.Name : focused.GetType().Name);
            visited.Add(focused);
            if (visited.Contains(UpdatesToggle) && visited.Contains(RefreshButton) && visited.Contains(AboutButton) && focused is DataGridCell) break;
            var request=new TraversalRequest(FocusNavigationDirection.Next);
            var moved=focused switch{UIElement ui=>ui.MoveFocus(request),ContentElement content=>content.MoveFocus(request),_=>false};
            if(!moved)break;
            if (ReferenceEquals(Keyboard.FocusedElement, UpdatesToggle)) break;
        }
        File.WriteAllText(Path.Combine(directory,"keyboard-traversal-observed.json"),JsonSerializer.Serialize(new{TabOrder=order,Search=visited.Contains(SearchBox),Updates=visited.Contains(UpdatesToggle),Refresh=visited.Contains(RefreshButton),About=visited.Contains(AboutButton)},new JsonSerializerOptions{WriteIndented=true}));
        if (!visited.Contains(SearchBox) || !visited.Contains(UpdatesToggle) || !visited.Contains(RefreshButton) || !visited.Contains(AboutButton)) throw new InvalidOperationException("Required actions are not reachable through keyboard focus traversal.");
        var originalToggle = UpdatesToggle.IsChecked; viewModel.UpdatesOnly=false;
        var source = PresentationSource.FromVisual(this)!;
        if (!AccessKeyManager.IsKeyRegistered(source, "U")) throw new InvalidOperationException("Updates access key missing.");
        AccessKeyManager.ProcessKey(source, "U", false);
        if (UpdatesToggle.IsChecked != true) throw new InvalidOperationException("Updates access key did not activate.");
        UpdatesToggle.IsChecked = originalToggle; RefreshButton.Focus();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SaveScreenshot(Path.Combine(directory, "keyboard-focus.png"));
        RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F5) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (!viewModel.IsRefreshing || !RefreshButton.IsEnabled || refreshRotation is null) throw new InvalidOperationException("F5 keyboard route failed.");
        RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        for (var i = 0; i < 500 && viewModel.IsRefreshing; i++) await Task.Delay(10);
        if (viewModel.IsRefreshing || !viewModel.RefreshMessage.Contains("cancelled")) throw new InvalidOperationException("Escape keyboard cancellation failed.");
        File.WriteAllText(Path.Combine(directory, "keyboard.json"), JsonSerializer.Serialize(new { Passed = true, ActualInstalledProduct = acceptance is not null,
            Method = "Native WPF focus traversal, access-key processing and routed keyboard events; no global key injection", TabOrder = order,
            UpdatesAccessKey = true, F5Refresh = true, EscapeCancel = true, VisibleFocusCaptured = true, ScreenReaderSession = "Manual review required" }, new JsonSerializerOptions { WriteIndented = true }));
        var app = (App)Application.Current;
        var originalPause = magicPaused;
        try
        {
            if(AllowsMotion && magicPaused)OnPauseMagic(this,new());
            app.HighContrastPreview = true; app.ApplyAccessibilityColors(); UpdateSummary();
            NativeWindowIdentity.ApplyCaption(this);
            ApplicationsGrid.SelectedIndex=0;ApplicationsGrid.ScrollIntoView(ApplicationsGrid.SelectedItem);ApplicationsGrid.Focus();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SaveScreenshot(Path.Combine(directory, "high-contrast-preview.png"));
            if(ApplicationsGrid.ItemContainerGenerator.ContainerFromIndex(0) is not DataGridRow selected || selected.Template.FindName("SelectionOutline",selected) is not System.Windows.Controls.Border {BorderThickness.Left:1})
                throw new InvalidOperationException("High-contrast selection lacks a persistent row outline.");
            SaveScreenshot(Path.Combine(directory,"high-contrast-selected-grid-focus.png"));RefreshButton.Focus();
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SaveScreenshot(Path.Combine(directory,"high-contrast-selected-focus-outside.png"));
            if (AmbientMotionRunning) throw new InvalidOperationException("High contrast must remove decorative animation clocks.");
            if (((SolidColorBrush)app.Resources["Surface"]).Color != SystemColors.WindowColor || ((SolidColorBrush)app.Resources["Ink"]).Color != SystemColors.WindowTextColor || refreshRotation is not null)
                throw new InvalidOperationException("Isolated high-contrast resource or reduced-motion behavior failed.");
        }
        finally { app.HighContrastPreview = false; app.ApplyAccessibilityColors(); UpdateSummary(); NativeWindowIdentity.ApplyCaption(this); }
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        WindowState=WindowState.Minimized; if(AmbientMotionRunning)throw new InvalidOperationException("Minimized window retained decorative animation clocks."); WindowState=WindowState.Normal;
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if(AllowsMotion && !AmbientMotionRunning)throw new InvalidOperationException("The header did not resume after restore.");
        if(!magicPaused)OnPauseMagic(this,new());
        if(AmbientMotionRunning)throw new InvalidOperationException("Pause retained animation clocks.");
        File.WriteAllText(Path.Combine(directory,"motion.json"),JsonSerializer.Serialize(new{Passed=true,MinimizedStopsClocks=true,HighContrastStopsClocks=true,UserPauseStopsClocks=true,Motion="WPF rendering",AutomaticLoop=true,BoundedNativeTransforms=true,NoGlobalSettingsChanged=true}));
        SaveWindowScreenshot(this, Path.Combine(directory, "render-150-percent.png"), 1.5);
        SaveWindowScreenshot(this, Path.Combine(directory, "render-200-percent.png"), 2);
        var samples=new List<object>();
        async Task SampleCpu(string state)
        {
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            var cpu=process.TotalProcessorTime;var timer=System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(6)); process.Refresh();
            samples.Add(new{State=state,WallMilliseconds=timer.Elapsed.TotalMilliseconds,ProcessCpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds,OneCorePercent=(process.TotalProcessorTime-cpu).TotalMilliseconds/timer.Elapsed.TotalMilliseconds*100,AnimationClocksPresent=AmbientMotionRunning});
        }
        if(AllowsMotion)OnPauseMagic(this,new());
        await SampleCpu(AllowsMotion ? "visible with header animation" : "visible with reduced motion");
        if(!magicPaused)OnPauseMagic(this,new());
        await SampleCpu("user paused");
        if(AllowsMotion)OnPauseMagic(this,new());
        WindowState=WindowState.Minimized;await SampleCpu("minimized");WindowState=WindowState.Normal;
        if(magicPaused!=originalPause)OnPauseMagic(this,new());
        File.WriteAllText(Path.Combine(directory,"idle-cpu.json"),JsonSerializer.Serialize(new{Samples=samples,Scope="Observed whole-process CPU over three six-second windows; no GPU measurement or zero-cost guarantee",NoGlobalSettingsChanged=true},new JsonSerializerOptions{WriteIndented=true}));
    }
}
