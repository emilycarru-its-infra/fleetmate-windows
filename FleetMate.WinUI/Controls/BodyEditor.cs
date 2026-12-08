using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace FleetMate.WinUI.Controls;

/// <summary>
/// One editor for a ticket body someone writes or edits, with a
/// <c>Rich Text | Markdown</c> choice, as FleetMate for Mac has. It is a
/// <c>RichEditBox</c> with a formatting bar, or a Markdown box; the choice is
/// remembered. The box itself is never what is saved: every change is read
/// into <see cref="TdxBodyEditorState"/>, and what leaves this control is
/// the body model's own HTML (a draft string for a comment or reply, the
/// edited HTML for a description, null while a description is untouched).
/// </summary>
/// <remarks>
/// A mode that cannot hold the body without losing something is unavailable,
/// with the reason in plain words; a body neither mode can hold shows only
/// that reason and is kept as it is. A table stays one block that cannot be
/// edited in Rich Text.
/// </remarks>
public sealed class BodyEditor : UserControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(TdxBodyEditorKind), typeof(BodyEditor), new PropertyMetadata(TdxBodyEditorKind.Draft));

    public static readonly DependencyProperty DraftProperty = DependencyProperty.Register(
        nameof(Draft), typeof(string), typeof(BodyEditor), new PropertyMetadata("", (d, e) => ((BodyEditor)d).OnDraftChanged((string)e.NewValue)));

    public static readonly DependencyProperty OriginalHtmlProperty = DependencyProperty.Register(
        nameof(OriginalHtml), typeof(string), typeof(BodyEditor), new PropertyMetadata("", (d, _) => ((BodyEditor)d).Reload()));

    public static readonly DependencyProperty EditedHtmlProperty = DependencyProperty.Register(
        nameof(EditedHtml), typeof(string), typeof(BodyEditor), new PropertyMetadata(null));

    public static readonly DependencyProperty ResetTokenProperty = DependencyProperty.Register(
        nameof(ResetToken), typeof(int), typeof(BodyEditor), new PropertyMetadata(0, (d, _) => ((BodyEditor)d).Reload()));

    public static readonly DependencyProperty EditorNameProperty = DependencyProperty.Register(
        nameof(EditorName), typeof(string), typeof(BodyEditor), new PropertyMetadata("", (d, _) => ((BodyEditor)d).UpdateNames()));

    public static readonly DependencyProperty MinEditorHeightProperty = DependencyProperty.Register(
        nameof(MinEditorHeight), typeof(double), typeof(BodyEditor), new PropertyMetadata(96.0, (d, e) => ((BodyEditor)d).UpdateHeight((double)e.NewValue)));

    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(
        nameof(PlaceholderText), typeof(string), typeof(BodyEditor), new PropertyMetadata("", (d, e) => ((BodyEditor)d).UpdatePlaceholder((string)e.NewValue)));

    public static readonly DependencyProperty AutomationPrefixProperty = DependencyProperty.Register(
        nameof(AutomationPrefix), typeof(string), typeof(BodyEditor), new PropertyMetadata("", (d, _) => ((BodyEditor)d).UpdateNames()));

    private readonly SelectorBar _modes = new();
    private readonly SelectorBarItem _richItem = new() { Text = "Rich Text", Tag = TdxEditMode.RichText };
    private readonly SelectorBarItem _markdownItem = new() { Text = "Markdown", Tag = TdxEditMode.Markdown };
    private const double BarButtonWidth = 40;
    private readonly CommandBar _formatBar = new()
    {
        DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        IsDynamicOverflowEnabled = true,
    };
    private readonly StackPanel _noticePanel = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly RichEditBox _rich = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 360, IsSpellCheckEnabled = true, FontSize = 14 };
    private readonly TextBox _markdown = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MaxHeight = 360,
        FontFamily = new FontFamily("Cascadia Code, Consolas"),
        IsSpellCheckEnabled = false,
    };
    private readonly TextBox _linkAddress = new() { PlaceholderText = "https://", MinWidth = 260 };
    private readonly TextBlock _linkHint = new() { Text = "Enter an http, https or mailto address.", Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly Flyout _linkFlyout = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _debounce;

    private TdxBodyEditorState _state = TdxBodyEditorState.ForDraft("", TdxEditMode.RichText);
    private string _lastPublished = "";
    private bool _applying;
    private bool _published;

    public BodyEditor()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _debounce = DispatcherQueue.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(200);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => Publish();

        _modes.Items.Add(_richItem);
        _modes.Items.Add(_markdownItem);
        _modes.SelectionChanged += Modes_SelectionChanged;
        AutomationProperties.SetName(_modes, "Editor mode");
        ToolTipService.SetToolTip(_modes, "Edit as formatted text or as Markdown. Your choice is remembered.");

        BuildFormatBar();
        AutomationProperties.SetName(_formatBar, "Formatting");

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(_modes);
        Grid.SetColumn(_formatBar, 1);
        head.Children.Add(_formatBar);

        _noticePanel.Children.Add(new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        _noticePanel.Children.Add(_notice);
        _noticePanel.Visibility = Visibility.Collapsed;
        _notice.Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        _notice.FontSize = 13;

        _rich.TextChanged += (_, _) => Touched();
        _rich.Paste += (s, e) => PasteRequested?.Invoke(this, e);
        _rich.LostFocus += (_, _) => Flush();
        _rich.PreviewKeyDown += Box_PreviewKeyDown;
        _rich.KeyUp += Rich_KeyUp;
        _markdown.TextChanged += (_, _) => Touched();
        _markdown.Paste += (s, e) => PasteRequested?.Invoke(this, e);
        _markdown.LostFocus += (_, _) => Flush();
        _markdown.PreviewKeyDown += Box_PreviewKeyDown;

        Content = new StackPanel { Spacing = 6, Children = { head, _noticePanel, _rich, _markdown } };
        Loaded += (_, _) => Reload();
    }

    /// <summary>A description (saved from <see cref="EditedHtml"/>) or a draft comment or reply (held in <see cref="Draft"/>).</summary>
    public TdxBodyEditorKind Kind
    {
        get => (TdxBodyEditorKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>For a draft: the string the comment or reply is held as; empty when there is nothing to say.</summary>
    public string Draft
    {
        get => (string)GetValue(DraftProperty);
        set => SetValue(DraftProperty, value);
    }

    /// <summary>For a description: the HTML as TeamDynamix holds it.</summary>
    public string OriginalHtml
    {
        get => (string)GetValue(OriginalHtmlProperty);
        set => SetValue(OriginalHtmlProperty, value);
    }

    /// <summary>For a description: the model's HTML for what was written, or null while nothing has changed.</summary>
    public string? EditedHtml
    {
        get => (string?)GetValue(EditedHtmlProperty);
        set => SetValue(EditedHtmlProperty, value);
    }

    /// <summary>Changing this loads the editor afresh, as when an edit starts again on the same text.</summary>
    public int ResetToken
    {
        get => (int)GetValue(ResetTokenProperty);
        set => SetValue(ResetTokenProperty, value);
    }

    /// <summary>What the editor is called to a screen reader, such as "Comment".</summary>
    public string EditorName
    {
        get => (string)GetValue(EditorNameProperty);
        set => SetValue(EditorNameProperty, value);
    }

    public double MinEditorHeight
    {
        get => (double)GetValue(MinEditorHeightProperty);
        set => SetValue(MinEditorHeightProperty, value);
    }

    public string PlaceholderText
    {
        get => (string)GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    /// <summary>The start of the AutomationIds the editor's controls get, such as "TicketsComment".</summary>
    public string AutomationPrefix
    {
        get => (string)GetValue(AutomationPrefixProperty);
        set => SetValue(AutomationPrefixProperty, value);
    }

    /// <summary>Ctrl+Enter: save or post.</summary>
    public event EventHandler? SubmitRequested;

    /// <summary>Escape: give up the edit.</summary>
    public event EventHandler? CancelRequested;

    /// <summary>A paste into either editor, so the page can take files and images off the clipboard.</summary>
    public event TextControlPasteEventHandler? PasteRequested;

    /// <summary>Take what has been typed into <see cref="Draft"/> or <see cref="EditedHtml"/> now.</summary>
    public void Flush()
    {
        if (!_debounce.IsRunning) return;
        _debounce.Stop();
        Publish();
    }

    /// <summary>Put the cursor in the box, at the end of what is there.</summary>
    public void FocusEditor()
    {
        // Asked for as an editor opens, before it has been shown, so the focus waits for the layout.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_state.Mode == TdxEditMode.Markdown)
            {
                _markdown.Focus(FocusState.Programmatic);
                _markdown.SelectionStart = _markdown.Text.Length;
            }
            else if (_state.Mode == TdxEditMode.RichText)
            {
                _rich.Focus(FocusState.Programmatic);
                _rich.Document.Selection.SetRange(TextConstants.MaxUnitCount, TextConstants.MaxUnitCount);
            }
        });
    }

    // MARK: - Loading

    private void OnDraftChanged(string value)
    {
        if (Kind == TdxBodyEditorKind.Draft && value != _lastPublished) Reload();
    }

    private void Reload()
    {
        if (!IsLoaded) return;
        _debounce.Stop();
        var preferred = UserPreferences.TicketsEditorMode;
        _published = false;
        if (Kind == TdxBodyEditorKind.Description)
        {
            _state = TdxBodyEditorState.ForDescription(OriginalHtml, preferred, TicketBodies.WebRoot);
            EditedHtml = null;
        }
        else
        {
            _lastPublished = Draft ?? "";
            _state = TdxBodyEditorState.ForDraft(_lastPublished, preferred);
        }
        Apply();
    }

    /// <summary>Show the state: the mode choice, the notice, and the box for the mode in use.</summary>
    private void Apply()
    {
        _applying = true;
        try
        {
            var mode = _state.Mode;
            _modes.Visibility = mode is null ? Visibility.Collapsed : Visibility.Visible;
            _modes.SelectedItem = mode == TdxEditMode.Markdown ? _markdownItem : _richItem;
            _formatBar.Visibility = mode == TdxEditMode.RichText ? Visibility.Visible : Visibility.Collapsed;
            _rich.Visibility = mode == TdxEditMode.RichText ? Visibility.Visible : Visibility.Collapsed;
            _markdown.Visibility = mode == TdxEditMode.Markdown ? Visibility.Visible : Visibility.Collapsed;
            _notice.Text = _state.Notice ?? "";
            _noticePanel.Visibility = _state.Notice is null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(_notice, _state.Notice ?? "");
            if (mode == TdxEditMode.RichText) RichEditAdapter.Load(_rich.Document, _state.Paragraphs, LinkColor());
            else if (mode == TdxEditMode.Markdown) _markdown.Text = _state.MarkdownText;
        }
        finally
        {
            _applying = false;
        }
    }

    // MARK: - Publishing

    private void Touched()
    {
        if (_applying) return;
        // Loading text raises the same event; only a change someone made counts.
        if (_state.Mode == TdxEditMode.RichText && !_published && !_rich.Document.CanUndo()) return;
        if (_state.Mode == TdxEditMode.Markdown && !_published && _markdown.Text == _state.MarkdownText) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void Publish()
    {
        if (_state.Mode is null) return;
        var taken = _state.Mode == TdxEditMode.RichText
            ? _state.SetParagraphs(RichEditAdapter.Read(_rich.Document))
            : _state.SetMarkdown(_markdown.Text);
        if (!taken)
        {
            _notice.Text = _state.Notice ?? "";
            _noticePanel.Visibility = _state.Notice is null ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        _published = true;
        if (Kind == TdxBodyEditorKind.Description)
        {
            EditedHtml = _state.EditedHtml;
            return;
        }
        _lastPublished = _state.Draft;
        if (Draft != _lastPublished) Draft = _lastPublished;
    }

    // MARK: - Mode

    private void Modes_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_applying || sender.SelectedItem?.Tag is not TdxEditMode wanted || _state.Mode is not { } current || wanted == current) return;
        Flush();
        Publish();
        if (_state.TrySwitch(wanted)) UserPreferences.SetTicketsEditorMode(wanted);
        Apply();
    }

    // MARK: - Keys

    private void Box_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Enter && ctrl)
        {
            e.Handled = true;
            Flush();
            Publish();
            SubmitRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A new line after a heading is a plain paragraph, as it is on the Mac.</summary>
    private void Rich_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && RichEditAdapter.CaretInEmptyHeading(_rich.Document)) RichEditAdapter.SetHeading(_rich.Document, 0);
    }

    /// <summary>
    /// A rich edit box draws its links in a fixed blue that is hard to read on
    /// the dark theme, so there they take the theme's light accent.
    /// </summary>
    private Windows.UI.Color? LinkColor() =>
        ActualTheme == ElementTheme.Dark && Application.Current.Resources.TryGetValue("SystemAccentColorLight2", out var color) && color is Windows.UI.Color accent
            ? accent
            : null;

    // MARK: - Formatting bar

    private void BuildFormatBar()
    {
        AddFormat("B", "Bold", "Ctrl+B", TdxStyle.Bold, FontWeights.Bold, null);
        AddFormat("I", "Italic", "Ctrl+I", TdxStyle.Italic, null, Windows.UI.Text.FontStyle.Italic);
        AddFormat("U", "Underline", "Ctrl+U", TdxStyle.Underline, null, null, underline: true);
        AddFormat("S", "Strikethrough", "", TdxStyle.Strikethrough, null, null, strike: true);
        AddFormat("</>", "Inline code", "", TdxStyle.Code, null, null, mono: true);

        var link = new AppBarButton { Width = BarButtonWidth, MinWidth = 0, Label = "Link", Icon = new SymbolIcon(Symbol.Link) };
        AutomationProperties.SetName(link, "Link");
        ToolTipService.SetToolTip(link, "Link the selected text");
        var apply = new Button { Content = "Apply", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var remove = new Button { Content = "Remove link" };
        var address = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = "Address (http, https or mailto)" }, _linkAddress, _linkHint, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, remove } } },
        };
        _linkFlyout.Content = address;
        link.Flyout = _linkFlyout;
        _linkFlyout.Opening += (_, _) =>
        {
            _linkAddress.Text = RichEditAdapter.LinkAt(_rich.Document) ?? "";
            _linkHint.Visibility = Visibility.Collapsed;
        };
        apply.Click += (_, _) => ApplyLink();
        remove.Click += (_, _) =>
        {
            _linkFlyout.Hide();
            Run(() => RichEditAdapter.SetLink(_rich.Document, null));
        };
        _linkAddress.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            ApplyLink();
        };
        _formatBar.PrimaryCommands.Add(link);

        var heading = new AppBarButton { Width = BarButtonWidth, MinWidth = 0, Label = "Style", Icon = new FontIcon { Glyph = "Aa", FontFamily = new FontFamily("Segoe UI"), FontSize = 15 } };
        AutomationProperties.SetName(heading, "Paragraph style");
        ToolTipService.SetToolTip(heading, "Paragraph or heading level");
        var menu = new MenuFlyout();
        AddHeadingItem(menu, "Paragraph", 0);
        for (var level = 1; level <= 4; level++) AddHeadingItem(menu, $"Heading {level}", level);
        heading.Flyout = menu;
        _formatBar.PrimaryCommands.Add(heading);

        AddCommand("\uE8FD", "Bulleted list", () => RichEditAdapter.ToggleList(_rich.Document, TdxListMarker.Bullet));
        AddCommand("\uE9D5", "Numbered list", () => RichEditAdapter.ToggleList(_rich.Document, TdxListMarker.Numbered));
        AddCommand("\u201C", "Quote", () => RichEditAdapter.ToggleQuote(_rich.Document));
        AddCommand("{ }", "Code block", () => RichEditAdapter.ToggleCodeBlock(_rich.Document));
        AddCommand("→", "Indent list item", () => RichEditAdapter.Indent(_rich.Document, 1));
        AddCommand("←", "Outdent list item", () => RichEditAdapter.Indent(_rich.Document, -1));
    }

    private void AddFormat(string glyph, string name, string shortcut, TdxStyle style, Windows.UI.Text.FontWeight? weight,
        Windows.UI.Text.FontStyle? fontStyle, bool underline = false, bool strike = false, bool mono = false)
    {
        IconElement label = style switch
        {
            TdxStyle.Bold => new SymbolIcon(Symbol.Bold),
            TdxStyle.Italic => new SymbolIcon(Symbol.Italic),
            TdxStyle.Underline => new SymbolIcon(Symbol.Underline),
            TdxStyle.Strikethrough => new FontIcon { Glyph = "\uEDE0", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
            _ => new FontIcon { Glyph = glyph, FontSize = 13, FontFamily = new FontFamily("Cascadia Code, Consolas") },
        };
        var button = new AppBarButton { Width = BarButtonWidth, MinWidth = 0, Label = name, Icon = label };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, shortcut.Length == 0 ? name : $"{name} ({shortcut})");
        button.Click += (_, _) => Run(() => RichEditAdapter.ToggleInline(_rich.Document, style));
        _formatBar.PrimaryCommands.Add(button);
    }

    private void AddCommand(string text, string name, Action action)
    {
        var button = new AppBarButton { Width = BarButtonWidth, MinWidth = 0, Label = name, Icon = new FontIcon { Glyph = text, FontSize = 14, FontFamily = new FontFamily(text.Length == 1 && text[0] >= '\uE000' ? "Segoe Fluent Icons, Segoe MDL2 Assets" : "Segoe UI") } };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => Run(action);
        _formatBar.PrimaryCommands.Add(button);
    }

    private void AddHeadingItem(MenuFlyout menu, string text, int level)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => Run(() => RichEditAdapter.SetHeading(_rich.Document, level));
        menu.Items.Add(item);
    }

    /// <summary>Run a formatting command on the box, give the box the keyboard back, and take the change.</summary>
    private void Run(Action command)
    {
        command();
        _rich.Focus(FocusState.Programmatic);
        _debounce.Stop();
        _debounce.Start();
    }

    private void ApplyLink()
    {
        if (Normalize(_linkAddress.Text) is not { } target)
        {
            _linkHint.Visibility = Visibility.Visible;
            return;
        }
        _linkFlyout.Hide();
        Run(() => RichEditAdapter.SetLink(_rich.Document, target, LinkColor()));
    }

    /// <summary>An address typed into the link box; null when it is not an http, https or mailto address.</summary>
    private static Uri? Normalize(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0) return null;
        if (!value.Contains(':', StringComparison.Ordinal) && !value.Contains(' ')) value = value.Contains('@') ? "mailto:" + value : "https://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri : null;
    }

    // MARK: - Names

    private void UpdateNames()
    {
        var name = string.IsNullOrEmpty(EditorName) ? "Text" : EditorName;
        AutomationProperties.SetName(_rich, $"{name}, formatted text");
        AutomationProperties.SetName(_markdown, $"{name}, Markdown");
        var prefix = AutomationPrefix;
        if (string.IsNullOrEmpty(prefix)) return;
        AutomationProperties.SetAutomationId(_rich, prefix + "Rich");
        AutomationProperties.SetAutomationId(_markdown, prefix + "Markdown");
        AutomationProperties.SetAutomationId(_modes, prefix + "Mode");
    }

    private void UpdateHeight(double height)
    {
        _rich.MinHeight = height;
        _markdown.MinHeight = height;
    }

    private void UpdatePlaceholder(string text)
    {
        _rich.PlaceholderText = text;
        _markdown.PlaceholderText = text;
    }
}
