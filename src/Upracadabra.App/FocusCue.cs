using System.Windows;
namespace Upracadabra.App;
// Input modality affects only a layout-neutral focus outline, never measured content.
public static class FocusCue
{
    public static readonly DependencyProperty KeyboardModeProperty=DependencyProperty.RegisterAttached("KeyboardMode",typeof(bool),typeof(FocusCue),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetKeyboardMode(DependencyObject target)=>(bool)target.GetValue(KeyboardModeProperty);
    public static void SetKeyboardMode(DependencyObject target,bool value)=>target.SetValue(KeyboardModeProperty,value);
}
