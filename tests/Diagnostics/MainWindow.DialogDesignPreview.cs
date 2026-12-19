using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Upracadabra.App;
public partial class MainWindow
{
    // Explicit design-only startup mode: static WPF proposals, no action handlers or backend.
    private async Task RunDialogDesignPreviewAsync()
    {
        var directory=smokeDirectory!;Directory.CreateDirectory(directory);
        try
        {
            var template=MockupRows().First(x=>x.Status==Upracadabra.Core.Catalog.AppStatus.UpdateAvailable);
            var names=new[]{"Adobe Acrobat Reader","CanvasCraft","Firefox","IrfanView","Notepad++","Telegram Desktop","Visual Studio Code","7-Zip","Blender","Discord","GIMP","KeePassXC","LibreOffice","Microsoft PowerToys","OBS Studio","Obsidian","Paint.NET","Spotify","VLC media player","WinRAR"};
            var rows=names.Select((name,i)=>template with{Installed=template.Installed with{Identity=$"preview-{i}",Name=name,Publisher="Illustrative publisher",InstalledVersion="1.0",ProductCode=$"preview-code-{i}"},Catalog=template.Catalog with{Latest=template.Catalog.Latest! with{Version="2.0",PackageId=$"Preview.App{i}",InstallerUri=null},ProductPage=null,OfficialPageActions=[]}}).ToArray();
            viewModel.SetSnapshot(new(rows,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));viewModel.AllApps=true;
            await Task.Delay(900);StopHeaderMagic();
            ParentSurface.IsEnabled=false;ModalLayer.Visibility=Visibility.Visible;
            BindingOperations.ClearBinding(ModalCard,HeightProperty);ModalCard.Height=double.NaN;ModalCard.MaxHeight=ActualHeight-70;
            var marker=new Border{Background=(Brush)FindResource("Surface"),BorderBrush=(Brush)FindResource("Gold"),BorderThickness=new(1),CornerRadius=new(4),Padding=new(10,5,10,5),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,12)};
            marker.Child=DialogPreviewText("DESIGN PREVIEW · SIMULATED DATA · NO UPDATES",10,true);Panel.SetZIndex(marker,200);((Grid)Content).Children.Add(marker);
            var version=typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]??"Unknown";
            var captures=new List<object>();
            foreach(var state in new[]{"about","confirmation","in-progress","partial-completion","migration-choice"})
            {
                ModalCard.Width=state=="about"?440:480;ModalPresenter.Content=CreateDialogProposal(state,version);
                await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);UpdateLayout();
                await Task.Delay(70);
                var file=$"Upracadabra-{state}-concept-r2.png";SaveWindowScreenshot(this,Path.Combine(directory,file));
                var texts=DialogPreviewChildren((DependencyObject)ModalPresenter.Content).OfType<TextBlock>().Where(x=>x.IsVisible&&!string.IsNullOrWhiteSpace(x.Text)).Select(x=>x.Text).ToArray();
                if(texts.Any(x=>x.Contains("WinGet",StringComparison.OrdinalIgnoreCase)||x.Contains("HRESULT",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Provider jargon entered normal proposed dialog copy.");
                if(ModalCard.ActualHeight>ModalCard.MaxHeight+.1)throw new InvalidOperationException("Proposed card exceeds the available parent.");
                captures.Add(new{State=state,File=file,WidthDip=ModalCard.ActualWidth,HeightDip=ModalCard.ActualHeight,ContentHeightDip=ModalPresenter.ActualHeight,Text=texts,Simulated=true,ParentDimmed=true,ActionHandlers=false});
            }
            File.WriteAllText(Path.Combine(directory,"dialog-preview-manifest.json"),JsonSerializer.Serialize(new{Passed=true,VersionMetadata=version,ParentWidthDip=ActualWidth,ParentHeightDip=ActualHeight,Captures=captures,Composition="Isolated fake inventory/controller; static proposed WPF components. No production inventory, network, installer, Apply or links.",ProgressLayout="Proposed compact modal; current product uses inline banner. Owner approved the layout; generic metadata-driven compatibility now uses the shared presenter."},new JsonSerializerOptions{WriteIndented=true}));
            ((App)Application.Current).Shutdown(0);
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"dialog-preview-manifest.json"),JsonSerializer.Serialize(new{Passed=false,Error=error.ToString()},new JsonSerializerOptions{WriteIndented=true}));((App)Application.Current).Shutdown(1);}
    }
    private static IEnumerable<DependencyObject> DialogPreviewChildren(DependencyObject root)
    {yield return root;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in DialogPreviewChildren(VisualTreeHelper.GetChild(root,i)))yield return child;}
    private static TextBlock DialogPreviewText(string text,double size=14,bool muted=false,double top=0)
    {var result=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new(0,top,0,0)};result.SetResourceReference(TextBlock.ForegroundProperty,muted?"Muted":"Ink");return result;}
    private static Button DialogPreviewButton(string text,bool primary=false)
    {var button=new Button{Content=text,FontSize=13,MinHeight=34,Height=34,Padding=new(14,5,14,5),MinWidth=72};if(primary){button.SetResourceReference(ForegroundProperty,"Gold");button.SetResourceReference(BorderBrushProperty,"Gold");}return button;}
    private static StackPanel DialogPreviewActions(params string[] labels)
    {var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,20,0,0)};foreach(var label in labels){var button=DialogPreviewButton(label,label is "Yes" or "Close");button.Margin=new(8,0,0,0);row.Children.Add(button);}return row;}
    private static FrameworkElement CreateDialogProposal(string state,string version)
    {
        if(state=="migration-choice")return ModalContent.Compatibility(CompatibilityPreviewFixtures.Decision());
        var panel=new StackPanel();
        var title=state switch{"about"=>"About","confirmation"=>"Update all 20 apps?","in-progress"=>"Updating your apps","partial-completion"=>"Updates finished",_=>"Review options"};
        var heading=DialogPreviewText(title,22);heading.FontWeight=FontWeights.SemiBold;heading.Margin=new(0,0,0,16);panel.Children.Add(heading);
        if(state=="about")
        {
            var metadata=new DockPanel();var versionText=DialogPreviewText($"Version {version}",13,true);versionText.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(versionText,Dock.Right);metadata.Children.Add(versionText);
            var author=DialogPreviewButton("JRFworks");author.Foreground=(Brush)Application.Current.FindResource("Gold");author.Background=Brushes.Transparent;author.BorderBrush=Brushes.Transparent;author.Padding=new(0);author.MinWidth=0;author.HorizontalAlignment=HorizontalAlignment.Left;var authorText=DialogPreviewText("JRFworks",14);authorText.SetResourceReference(TextBlock.ForegroundProperty,"Gold");authorText.TextDecorations=TextDecorations.Underline;author.Content=authorText;metadata.Children.Add(author);panel.Children.Add(metadata);
            var updateHeading=DialogPreviewText("Updates",13,false,18);updateHeading.FontWeight=FontWeights.SemiBold;panel.Children.Add(updateHeading);
            panel.Children.Add(DialogPreviewText("Ready to check for updates.",14,true,4));
            panel.Children.Add(DialogPreviewActions("Check for updates","Close"));
        }
        else if(state=="confirmation")
        {
            panel.Children.Add(DialogPreviewText("Apps update one at a time. You’ll see the results when they’re done."));
            panel.Children.Add(DialogPreviewText("Save your work. Installers may ask for permission or a restart.",13,true,14));
            panel.Children.Add(DialogPreviewActions("No","Yes"));
        }
        else if(state=="in-progress")
        {
            panel.Children.Add(DialogPreviewText("4 of 20 · Notepad++",16));panel.Children.Add(DialogPreviewText("Installing…",14,true,8));
            var bar=new ProgressBar{Minimum=0,Maximum=100,Value=72,Height=5,IsIndeterminate=false,Margin=new(0,16,0,0)};bar.SetResourceReference(ForegroundProperty,"Gold");bar.SetResourceReference(BackgroundProperty,"Surface");bar.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"ProgressBar\"><Grid><Border Name=\"PART_Track\" Background=\"{TemplateBinding Background}\" CornerRadius=\"2\"/><Border Name=\"PART_Indicator\" HorizontalAlignment=\"Left\" Background=\"{TemplateBinding Foreground}\" CornerRadius=\"2\"/></Grid></ControlTemplate>");panel.Children.Add(bar);
            panel.Children.Add(DialogPreviewText("72%",12,true,6));panel.Children.Add(DialogPreviewText("You can stop after this app finishes.",13,true,12));panel.Children.Add(DialogPreviewActions("Stop after this app"));
        }
        else if(state=="partial-completion")
        {
            var summary=DialogPreviewText("17 of 20 apps updated.",16);summary.SetResourceReference(TextBlock.ForegroundProperty,"Good");panel.Children.Add(summary);panel.Children.Add(DialogPreviewText("3 need your attention.",13,true,6));
            AddDialogPreviewResult(panel,"CanvasCraft","Needs a choice before upgrading.","Review options");
            AddDialogPreviewResult(panel,"IrfanView","The update couldn’t finish.","Check again");
            AddDialogPreviewResult(panel,"Telegram Desktop","The installed version couldn’t be verified.","Check again");
            var details=new Expander{Header="Details",FontSize=12,Margin=new(0,16,0,0),IsExpanded=false};details.Content=DialogPreviewText("Per-app results, source evidence and diagnostics are available here.",12,true);panel.Children.Add(details);
            panel.Children.Add(DialogPreviewActions("Close"));
        }
        return panel;
    }
    private static void AddDialogPreviewResult(StackPanel panel,string app,string reason,string action)
    {
        var row=new DockPanel{Margin=new(0,14,0,0)};var button=DialogPreviewButton(action);button.Foreground=(Brush)Application.Current.FindResource("Gold");button.Background=Brushes.Transparent;button.BorderBrush=Brushes.Transparent;button.FontSize=12;button.Padding=new(6,3,6,3);var actionText=DialogPreviewText(action,12);actionText.SetResourceReference(TextBlock.ForegroundProperty,"Gold");actionText.TextDecorations=TextDecorations.Underline;button.Content=actionText;DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
        var text=new StackPanel();var appText=DialogPreviewText(app,14);appText.FontWeight=FontWeights.SemiBold;text.Children.Add(appText);text.Children.Add(DialogPreviewText(reason,12,true,3));row.Children.Add(text);panel.Children.Add(row);
    }
}