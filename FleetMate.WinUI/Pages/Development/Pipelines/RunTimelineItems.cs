using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;
using Microsoft.UI.Text;
using Windows.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>One row of the run outline: a stage, job or step, indented to its depth.</summary>
public sealed class RunOutlineRow
{
    public RunOutlineRow(RunOutlineEntry entry, DateTime now)
    {
        Entry = entry;
        Time = entry.Time(now);
        Description = entry.Description(now);
    }

    public RunOutlineEntry Entry { get; }
    public RunSelection Selection => Entry.Selection;
    public string Name => Entry.Name;
    public string Time { get; }
    public string Description { get; }
    public PipelineRunStatus Status => Entry.State.ToStatus();
    public bool IsWaiting => Entry.IsWaiting;
    public bool HasChildren => Entry.HasChildren;
    public bool IsStage => Selection.Kind == RunSelection.NodeKind.Stage;

    public Thickness Indent => new(Entry.Depth * 16, 0, 0, 0);
    public Visibility ChevronVisibility => DevelopmentUi.Show(HasChildren);
    public Visibility WaitingVisibility => DevelopmentUi.Show(IsWaiting);
    public string ChevronGlyph => Entry.IsExpanded ? "\uE70D" : "\uE76C";
    public string ChevronName => Entry.IsExpanded ? $"Collapse {Name}" : $"Expand {Name}";
    public FontWeight NameWeight => IsStage ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => Description;
}

/// <summary>One drawn line of a log. A match for the find bar, and the one the bar is on, take a tint; failures take the caution colour, never red.</summary>
public sealed partial class LogLineItem : ObservableObject
{
    public LogLineItem(RunLogLine line)
    {
        Line = line;
    }

    public RunLogLine Line { get; }
    public string Number => Line.Number.ToString();
    public bool IsHeader => Line.Opens != null;

    private bool _isCollapsed;
    private bool _isMatch;
    private bool _isCurrent;

    public string Text => IsHeader ? (_isCollapsed ? "\u25B8 " : "\u25BE ") + Line.Text : Line.Text;

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (SetProperty(ref _isCollapsed, value)) OnPropertyChanged(nameof(Text));
        }
    }

    public bool IsMatch
    {
        get => _isMatch;
        set
        {
            if (SetProperty(ref _isMatch, value)) OnPropertyChanged(nameof(Background));
        }
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (SetProperty(ref _isCurrent, value)) OnPropertyChanged(nameof(Background));
        }
    }

    public Brush? Background => _isCurrent
        ? DevelopmentUi.Theme("SystemFillColorAttentionBackgroundBrush")
        : _isMatch ? DevelopmentUi.Theme("SystemFillColorCautionBackgroundBrush") : null;

    public Brush Foreground => Line.Kind switch
    {
        RunLogKind.Error or RunLogKind.Warning => DevelopmentUi.Theme("SystemFillColorCautionBrush"),
        RunLogKind.Command => DevelopmentUi.Theme("SystemFillColorAttentionBrush"),
        RunLogKind.Debug => DevelopmentUi.Theme("TextFillColorTertiaryBrush"),
        _ => DevelopmentUi.Theme("TextFillColorPrimaryBrush"),
    };

    public FontWeight Weight => Line.Kind is RunLogKind.Section or RunLogKind.GroupHeader or RunLogKind.Error ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>A header toggles on click, so its text is not selectable; the rest is.</summary>
    public bool CanSelect => !IsHeader;

    public override string ToString() => Line.Text;
}
