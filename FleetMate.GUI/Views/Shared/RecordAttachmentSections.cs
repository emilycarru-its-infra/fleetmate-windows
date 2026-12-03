using System.Windows;
using System.Windows.Controls;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;

namespace FleetMate.GUI.Views.Shared;

public static class RecordAttachmentSections
{
    public static void Add(Panel panel, IEnumerable<RecordAttachment> attachments,
        Func<RecordAttachment, CancellationToken, Task<StagedRecordAttachment>> download, bool heading = true)
    {
        var list = attachments.ToList();
        if (list.Count == 0) return;
        if (heading) panel.Children.Add(new TextBlock { Text = "Attachments", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        panel.Children.Add(new RecordAttachmentList(list, download));
    }

    public static Task<StagedRecordAttachment> DownloadGitHubAsync(string owner, string repo, int number,
        RecordAttachment requested, CancellationToken ct) =>
        IssueAttachments.DownloadAsync((Application.Current as App)?.Config?.GitHubProviderOrDefault() ?? new GitHubProviderConfig(),
            owner, repo, number, requested, ct);
}
