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
  bool CanApply() => RowPresentation.CanReviewHere(row,now);
  bool Newer() => RowPresentation.HasNewerObservation(row,now);
  bool PageAction() => RowPresentation.HasPageAction(row,now);
  Uri? Product() => ProviderPagePolicy.GetAction(row,now)?.Page ?? ProductPagePolicy.Sanitize(row,now);
  string ProductTip() => Product() is { } uri ? $"{row.Installed.Name}\n{uri.AbsoluteUri}" : row.Installed.Name;
  return parameter?.ToString() switch
  {
   "Title"=>RowPresentation.Title(row,now),
   "Publisher"=>row.Related.Count == 0 || row.Related.Any(x=>x.OtherVersion) ? row.Installed.Publisher :
       string.Join("  ·  ",new[]{row.Installed.Publisher, RowDetailsFormatter.RelatedHeading(row)}.Where(x=>x.Length>0)),
   "PageRoute"=>RowPresentation.OpensStore(row,now)?"store":RowPresentation.UsesCreativeCloud(row,now)?"creative-cloud":"page",
   "Installed"=>RowPresentation.InstalledVersion(row),"Available"=>RowPresentation.AvailableVersion(row,now),
   "SecondaryVersion"=>RowPresentation.SecondaryVersion(row,now),"SecondaryVisible"=>RowPresentation.SecondaryVersion(row,now).Length>0?Visibility.Visible:Visibility.Collapsed,
   "AvailableVisible"=>RowPresentation.HasVisibleAvailableVersion(row,now)?Visibility.Visible:Visibility.Collapsed,
   "StoreVersionMissing"=>row.Catalog.Store is { } store && string.IsNullOrWhiteSpace(store.OfferedVersion)
       && RowPresentation.OpensStore(row,now) ? Visibility.Visible : Visibility.Collapsed,
   "ReferenceVisible"=>!Newer()&&RowPresentation.HasVisibleAvailableVersion(row,now)?Visibility.Visible:Visibility.Collapsed,
   "NewerVisible"=>Newer()&&RowPresentation.HasVisibleAvailableVersion(row,now)?Visibility.Visible:Visibility.Collapsed,"ApplyVisible"=>CanApply()?Visibility.Visible:Visibility.Collapsed,"StatusNoApplyVisible"=>(CanApply()||PageAction())&&!row.IsStale&&row.Status!=AppStatus.CheckFailed?Visibility.Collapsed:Visibility.Visible,"ApplyName"=>$"Review {(row.Catalog.VendorTarget is null?"Microsoft WinGet":"Mozilla")} update to {SelectedExecutionTarget.For(row)?.Version} for {row.Installed.Name}","ApplyLabel"=>RowPresentation.NativeActionLabel(row),
   "PageActionVisible"=>PageAction()?Visibility.Visible:Visibility.Collapsed,"PageActionName"=>RowPresentation.PageActionName(row,now),"PageActionLabel"=>RowPresentation.PageActionLabel(row,now),
   "ProductVisible"=>Product() is not null?Visibility.Visible:Visibility.Collapsed,"NoProductVisible"=>Product() is null?Visibility.Visible:Visibility.Collapsed,
   "ProductTip"=>ProductTip(),
   "Summary"=>RowDetailsFormatter.Summary(row,now),
   "VersionTip"=>RowPresentation.VersionTip(row,now),
   "StatusTip"=>RowPresentation.CanSayUpToDate(row,now)?"Installed version matches all checked comparable observations. Catalog metadata can lag the vendor.":$"{RowPresentation.ComparisonLimit(row,now)}\n{row.Catalog.Evidence}\n{row.Catalog.Link.Reason}\n{(row.IsStale?"Refresh to verify current data.":"")}",
   "Tone"=>row.Status==AppStatus.CheckFailed?"Concern":RowPresentation.CanSayUpToDate(row,now)?"Good":Newer()&&!row.IsStale?"Gold":"Muted",
   "Status"=>RowPresentation.Status(row,now),"Details"=>RowDetailsFormatter.Format(row),_=>""
  };
 }
 public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
