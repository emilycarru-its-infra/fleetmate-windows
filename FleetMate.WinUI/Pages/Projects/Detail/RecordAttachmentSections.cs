using FleetMate.Core.Services.Projects;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// Attachment rows for the task detail and the lightbox. Preview downloads the
/// file to a temporary folder under the checks in <see cref="RecordAttachments"/>
/// and shows it read-only; nothing a person did not ask for is ever opened, and
/// a downloaded file is never launched.
/// </summary>
internal static class RecordAttachmentSections
{
    public static void Add(Panel panel, IEnumerable<RecordAttachment> attachments,
        Func<RecordAttachment, CancellationToken, Task<StagedRecordAttachment>> download, bool heading = true)
    {
        var list = attachments.DistinctBy(a => a.Url).ToList();
        if (list.Count == 0) return;
        if (heading) panel.Children.Add(DetailUi.Section("Attachments"));

        var rows = new StackPanel { Spacing = 2 };
        foreach (var attachment in list)
        {
            var preview = new Button { Content = "Preview", Padding = new Thickness(10, 3, 10, 3) };
            AutomationProperties.SetName(preview, $"Preview {attachment.Name}");
            ToolTipService.SetToolTip(preview, $"Preview {attachment.Name}");
            preview.Click += async (_, _) =>
            {
                var dialog = new RecordAttachmentPreviewDialog(attachment, ct => download(attachment, ct)) { XamlRoot = preview.XamlRoot };
                await dialog.ShowAsync();
            };
            var name = new TextBlock { Text = attachment.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Style = DetailUi.Style("BodyTextBlockStyle") };
            ToolTipService.SetToolTip(name, attachment.Name);
            var row = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
                Children = { name, preview },
            };
            Grid.SetColumn(preview, 1);
            rows.Children.Add(row);
        }
        panel.Children.Add(rows);
    }
}
