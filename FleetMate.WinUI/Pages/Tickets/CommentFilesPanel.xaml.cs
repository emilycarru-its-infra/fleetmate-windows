using System.Diagnostics;
using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>The files waiting to go up with a comment, each removable or shown in File Explorer.</summary>
public sealed partial class CommentFilesPanel : UserControl
{
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(TicketDetailViewModel), typeof(CommentFilesPanel),
        new PropertyMetadata(null, (d, _) => ((CommentFilesPanel)d).Bindings.Update()));

    public CommentFilesPanel() => InitializeComponent();

    public TicketDetailViewModel? Detail
    {
        get => (TicketDetailViewModel?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PendingCommentAttachment file }) Detail?.RemoveCommentFile(file);
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: PendingCommentAttachment file }) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + file.Path } });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not show {Name} in File Explorer", file.Name);
        }
    }
}
