using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Providers;
namespace Upracadabra.App;
public sealed class RowConverter:IValueConverter
{
 public object Convert(object value,Type type,object parameter,CultureInfo culture)
 {
  if(value is not AppRow row)return "";var now=DateTimeOffset.UtcNow;
  // WPF invokes this converter separately for each binding in every realized row.
  // Defer validation until a binding actually needs that decision.
  bool CanApply() => RowPresentation.CanReviewOwnUpdate(row,now) || RowPresentation.CanReviewHere(row,now) || RowPresentation.CanReviewPublisher(row,now);
  bool Newer() => RowPresentation.HasNewerObservation(row,now);
  bool PageAction() => RowPresentation.HasPageAction(row,now);
  return parameter?.ToString() switch
  {
   "Title"=>RowPresentation.Title(row,now),
   "Publisher"=>row.Related.Count == 0 || row.Related.Any(x=>x.OtherVersion) ? row.Installed.Publisher :
       string.Join("  ·  ",new[]{row.Installed.Publisher, RowDetailsFormatter.RelatedHeading(row)}.Where(x=>x.Length>0)),
   "PageArrowVisible"=>RowPresentation.LocalClient(row,now) is null ? Visibility.Visible : Visibility.Collapsed,
   "ExternalLabel"=>PageAction() ? AppDetailsAction.For(row,now).Label.TrimEnd('↗', ' ') : "",
   "UpdateRoute"=>RowPresentation.OpensStore(row,now) ? "Microsoft Store"
       : RowPresentation.UsesCreativeCloud(row,now) ? "Creative Cloud"
       : RowPresentation.NeedsFirefoxReview(row,now) ? "Channel unconfirmed"
       : RowPresentation.LocalClient(row,now) is not null ? "In-app update"
       : RowPresentation.CanReviewPublisher(row,now) ? RowDetailsFormatter.SetupName(row)
       : CanApply() ? "Individual update"
       : PageAction() && row.Catalog.DisplayLatest?.Binding.PackageId == "Microsoft.Edge" ? "Managed by Edge"
       : PageAction() ? "Publisher update" : row.Installed.Publisher,
   "Installed"=>RowPresentation.InstalledVersion(row),"Available"=>RowPresentation.AvailableVersion(row,now),
   "SecondaryVersion"=>RowPresentation.SecondaryVersion(row,now),"SecondaryVisible"=>RowPresentation.SecondaryVersion(row,now).Length>0?Visibility.Visible:Visibility.Collapsed,
   "AvailableVisible"=>RowPresentation.HasVisibleAvailableVersion(row,now)?Visibility.Visible:Visibility.Collapsed,
   "StoreVersionMissing"=>RowPresentation.StoreConfirmationOnly(row,now) ? Visibility.Visible : Visibility.Collapsed,
   "ReferenceVisible"=>!Newer()&&RowPresentation.HasVisibleAvailableVersion(row,now)?Visibility.Visible:Visibility.Collapsed,
   "NewerVisible"=>Newer()&&RowPresentation.HasVisibleAvailableVersion(row,now)?Visibility.Visible:Visibility.Collapsed,"ApplyVisible"=>CanApply()?Visibility.Visible:Visibility.Collapsed,"StatusNoApplyVisible"=>(CanApply()||PageAction())&&!row.IsStale&&row.Status!=AppStatus.CheckFailed?Visibility.Collapsed:Visibility.Visible,"ApplyName"=>RowPresentation.CanReviewPublisher(row,now)
       ? $"Update {RowPresentation.Title(row,now)} with {RowDetailsFormatter.SetupName(row)}"
       : row.OwnRelease is { } own ? $"Update Upracadabra to {own.Version}" : $"Start {(row.Catalog.PythonSetup is not null ? "Python Setup" : row.Catalog.VendorTarget is null ? "Microsoft WinGet" : "Mozilla")} update to {SelectedExecutionTarget.For(row)?.Version} for {row.Installed.Name}","ApplyLabel"=>RowPresentation.NativeActionLabel(row),
   "PageActionVisible"=>PageAction()?Visibility.Visible:Visibility.Collapsed,"PageActionName"=>RowPresentation.PageActionName(row,now),"PageActionLabel"=>RowPresentation.PageActionLabel(row,now),
   "PlanName"=>$"Include {RowPresentation.Title(row, now)} in the update plan",
   "Summary"=>RowDetailsFormatter.Summary(row,now),
   "VersionTip"=>RowPresentation.VersionTip(row,now),
   "StatusTip"=>RowDetailsFormatter.NextStep(row,now),
   "Tone"=>row.Status==AppStatus.CheckFailed?"Concern":RowPresentation.CanSayUpToDate(row,now)?"Good":Newer()&&!row.IsStale?"Gold":"Muted",
   "Status"=>RowPresentation.Status(row,now),"Details"=>RowDetailsFormatter.Format(row),_=>""
  };
 }
 public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
