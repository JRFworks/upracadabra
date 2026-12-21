using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Upracadabra.Core;

namespace Upracadabra.App;

internal sealed partial class ModalContent
{
    // Only the headings, service table and inline emphasis in our bundled
    // notice. No browser, HTML, remote assets or general Markdown execution.
    internal static ModalContent Privacy(Action<Uri> open)
    {
        var panel = new ModalContent("Privacy", confirmation: false) { PreferredWidth = 600, PreferredHeight = 520 };
        foreach (var line in BundledLegalDocuments.Privacy.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("# ") || line == "[Back to the user guide](README.md)" ||
                line.StartsWith("| Service |") || line.StartsWith("| ---")) continue;

            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new(0, 0, 14, 12) };
            if (line.StartsWith("## "))
            {
                block.Text = line[3..];
                block.FontSize = 17;
                block.FontWeight = FontWeights.SemiBold;
                block.Margin = new(0, panel.Body.Children.Count == 0 ? 0 : 8, 14, 8);
                AutomationProperties.SetHeadingLevel(block, AutomationHeadingLevel.Level2);
            }
            else
            {
                var text = line;
                if (line.StartsWith('|') && line.Trim('|').Split('|', StringSplitOptions.TrimEntries) is [var service, var usage])
                {
                    block.Inlines.Add(new Bold(new Run(service)));
                    block.Inlines.Add(new LineBreak());
                    text = usage;
                }
                AddPrivacyText(block, text, open);
            }
            panel.Body.Children.Add(block);
        }
        return panel;
    }

    [GeneratedRegex(@"\*\*(?<strong>[^*]+)\*\*|\[(?<name>[^\]]+)\]\((?<url>https://[^)]+)\)")]
    private static partial Regex PrivacyMarkup();

    private static void AddPrivacyText(TextBlock block, string text, Action<Uri> open)
    {
        int start = 0;
        foreach (Match match in PrivacyMarkup().Matches(text))
        {
            block.Inlines.Add(new Run(text[start..match.Index]));
            if (match.Groups["strong"].Success)
                block.Inlines.Add(new Bold(new Run(match.Groups["strong"].Value)));
            else if (Uri.TryCreate(match.Groups["url"].Value, UriKind.Absolute, out var uri) &&
                uri.IdnHost is "privacy.microsoft.com" or "docs.github.com")
            {
                var link = new Hyperlink(new Run(match.Groups["name"].Value)) { ToolTip = uri.AbsoluteUri };
                link.SetResourceReference(TextElement.ForegroundProperty, "Gold");
                link.Click += (_, args) => { args.Handled = true; open(uri); };
                block.Inlines.Add(link);
            }
            else block.Inlines.Add(new Run(match.Groups["name"].Value));
            start = match.Index + match.Length;
        }
        block.Inlines.Add(new Run(text[start..]));
    }
}
