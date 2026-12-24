using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

// DataGrid recycles cells. Derive visibility and state from the exact row
// and the view's current plan, without holding state in the checkbox.
public sealed class PlanBinding : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [AppRow row, UpdatePlan plan])
            return parameter is "Selected" or "Individual" ? false : Visibility.Collapsed;
        return parameter switch
        {
            "Selected" => plan.Includes(row),
            "Individual" => plan.FirstSeparate is not null && !plan.CanInclude(row),
            "Separate" => plan.HasGroups && ReferenceEquals(row, plan.FirstSeparate) ? Visibility.Visible : Visibility.Collapsed,
            _ => plan.CanInclude(row) ? Visibility.Visible : Visibility.Collapsed
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
