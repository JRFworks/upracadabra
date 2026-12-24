using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Upracadabra.Core.Refresh;

namespace Upracadabra.App;

internal sealed partial class ModalContent
{
    internal static ModalContent Settings(MainWindowViewModel model, bool allowsMotion)
    {
        var content = new ModalContent("Settings", confirmation: false) { PreferredWidth = 410 };
        var error = new TextBlock
        {
            Text = "Couldn’t save that change. Try again.", TextWrapping = TextWrapping.Wrap, FontSize = 13,
            Margin = new(0, 5, 0, 0), Visibility = Visibility.Collapsed
        };
        error.SetResourceReference(TextBlock.ForegroundProperty, "Concern");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);

        CheckBox Switch(string label, Func<ScanOptions, bool> value, Func<ScanOptions, bool, ScanOptions> change)
        {
            var toggle = new CheckBox { Content = label, FontSize = 15, IsChecked = value(model.Options), Margin = new(0, 4, 0, 8) };
            toggle.SetResourceReference(StyleProperty, "SettingsSwitch");
            AutomationProperties.SetName(toggle, label);
            toggle.Checked += Apply;
            toggle.Unchecked += Apply;
            content.Body.Children.Add(toggle);
            return toggle;

            void Apply(object sender, RoutedEventArgs args)
            {
                var current = model.Options;
                var next = toggle.IsChecked == true;
                if (value(current) == next) return;
                var saved = model.TrySaveOptions(change(current, next));
                error.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
                if (saved) return;
                toggle.IsChecked = value(current);
                UIElementAutomationPeer.FromElement(error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        Switch("Scan when Upracadabra opens", o => o.AtStartup, (o, v) => o with { AtStartup = v });
        Switch("Check the Microsoft Store", o => o.CheckStore, (o, v) => o with { CheckStore = v });
        var confirm = Switch("Confirm individual updates", o => o.ConfirmIndividualUpdates, (o, v) => o with { ConfirmIndividualUpdates = v });
        confirm.ToolTip = "Turn off to start an update with one click. Update plans, required terms and special permissions still need your approval.";
        AutomationProperties.SetHelpText(confirm, (string)confirm.ToolTip);
        var motion = Switch("Play animations", o => o.Animations, (o, v) => o with { Animations = v });
        motion.IsEnabled = allowsMotion;
        motion.ToolTip = allowsMotion ? "Animate the header and progress indicators." : "Motion is reduced by Windows.";
        ToolTipService.SetShowOnDisabled(motion, true);
        AutomationProperties.SetHelpText(motion, (string)motion.ToolTip);
        Switch("Dark mode", o => o.DarkMode, (o, v) => o with { DarkMode = v });
        content.Body.Children.Add(error);
        return content;
    }
}
