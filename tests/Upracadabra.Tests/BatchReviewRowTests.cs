using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

[Xunit.Collection("WPF update cards")]
public class BatchReviewRowTests
{
    private static BatchReviewItem Item(string id)
    {
        var review = BatchElevationTests.Review(id);
        return new(review.Row, review, null);
    }

    [Fact]
    public void EveryConfirmedTargetIsListedWithoutOpeningAnyDetails() => Sta(() =>
    {
        var items = new[] { Item("Bitwarden.Bitwarden"), Item("Git.Git"), Item("Microsoft.VCRedist.2015+.x86"), Item("Oracle.VirtualBox") };
        var store = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow(), outcome: 3);
        var scan = items.Select(x => x.Row).Append(store).ToArray();
        var preparation = new BatchUpdatePreparation(items, DateTimeOffset.UtcNow);
        var modal = ModalContent.Batch(preparation, scan);
        Layout(modal);

        Assert.Equal("Review 4 updates", modal.Heading);
        Assert.Equal("Update 4 apps", modal.ConfirmButton.Content);
        Assert.True(modal.CancelButton.IsDefault);
        Assert.False(modal.ConfirmButton.IsDefault);
        var rows = modal.Body.Children.OfType<UpdateAppCard>().ToArray();
        Assert.Equal(preparation.CreateConfirmation().ExactPreparedReviews.Count, rows.Length);
        Assert.Equal(items.Select(x => x.Review), rows.Select(x => x.Review));
        Assert.Contains(modal.Body.Children.OfType<TextBlock>(), t => t.Text.Contains(store.Installed.Name + " (Store)"));
        Assert.DoesNotContain(rows, r => r.Review?.Row == store);
        Assert.Equal(Visibility.Collapsed, rows[2].Advice.Visibility);
        Assert.Contains("network", rows[3].Advice.Text);
        var viewport = ((Grid)modal.Content).Children.OfType<ScrollViewer>().Single();
        foreach (var row in rows)
        {
            Assert.False(row.Disclosure.IsChecked);
            Assert.False(row.Technical.IsExpanded);
            Assert.Empty(row.Diagnostics.Text);
            Assert.Equal("1.0", row.Installed.Text);
            Assert.Equal("2.0", row.Target.Text);
            Assert.Contains(row.AppTitle.Text, AutomationProperties.GetName(row.Disclosure));
            var bounds = row.TransformToAncestor(viewport).TransformBounds(new Rect(row.RenderSize));
            Assert.True(bounds.Top >= 0 && bounds.Bottom <= viewport.ActualHeight, row.AppTitle.Text);
        }
        rows[0].Disclosure.IsChecked = true;
        rows[0].UpdateLayout();
        Assert.Equal("Publisher", rows[0].Publisher.Text);
        Assert.Equal("Windows Package Manager", rows[0].Source.Text);
        Assert.Empty(rows[0].Diagnostics.Text);
        rows[0].Technical.IsExpanded = true;
        Assert.Contains("Bitwarden.Bitwarden", rows[0].Diagnostics.Text);
        Assert.DoesNotContain("Oracle.VirtualBox", rows[0].Diagnostics.Text);
        Assert.False(rows[1].Disclosure.IsChecked);
    });

    [Fact]
    public void CountsFollowPreparationAndSourceReviewAndZeroReadyCannotInstall() => Sta(() =>
    {
        var first = Item("Git.Git");
        var second = Item("Other");
        var terms = first with { Review = first.Review! with { SourceConsentRequired = true,
            SourceAgreements = [new("Source", "Review the source", "")] } };
        var modal = ModalContent.Batch(new([terms, second], DateTimeOffset.UtcNow));
        Assert.False(modal.ConfirmButton.IsEnabled);
        Assert.NotNull(modal.SourceButton);
        var failed = second with { Review = null, BlockedReason = "Close the app and try again." };
        var prepared = new BatchUpdatePreparation([first, failed], DateTimeOffset.UtcNow);
        modal.SetReviews(prepared.Items, prepared.Fingerprint);
        Assert.Empty(modal.Acceptances);
        Assert.Null(modal.SourceButton);
        Assert.True(modal.ConfirmButton.IsEnabled);
        Assert.Equal("Review 1 update", modal.Heading);
        Assert.Equal("Update 1 app", modal.ConfirmButton.Content);
        Assert.Same(first.Review, Assert.Single(modal.Body.Children.OfType<UpdateAppCard>()).Review);
        var explanation = Assert.Single(modal.Body.Children.OfType<Expander>());
        Assert.Contains("Other", explanation.Header.ToString());
        Assert.Contains(failed.BlockedReason!, Assert.IsType<TextBlock>(explanation.Content).Text);
        modal.SetReviews([failed], "changed");
        Assert.False(modal.ConfirmButton.IsEnabled);
        Assert.Equal(Visibility.Collapsed, modal.ConfirmButton.Visibility);
        Assert.Equal("Close", modal.CancelButton.Content);
        Assert.True(modal.DismissOnBackdrop);
        modal.SetReviews(prepared.Items, prepared.Fingerprint);
        Assert.False(modal.DismissOnBackdrop);
        Assert.Equal("Cancel", modal.CancelButton.Content);
        Assert.True(modal.ConfirmButton.IsEnabled);
        modal.SetReviews([failed], "changed");
        Assert.Empty(modal.Body.Children.OfType<UpdateAppCard>());
    });

    [Fact]
    public void ChangedTermsAndEffectsRemainVisibleAndCannotReuseEarlierConsent() => Sta(() =>
    {
        var a = Item("Fixture");
        var first = a with { Review = a.Review! with { PackageAgreements = [new("Terms","Read first","")],
            MaterialEffects = new("fixture", "This update changes a setting.", "Details", "Installation") } };
        var modal = ModalContent.Batch(new([first,Item("Other")],DateTimeOffset.UtcNow));
        Assert.Contains(modal.Body.Children.OfType<TextBlock>(), t => t.Text == "This update changes a setting.");
        Assert.Contains(modal.Body.Children.OfType<TextBlock>(), t => t.Text == "Read first");
        Assert.False(modal.ConfirmButton.IsEnabled);
        Assert.Single(modal.Acceptances).Value.IsChecked = true;
        Assert.True(modal.ConfirmButton.IsEnabled);
        var changed = first with { Review = first.Review! with { PackageAgreements = [new("Terms", "Changed", "")] } };
        modal.SetReviews([changed], "new review");
        Assert.False(modal.ConfirmButton.IsEnabled);
        Assert.False(Assert.Single(modal.Acceptances).Value.IsChecked);
        Assert.Same(changed.Review, Assert.Single(modal.EffectsConsents).Value.DisplayedReview);
    });

    [Fact]
    public void DetailsOfferReviewBeforeInstallationAndKeepCopyBesideTheDisclosure() => Sta(() =>
    {
        var row = BatchElevationTests.Review("Fixture.Tools").Row;
        var now = DateTimeOffset.UtcNow;
        var action = AppDetailsAction.For(row, now);
        Assert.Equal(DetailRoute.Review, action.Route);
        Assert.Null(action.Page);
        var modal = ModalContent.AppDetails(row, now);
        Layout(modal);
        Assert.True(modal.ConfirmButton.IsEnabled);
        Assert.Equal(Visibility.Visible, modal.ConfirmButton.Visibility);
        Assert.Equal("Update", modal.ConfirmButton.Content);
        var technical = Assert.Single(modal.Body.Children.OfType<Expander>());
        Assert.False(technical.IsExpanded);
        var copy = Assert.IsType<Button>(technical.Tag);
        Assert.IsType<System.Windows.Shapes.Path>(copy.Content);
        Assert.StartsWith("Copy technical details for ", System.Windows.Automation.AutomationProperties.GetName(copy));
        Assert.True(copy.IsEnabled);
        Assert.DoesNotContain(modal.Actions.Children.OfType<Button>(), b => b.Content?.ToString()?.Contains("Copy") == true);
        technical.IsExpanded = true;
        Layout(modal);
        var content = Assert.IsType<StackPanel>(technical.Content);
        var grid = Assert.Single(content.Children.OfType<Grid>());
        Assert.Equal(2, grid.ColumnDefinitions.Count);
        Assert.NotEmpty(grid.RowDefinitions);
        Assert.Same(copy, technical.Tag);
        Assert.DoesNotContain(copy, content.Children.OfType<Button>());
        var text = RowDetailsFormatter.Facts(row, now);
        foreach (var pair in grid.Children.OfType<TextBlock>().GroupBy(Grid.GetRow))
        {
            var name = pair.Single(line => Grid.GetColumn(line) == 0);
            var value = pair.Single(line => Grid.GetColumn(line) == 1);
            Assert.Contains(name.Text + "    " + value.Text, text);
            Assert.Equal(TextWrapping.Wrap, value.TextWrapping);
        }
        Assert.Contains(row.Installed.Name, text);
        Assert.Contains(row.Installed.InstalledVersion!, text);
        Assert.DoesNotContain("refresh", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ProductCode", text);
    });

    private static void Layout(ModalContent modal)
    {
        modal.Measure(new Size(552, 480));
        modal.Arrange(new Rect(0, 0, 552, 480));
        modal.UpdateLayout();
    }

    private static void Sta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
