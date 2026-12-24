using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Store;

namespace Upracadabra.App;

// Content only: the parent owns presentation, focus and dismissal.
internal sealed partial class ModalContent : UserControl
{
    internal static Action<string> WriteClipboard=Clipboard.SetText; // Native fixture can verify copy without touching the system clipboard.
    internal readonly StackPanel Body = new();
    internal readonly StackPanel Actions = new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,16,0,0)};
    internal readonly Button ConfirmButton;
    internal readonly Button CancelButton;
    internal readonly Dictionary<string, CheckBox> Acceptances = [];
    internal IReadOnlyDictionary<string,string> Consent { get; private set; } = new Dictionary<string,string>();
    private readonly Dictionary<string,DisplayedEffectsConsent> displayedEffects = [];
    internal IReadOnlyDictionary<string,DisplayedEffectsConsent> EffectsConsents => new System.Collections.ObjectModel.ReadOnlyDictionary<string,DisplayedEffectsConsent>(new Dictionary<string,DisplayedEffectsConsent>(displayedEffects));
    private void AddEffects(string key,AppUpdateReview review)
    {
        if(review.MaterialEffects is not {} effects)return;
        Add(effects.Summary,14,false,12);
        displayedEffects.Add(key,new(review,MaterialEffectsPolicy.Digest(review)));
    }
    internal event Action<bool>? DismissRequested;
    private readonly TextBlock title;
    private readonly ScrollViewer scroll;
    private readonly TextBlock reminder = new()
    {
        Text="Save your work first.\nWindows may ask for permission or a restart.", FontSize=13, TextWrapping=TextWrapping.Wrap,
        VerticalAlignment=VerticalAlignment.Center, Margin=new(0,16,18,0), Visibility=Visibility.Collapsed
    };
    private bool batch;
    private readonly DockPanel footer = new();
    internal bool DismissOnBackdrop { get; private set; }
    internal bool IsUpdatePanel { get; private set; }
    private string? separate;
    private int otherUpdates;
    private string? reviewTitle;
    private TextBlock? planSummary, separateNote;
    internal bool IsInstallReview => reviewTitle is not null;
    internal string Heading => title.Text;
    public double PreferredHeight { get; set; }=double.NaN;
    public double PreferredWidth { get; set; }=480;
    internal ModalContent(string heading, string yes = "Yes", string no = "No", bool confirmation = true,bool showHeading = true)
    {
        SetResourceReference(ForegroundProperty,"Ink"); FontSize=14;
        var layout=new Grid(); layout.RowDefinitions.Add(new(){Height=GridLength.Auto});layout.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});layout.RowDefinitions.Add(new(){Height=GridLength.Auto});Content=layout;
        title=new TextBlock{Text=heading,FontSize=22,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,14)};
        AutomationProperties.SetName(this,heading);title.Visibility=showHeading?Visibility.Visible:Visibility.Collapsed;layout.Children.Add(title);
        scroll=new ScrollViewer{Content=Body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(scroll,1);layout.Children.Add(scroll);
        Grid.SetRow(footer,2);layout.Children.Add(footer);
        var actions=Actions;DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);
        reminder.SetResourceReference(TextBlock.ForegroundProperty,"Muted");footer.Children.Add(reminder);
        CancelButton=new(){Content=no,Margin=new(0,0,10,0),MinWidth=78,IsDefault=true};ConfirmButton=new(){Content=yes,MinWidth=78,Visibility=confirmation?Visibility.Visible:Visibility.Collapsed};
        ConfirmButton.SetResourceReference(ForegroundProperty,"Gold");ConfirmButton.SetResourceReference(BorderBrushProperty,"Gold");
        if (!confirmation) SetCloseOnly(true);
        actions.Children.Add(CancelButton);actions.Children.Add(ConfirmButton);
        CancelButton.Click+=(_,_)=>DismissRequested?.Invoke(false);ConfirmButton.Click+=(_,_)=>DismissRequested?.Invoke(true);
    }
    private bool panelLayout;
    internal void UsePanelLayout(bool docked)
    {
        panelLayout = docked;
        if (reviewTitle is not null)
        {
            title.Text = docked && batch && ConfirmButton.Visibility == Visibility.Visible
                ? ConfirmButton.Content + "?" : reviewTitle;
            AutomationProperties.SetName(this, title.Text);
        }
        if (planSummary is not null)
            planSummary.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        if (separateNote is not null)
            separateNote.Visibility = docked && planSummary is not null ? Visibility.Collapsed : Visibility.Visible;
        title.FontSize = docked ? 19 : 22;
        title.Margin = new(0, 0, 0, docked ? 10 : 14);
        DockPanel.SetDock(Actions, docked ? Dock.Bottom : Dock.Right);
        Actions.Margin = new(0, docked ? 10 : 16, 0, 0);
        reminder.Margin = docked ? new(0, 8, 0, 0) : new(0, 16, 18, 0);
        reminder.FontSize = docked ? 12 : 13;
        reminder.Padding = docked ? new(9, 6, 9, 6) : new(0);
        if (docked) reminder.SetResourceReference(TextBlock.BackgroundProperty, "HighlightRow");
        else reminder.ClearValue(TextBlock.BackgroundProperty);
        if (SourceButton is not null)
            SourceButton.Content = docked ? "Accept terms and check" : "Accept source terms and check";
        foreach (var button in Actions.Children.OfType<Button>())
        {
            button.MinHeight = docked ? 34 : 42;
            button.Padding = docked ? new(10, 5, 10, 5) : new(18, 10, 18, 10);
            button.FontSize = docked ? 13 : 14;
        }
    }

    // A passive page has one safe exit. An approval, scan or other decision
    // keeps its own secondary button and requires an explicit choice.
    internal void SetCloseOnly(bool closeOnly)
    {
        if (closeOnly == DismissOnBackdrop) return;
        DismissOnBackdrop = closeOnly;
        footer.HorizontalAlignment = closeOnly ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        CancelButton.Margin = closeOnly ? new(0) : new(0, 0, 10, 0);
        CancelButton.MinWidth = closeOnly ? 106 : 78;
        if (closeOnly)
        {
            CancelButton.Content = "Close";
            CancelButton.FontWeight = FontWeights.SemiBold;
            CancelButton.SetResourceReference(BackgroundProperty, "Gold");
            CancelButton.SetResourceReference(BorderBrushProperty, "Gold");
            CancelButton.SetResourceReference(ForegroundProperty, "OnAccent");
        }
        else
        {
            CancelButton.ClearValue(FontWeightProperty);
            CancelButton.ClearValue(BackgroundProperty);
            CancelButton.ClearValue(BorderBrushProperty);
            CancelButton.ClearValue(ForegroundProperty);
        }
    }

    internal void Add(string text,double size=14,bool muted=false,double top=0)
    {var block=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new(0,top,0,6)};block.SetResourceReference(TextBlock.ForegroundProperty,muted?"Muted":"Ink");Body.Children.Add(block);}
    internal event Action? SourceAcceptanceRequested;
    internal Button? SourceButton {get;private set;}
    private IReadOnlyList<BatchReviewItem> reviewedItems=[];
    private string reviewedQueue="";
    internal static ModalContent Update(AppUpdateReview review)
    {
        var content=new ModalContent("Review update");
        content.SetReviews([new(review.Row,review,null)],review.Fingerprint);return content;
    }
    internal static ModalContent OwnUpdate(AppRow row)
    {
        if (!RowPresentation.CanReviewOwnUpdate(row, DateTimeOffset.UtcNow)) throw new InvalidOperationException();
        return IndividualUpdate(UpdateAppCard.OwnUpdate(row));
    }
    internal static ModalContent PublisherSetup(AppRow row)
    {
        if (!RowPresentation.CanReviewPublisher(row, DateTimeOffset.UtcNow)) throw new InvalidOperationException();
        var content = IndividualUpdate(UpdateAppCard.PublisherSetup(row));
        content.Add("Windows may ask for administrator approval.", 13, true, 12);
        return content;
    }
    private static ModalContent IndividualUpdate(UpdateAppCard card)
    {
        var content = new ModalContent("Review update", "Update", "Cancel") { PreferredWidth = 540, IsUpdatePanel = true };
        content.Body.Children.Add(card);
        content.ConfirmButton.SetResourceReference(BackgroundProperty, "Gold");
        content.ConfirmButton.SetResourceReference(ForegroundProperty, "OnAccent");
        content.ConfirmButton.FontWeight = FontWeights.SemiBold;
        return content;
    }

    private static string ReviewName(AppRow row) => DesktopUpgrade.Applies(row.Catalog.Latest?.PackageId)
        ? RowPresentation.Title(row,DateTimeOffset.UtcNow) : row.Installed.Name;
    internal static ModalContent Batch(BatchUpdatePreparation preparation, IReadOnlyList<AppRow>? detected = null)
    {
        var content=new ModalContent("Review updates"){batch=true};
        if(detected is not null)
        {
            var included=preparation.Items.Select(i=>i.Key).ToHashSet(StringComparer.Ordinal);
            var others=detected.Where(row=>!included.Contains(Core.Inventory.InstalledInstanceKey.For(row.Installed))).ToArray();
            content.otherUpdates = others.Length;
            var now=DateTimeOffset.UtcNow;
            var names=others.Select(r=>RowPresentation.Title(r,now)+(RowPresentation.OpensStore(r,now)?" (Store)":"")).ToArray();
            if(names.Length>0)
                content.separate=names.Length<=2 && names.Sum(s=>s.Length)<=68
                    ? "Update separately   ·   "+string.Join(", ",names) : names.Length==1?"1 other update is separate.":$"{names.Length} other updates are separate.";
        }
        content.SetReviews(preparation.Items,preparation.Fingerprint);return content;
    }
    // Compatibility previews use the same renderer; these receipts never issue authority.
    internal static ModalContent UpdateIntent(AppRow row)=>Update(new(row,row.Installed.Publisher,[],[],false,DateTimeOffset.UtcNow));
    internal static ModalContent BatchIntent(IReadOnlyList<AppRow> rows)=>Batch(new(rows.Select(row=>new BatchReviewItem(row,null,"Preparing update information.")).ToArray(),DateTimeOffset.UtcNow));
    internal void SetReviews(IReadOnlyList<BatchReviewItem> items,string queue)
    {
        Body.Children.Clear();Acceptances.Clear();displayedEffects.Clear();Consent=new Dictionary<string,string>();
        if(SourceButton is not null)Actions.Children.Remove(SourceButton);SourceButton=null;
        reviewedItems=items;reviewedQueue=queue;
        planSummary = separateNote = null;
        IsUpdatePanel=true;PreferredWidth=606;PreferredHeight=double.NaN;
        scroll.ScrollToTop();
        var sources=items.Where(x=>x.Review?.SourceConsentRequired==true).ToArray();
        var count=items.Count(x=>x.Ready);
        var compactBlocked=sources.Length==0&&count>0;
        var blockedItems=items.Where(x=>!x.Ready).ToArray();
        reminder.Visibility=compactBlocked?Visibility.Visible:Visibility.Collapsed;
        title.Text=sources.Length>0?"Review source terms":count switch
        {
            0=>"No updates ready",1=>batch?"Review 1 update":"Review update",_=>$"Review {count} updates"
        };
        reviewTitle = title.Text;
        if (compactBlocked && count > 1)
        {
            var viaWinGet = items.Where(x => x.Ready).All(x => x.Row.Catalog.VendorTarget is null);
            var order = viaWinGet ? "WinGet installs these in order." : "Updates run in this order.";
            var other = otherUpdates switch
            {
                0 => "", 1 => " 1 other update stays separate.", _ => $" {otherUpdates} other updates stay separate."
            };
            planSummary = new TextBlock { Text = order + other, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                Margin = new(0, 0, 0, 12), Visibility = Visibility.Collapsed };
            planSummary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Body.Children.Add(planSummary);
        }
        AutomationProperties.SetName(this,Heading);
        ConfirmButton.Content=!batch?"Update":count==1?"Update 1 app":$"Update {count} apps";
        ConfirmButton.Visibility=compactBlocked?Visibility.Visible:Visibility.Collapsed;
        SetCloseOnly(count == 0 && sources.Length == 0);
        if (!DismissOnBackdrop) CancelButton.Content = "Cancel";
        ConfirmButton.SetResourceReference(BackgroundProperty,"Gold");
        ConfirmButton.SetResourceReference(ForegroundProperty,"OnAccent");
        ConfirmButton.FontWeight=FontWeights.SemiBold;
        if(!compactBlocked)
            foreach(var blocked in items.Where(x=>x.BlockedReason is not null||x.PreparationFailure is not null))AddBlockedReview(blocked);
        if(sources.Length>0)
        {
            Add("Accepting source terms connects to the source to read update information. It does not authorize installation.");
            foreach(var item in sources){Add(item.Row.Installed.Name,17,false,12);AddTerms(item.Key,item.Review!.SourceAgreements,UpdateChoices);}
            SourceButton=new Button{Content="Accept source terms and check",IsEnabled=false,Margin=new(0,0,10,0)};
            AutomationProperties.SetName(SourceButton,"Accept displayed source terms and read update information; no installation");
            Actions.Children.Insert(0,SourceButton);
            SourceButton.Click+=(_,_)=>{Consent=sources.ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint);SourceButton.IsEnabled=false;SourceAcceptanceRequested?.Invoke();};
        }
        else
        {
            var details=new List<string>();
            // Keep material disclosures visible ahead of long lists. Execution order stays unchanged.
            foreach(var item in items.OrderByDescending(x=>x.Review?.MaterialEffects is not null))
            {
                if(item.Review is not {} review||!item.Ready)
                {
                    if(compactBlocked)
                    {
                        var reason=item.PreparationFailure?.Message??item.BlockedReason??"Update information could not be verified. Close this review and try again.";
                        var diagnostic=item.PreparationFailure is {} failure?FailureDetails(failure):"";
                        if(diagnostic.Length>16384)diagnostic=diagnostic[..16384]+"...";
                        details.Add($"{item.Row.Installed.Name}: {reason} No installer will start."+(diagnostic.Length>0?"\n"+diagnostic:""));
                    }
                    else if(item.BlockedReason is null&&item.PreparationFailure is null)AddBlockedReview(item);
                    continue;
                }
                Body.Children.Add(new UpdateAppCard(review));
                AddEffects(item.Key,review);
                AddTerms(item.Key,review.SourceAgreements.Concat(review.PackageAgreements).ToArray(),UpdateChoices);
            }
            if(details.Count>0)
            {
                var name=blockedItems.Length==1?ReviewName(blockedItems[0].Row):null;
                var header=name is {Length:<=32}?$"{name} unavailable · See why":$"{blockedItems.Length} unavailable · See why";
                var expander=new Expander{Header=header,Margin=new(0,8,0,0),Content=new TextBlock{Text=string.Join("\n\n",details),TextWrapping=TextWrapping.Wrap,FontSize=12}};
                AutomationProperties.SetName(expander,blockedItems.Length>0?"Blocked update reasons and update details":"Update details");
                Body.Children.Add(expander);
            }
        }
        if(displayedEffects.Count>0)Add("Updating approves the effects shown.",13,false,8);
        if(compactBlocked&&separate is not null)
        {
            Add(separate,13,true,6);
            separateNote = (TextBlock)Body.Children[Body.Children.Count - 1];
        }
        if (panelLayout) UsePanelLayout(true);
        UpdateChoices();
        void UpdateChoices()
        {
            var legal=Acceptances.Values.All(x=>x.IsChecked==true);
            if(SourceButton is not null)SourceButton.IsEnabled=legal;
            ConfirmButton.IsEnabled=sources.Length==0&&legal&&items.Any(x=>x.Ready)
                && items.All(x=>x.Review is null || x.Ready);
        }
    }
    private void AddBlockedReview(BatchReviewItem item)
    {
        static string Bounded(string value,int maximum)=>value.Length<=maximum?value:value[..maximum]+"...";
        var reason=item.PreparationFailure?.Message??item.BlockedReason??"Update information could not be verified. Close this review and try again.";
        Add($"{item.Row.Installed.Name}: {Bounded(reason,1024)} No installer will start.",14,false,12);
        if(item.PreparationFailure is not null||reason.Length>1024)
        {
            var details=new Expander{Header="Details",Margin=new(0,8,0,0),Content=new TextBlock{Text=Bounded(item.PreparationFailure is {} failure?FailureDetails(failure):reason,16384),TextWrapping=TextWrapping.Wrap,FontSize=12}};
            AutomationProperties.SetName(details,$"Preparation details for {item.Row.Installed.Name}");Body.Children.Add(details);
        }
    }
    private void AddTerms(string key,IReadOnlyList<UpdateAgreement> terms,Action changed)
    {
        if(terms.Count==0)return;
        foreach(var term in terms){Add(term.Label,17,false,8);Add(term.Text);if(term.Url.Length>0)Add(term.Url,12,true);}
        var checkbox=new CheckBox{Content=new TextBlock{Text="I accept the displayed terms for this app.",TextWrapping=TextWrapping.Wrap},IsChecked=false,Margin=new(0,10,0,6)};
        Acceptances.Add(key,checkbox);Body.Children.Add(checkbox);AutomationProperties.SetName(checkbox,"Accept displayed legal terms");
        checkbox.Checked+=(_,_)=>changed();checkbox.Unchecked+=(_,_)=>changed();
    }
    internal IReadOnlyList<BatchLegalAcceptance> CaptureLegalAcceptances()=>reviewedItems.Where(x=>x.Ready&&Acceptances.TryGetValue(x.Key,out var control)&&control.IsChecked==true)
        .Select(x=>new BatchLegalAcceptance(reviewedQueue,x.Key,x.Review!.Fingerprint)).ToArray();
    internal void BlockPreparation()
    {Body.Children.Clear();displayedEffects.Clear();Acceptances.Clear();ConfirmButton.IsEnabled=false;if(SourceButton is not null)SourceButton.IsEnabled=false;Add("Update information could not be verified. No installer started. Close this review and try again.");}
    internal static ModalContent DesktopStoreReview(DesktopStoreTerms terms, Action<Uri> open)
    {
        if (!terms.Reviewable) throw new System.IO.InvalidDataException();
        var content = new ModalContent("Microsoft Store updates", "Continue", "Decline")
            { PreferredWidth = 462 };
        content.CancelButton.ToolTip = "Turn off Microsoft Store checks. You can enable them in Settings.";
        content.Add("To check app updates from the Microsoft Store, Windows may share your region, app names, IDs and versions with Microsoft.");
        if (!string.IsNullOrWhiteSpace(terms.Text)) content.Add(terms.Text, 13, false, 8);
        var url = new Uri(terms.Url!);
        var link = new Button { Content = new TextBlock { Text = "Microsoft Terms", TextWrapping = TextWrapping.Wrap, TextDecorations = TextDecorations.Underline },
            HorizontalAlignment = HorizontalAlignment.Left, ToolTip = terms.Url, Margin = new(0,6,0,0) };
        link.SetResourceReference(StyleProperty, "FlatLink");
        ((TextBlock)link.Content).SetResourceReference(TextBlock.ForegroundProperty, "Gold");
        AutomationProperties.SetName(link, "Read Microsoft Terms");
        link.Click += (_, _) => open(url);
        content.Body.Children.Add(link);
        const string label = "I accept the Microsoft Store terms.";
        var accept = new CheckBox { ToolTip = "Remember for this Windows user.", Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            FontSize = 14, IsChecked = false, Margin = new(0, 12, 0, 4) };
        accept.SetResourceReference(StyleProperty, "SettingChoice");
        AutomationProperties.SetName(accept, label);
        content.Body.Children.Add(accept);
        content.ConfirmButton.SetResourceReference(BackgroundProperty, "Gold");
        content.ConfirmButton.SetResourceReference(ForegroundProperty, "OnAccent");
        content.ConfirmButton.FontWeight = FontWeights.SemiBold;
        content.ConfirmButton.IsEnabled = false;
        accept.Checked += (_, _) => content.ConfirmButton.IsEnabled = true;
        accept.Unchecked += (_, _) => content.ConfirmButton.IsEnabled = false;
        accept.Indeterminate += (_, _) => content.ConfirmButton.IsEnabled = false;
        return content;
    }
    internal static ModalContent Legal(string heading,IReadOnlyList<UpdateAgreement> agreements)
    {
        var content=new ModalContent(heading,"Accept","Decline"){PreferredHeight=520};
        foreach(var term in agreements){content.Add(term.Label,17,false,8);content.Add(term.Text);if(term.Url.Length>0)content.Add(term.Url,12,true);}
        var acceptance=new CheckBox{Content=new TextBlock{Text="I accept the displayed terms.",TextWrapping=TextWrapping.Wrap},FontSize=14,Margin=new(0,14,0,0)};
        content.Acceptances.Add("terms",acceptance);content.Body.Children.Add(acceptance);content.ConfirmButton.IsEnabled=false;
        acceptance.Checked+=(_,_)=>content.ConfirmButton.IsEnabled=true;acceptance.Unchecked+=(_,_)=>content.ConfirmButton.IsEnabled=false;
        AutomationProperties.SetName(acceptance,"Accept displayed legal terms");return content;
    }
    internal static ModalContent Sources(BatchUpdatePreparation preparation)
    {
        var items=preparation.Items.Where(x=>x.Review?.SourceConsentRequired==true).ToArray();
        var content=Legal("Source terms",items.SelectMany(x=>x.Review!.SourceAgreements).Distinct().ToArray());
        content.ConfirmButton.Click+=(_,_)=>content.Consent=items.ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint);return content;
    }
    internal void AddHeadingCopy(string label, Func<string> text)
    {
        var copy = CopyButton(label, text);
        copy.Margin = new(0);
        title.Margin = new(0, 0, 38, 14);
        ((Grid)Content).Children.Add(copy);
    }

    internal static Button CopyButton(string label,Func<string> text)
    {
        var icon=new System.Windows.Shapes.Path{Width=15,Height=16,Stretch=Stretch.Uniform,StrokeThickness=1.5,Data=Geometry.Parse("M 7,4 V 1 H 18 V 15 H 15 M 2,5 H 13 V 20 H 2 Z")};icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Muted");
        var button=new Button{Content=icon,Width=26,Height=26,MinWidth=26,MinHeight=26,Padding=new(3),Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,ToolTip=label,Margin=new(4),VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Right};AutomationProperties.SetName(button,label);
        button.Click+=(_,e)=>{e.Handled=true;TryCopy(button,text);};return button;
    }
    internal static void TryCopy(Button button,Func<string> text)
    {
        if(!button.Dispatcher.CheckAccess())
        {
            try{button.Dispatcher.Invoke(()=>TryCopy(button,text));}catch(Exception error)when(error is System.Threading.Tasks.TaskCanceledException or InvalidOperationException){}
            return;
        }
        try{WriteClipboard(text());ShowCopyFeedback(button,"Copied");}
        catch(Exception error)when(error is System.Runtime.InteropServices.ExternalException or System.Threading.ThreadStateException or InvalidOperationException or ArgumentException)
        {ShowCopyFeedback(button,"Could not copy. Try again.");}
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button,CopyFeedback> copyFeedback=new();
    internal static bool IsCopyFeedbackOpen(Button button)=>copyFeedback.TryGetValue(button,out var feedback)&&feedback.Popup.IsOpen;
    private sealed class CopyFeedback
    {
        internal readonly System.Windows.Controls.Primitives.Popup Popup;
        internal readonly TextBlock Label=new();
        internal readonly System.Windows.Threading.DispatcherTimer Timer=new(){Interval=TimeSpan.FromSeconds(2)};
        internal CopyFeedback(Button button)
        {
            AutomationProperties.SetLiveSetting(Label,AutomationLiveSetting.Polite);Label.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            var border=new Border{Child=Label,Padding=new(10,7,10,7),BorderThickness=new(1),CornerRadius=new(4)};
            border.SetResourceReference(Border.BackgroundProperty,"Raised");border.SetResourceReference(Border.BorderBrushProperty,"Line");
            Popup=new(){Child=border,PlacementTarget=button,Placement=System.Windows.Controls.Primitives.PlacementMode.Top,StaysOpen=true,AllowsTransparency=true,Focusable=false};
            Timer.Tick+=(_,_)=>Close(button);button.Unloaded+=(_,_)=>Close(button);
        }
        internal void Close(Button button){Timer.Stop();try{Popup.IsOpen=false;}catch(InvalidOperationException){}AutomationProperties.SetItemStatus(button,"");}
    }
    internal static void ShowCopyFeedback(Button button,string message)
    {
#if UI_DIAGNOSTICS
        // WPF can move a popup from an offscreen test window onto the desktop.
        if (Window.GetWindow(button) is { Opacity: 0, ShowActivated: false }) return;
#endif
        // Keep ToolTip as data. Replacing it with a ToolTip while the automatic
        // hover popup binds that property would parent a popup inside a popup.
        try
        {
            var feedback=copyFeedback.GetValue(button,b=>new(b));feedback.Timer.Stop();feedback.Label.Text=message;
            AutomationProperties.SetItemStatus(button,message);feedback.Popup.IsOpen=true;feedback.Timer.Start();
            var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(feedback.Label);
            peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }
        catch(Exception error)when(error is InvalidOperationException or System.Runtime.InteropServices.ExternalException){}
    }
    private static Button OfficialPageButton(BatchItemOutcome outcome,Uri expected,Action<Uri> open,TimeProvider clock)
    {
        var link = LinkButton(expected.IdnHost + " ↗");
        link.ToolTip = expected.AbsoluteUri;
        AutomationProperties.SetName(link, $"Open {expected.IdnHost} in your browser for {outcome.Row.Installed.Name}");
        link.Click += (_,_) =>
        {
            var current = outcome.GetOfficialPage(clock.GetUtcNow());
            if (current?.AbsoluteUri == expected.AbsoluteUri) open(expected);
        };
        return link;
    }
    private static string OutcomeDetails(BatchItemOutcome outcome)
    {
        var failure=outcome.PreparationFailure??outcome.NativeResult?.PreparationFailure;
        var text=$"{outcome.Row.Installed.Name}\n{outcome.Message}";
        if (outcome.ConfirmedRow is { } confirmed && SelectedExecutionTarget.For(confirmed) is { } target)
        {
            text += $"\nConfirmed target: {target.Version}\nSource: {target.SourceId}";
            if (SelectedExecutionTarget.For(outcome.Row) is { } initial && initial.Version != target.Version)
                text += $"\nOriginal scan target: {initial.Version}";
        }
        if (outcome.Row.Catalog.DisplayLatest is { LocalSetupVerified: true } offer)
            text += $"\nScanned release: {offer.Version}\nInstaller: {RowDetailsFormatter.SetupName(outcome.Row)}";
        if(failure is not null)text+="\n"+FailureDetails(failure);
        if(outcome.NativeResult is { } native)
        {
            if (outcome.Disposition == BatchItemDisposition.RestartRequired)
                text += "\nVersion check: pending restart";
            else if (!string.IsNullOrWhiteSpace(native.Status)) text += $"\nStatus: {native.Status}";
            if (native.NativeStatus is { } status && (status != native.Status || outcome.Disposition == BatchItemDisposition.RestartRequired))
                text += $"\nNative status: {status}";
            if(native.HResult is { } code)text+=$"\nNative HRESULT: 0x{code:X8}";
            if(native.InstallerCode is { } installer)text+=$"\nInstaller code: {installer}";
            if(native.RestartReported && outcome.Disposition != BatchItemDisposition.RestartRequired)
                text+="\nRestart requested.";
        }
        return text;
    }
    internal static Button LinkButton(string label)
    {
        var text=new TextBlock{Text=label,TextDecorations=TextDecorations.Underline,TextWrapping=TextWrapping.Wrap};text.SetResourceReference(TextBlock.ForegroundProperty,"Gold");
        var button=new Button{Content=text,HorizontalAlignment=HorizontalAlignment.Left,Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,Padding=new(0,3,0,3),MinHeight=28,Margin=new(0,6,0,0)};
        AutomationProperties.SetName(button,label);return button;
    }
    internal static ModalContent Compatibility(CompatibilityDecision decision,Action<Uri>? open=null)
    {
        var display=CompatibilityDecisionPresentation.Create(decision);
        var content=new ModalContent(display.Heading,display.ReviewLabel,display.KeepLabel);
        content.Add(display.Versions,14,true);
        foreach(var paragraph in display.Paragraphs)content.Add(paragraph,14,false,12);
        content.Add(display.ImpactText,13,true,14);
        content.Add($"You can keep using {decision.InstalledVersion} while you review the available version and its upgrade options.",13,true,12);
        var evidence=new StackPanel();
        foreach(var issue in decision.TechnicalIssues)evidence.Children.Add(new TextBlock{Text=$"{issue.Kind}: {issue.InstalledValue} → {issue.AvailableValue}\n{issue.Evidence}",FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)});
        foreach(var notice in decision.HumanImpacts)
        {
            var source=LinkButton("Publisher guidance");source.IsEnabled=open is not null;
            source.Click+=(_,_)=>{if(decision.CheckedAt<=DateTimeOffset.UtcNow&&DateTimeOffset.UtcNow-decision.CheckedAt<=TimeSpan.FromMinutes(5)&&Upracadabra.Core.Catalog.OfficialPagePolicy.IsPageUri(notice.SourceUri))open?.Invoke(notice.SourceUri);};evidence.Children.Add(source);
        }
        evidence.Children.Add(new TextBlock{Text=$"Source: {decision.Target.SourceId}\nPackage: {decision.Target.PackageId}\nVersion: {decision.Target.Version}\nChecked: {decision.CheckedAt:g}",FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0)});
        content.Body.Children.Add(new Expander{Header="Details",Content=evidence,Margin=new(0,14,0,0)});
        if(decision.OfficialPage is null){content.ConfirmButton.Visibility=Visibility.Collapsed;content.Add("An official review page has not been verified. Check again for current information.",13,true,10);}
        return content;
    }
    private static string FailureDetails(AppUpdatePreparationFailure failure)
    {
        static string Code(int? value)=>value is { } code?$"0x{code:X8}":"not supplied";
        var text=$"Stage: {failure.Stage}\nOrigin: {failure.Origin}";
        if(failure.ManagedHResult is { } managed)text+=$"\nManaged code: {Code(managed)}";
        if(failure.NativeHResult is { } native)text+=$"\nNative HRESULT: {Code(native)}";
        foreach(var step in failure.Steps.Take(32))
        {
            text+=$"\n{step.Stage}: {step.Detail}";
            if(step.NativeStatus is not null)text+=$"\nNative status: {step.NativeStatus}";
            if(step.NativeHResult is { } nativeCode)text+=$"\nNative step HRESULT: {Code(nativeCode)}";
            if(step.NativeUpdateAvailable is { } available)text+=$"\nNative update available: {available}";
            if(step.NativeDefault is { } target)text+=$"\nNative default: {target.Version}\nSource: {target.SourceId}; package: {target.PackageId}; channel: {(target.Channel is null?"unknown":target.Channel.Length==0?"default":target.Channel)}";
        }
        // Exceptions can include local paths, internal instructions and stack
        // traces. Keep them in the diagnostic record, outside the visible card.
        return text;
    }
    internal static ModalContent Error(string message,string? detail=null)
    {var content=new ModalContent("Couldn’t complete this action",confirmation:false);content.Add(message);if(detail is not null)content.Body.Children.Add(new Expander{Header="Error details",Content=new TextBlock{Text=detail,TextWrapping=TextWrapping.Wrap,FontSize=12}});return content;}
}
