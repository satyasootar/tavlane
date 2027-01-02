using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace Tavlane.App;

/// <summary>
/// A description field: Markdown text under a toolbar. While it has the focus the text is edited in
/// a <see cref="RichEditBox"/> that holds the Markdown itself with its markers hidden on every line
/// (so what is saved is what is in the box, and a field that is only opened saves nothing new);
/// otherwise the formatted view shows it, with its code panels, checkboxes, and links. What a
/// button or a key does to the text is <see cref="MarkdownEdit"/> in Core; this only applies it.
/// </summary>
public sealed class MarkdownEditor
{
    private const string BodyFont = "Segoe UI Variable Text, Segoe UI";
    private const double BodySize = 14;
    // The box takes its sizes in points and the formatted view in pixels (96 to the inch). Without
    // this the text grew by a third on the click that starts editing.
    private const float Points = 0.75f;
    private const float BulletTab = 12f;
    private const VirtualKey Period = (VirtualKey)190;
    private const MdFormats Blocks = MdFormats.Heading1 | MdFormats.Heading2 | MdFormats.Heading3 | MdFormats.Bullet
        | MdFormats.Numbered | MdFormats.Check | MdFormats.Quote | MdFormats.CodeBlock;

    private readonly MainWindow shell;
    private readonly string name;
    private readonly Grid root = new();
    private readonly Grid surface = new();
    // A click on a button leaves the focus, and so the selection, in the text; Tab reaches the bar
    // and the arrow keys move along it. Buttons that don't fit fold into its More menu by themselves.
    private readonly CommandBar bar = new()
    {
        DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Left,
        Background = Ui.Transparent,
    };
    private readonly List<(AppBarToggleButton Button, MdFormats On)> toggles = new();
    private readonly AppBarToggleButton paragraph;
    private readonly AppBarButton image;
    /// The pictures over the box, each on the room its line keeps free. The box itself holds only their Markdown, hidden.
    private readonly Canvas floats = new();
    private PictureHost? pictures;
    private bool pictured, taking;
    private string floating = "";
    private int lastCaret;
    private readonly RichEditBox box = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        IsSpellCheckEnabled = true,
        DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
        ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
        Padding = new Thickness(10, 8, 10, 8),
    };
    /// Holds the keyboard while the formatted view is made again under it.
    private readonly ContentControl rest = new() { Width = 1, Height = 1, IsTabStop = false, UseSystemFocusVisuals = false, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border preview = new() { Padding = new Thickness(11, 9, 11, 9), CornerRadius = new CornerRadius(4), MinHeight = 34 };
    private readonly List<(string Text, int Start, int Length)> undo = new();
    private readonly List<(string Text, int Start, int Length)> redo = new();
    /// The Markdown being edited; its lines end with \n.
    private string text = "";
    /// The text as it was set and what `text` was then: a field nobody typed in gives back exactly
    /// what it was given (CRLF line ends and all), so opening an item never changes its notes.
    private string given = "", givenText = "";
    /// What the box holds, as last read from it.
    private string shown = "";
    /// What each line of the box was last styled as: only lines that changed are styled again.
    private List<string> styled = new();
    private bool styling;
    private bool editing;
    private bool linking;
    private bool keyDown;
    /// Where a click put the caret inside a line's marker: on a checklist line, the click was on its box.
    private int clickedMarker = -1, clickedCaret = -1;
    private DateTime lastTyping;

    public event Action? Changed;
    public event Action? FocusLost;

    public FrameworkElement Element => root;
    /// True while the text or its toolbar has the focus: the host must not replace the text then.
    public bool IsFocused => editing;

    /// The formatting bar shows only while the field is edited: the task panel, where the text reads
    /// as part of the page until it is clicked.
    public bool ToolbarWhileEditing
    {
        get => toolbarWhileEditing;
        set
        {
            toolbarWhileEditing = value;
            UseDescriptionStyle(plain: true);
            bar.Visibility = !value || editing ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    private bool toolbarWhileEditing;

    /// Puts the caret in the field, for a host's own button. Editing begins as the box gets the focus.
    public void Edit() => box.DispatcherQueue.TryEnqueue(() => box.Focus(FocusState.Programmatic));

    public string Placeholder
    {
        get => box.PlaceholderText;
        set => box.PlaceholderText = value;
    }

    public double MinEditorHeight
    {
        get => box.MinHeight;
        set
        {
            box.MinHeight = value;
            preview.MinHeight = value;
        }
    }

    /// Whose pictures the text can show. Without one a picture's line is text, and none can be added.
    internal PictureHost? Pictures
    {
        get => pictures;
        set
        {
            pictures = value;
            if (value is null) return;
            if (!plain) bar.PrimaryCommands.Add(image);
            // The box would take a dropped file as an object of its own: the field takes it instead.
            box.AllowDrop = false;
            TakeDrops(root);
        }
    }

    /// Picture files dropped on `area` go into this field's text.
    internal void TakeDrops(UIElement area)
    {
        area.AllowDrop = true;
        area.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add picture";
            e.Handled = true;
        };
        area.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var deferral = e.GetDeferral();
            var dropped = e.DataView;
            await AddPictures(host => host.From(dropped));
            deferral.Complete();
        };
    }

    /// The picture on the clipboard, or one picked in the system's dialog, at the caret (the text's end when nobody was in it).
    internal void PastePicture()
    {
        var content = Clipboard.GetContent();
        _ = AddPictures(host => host.From(content));
    }

    internal Task PickPicture() => AddPictures(host => host.FromPicker());

    private async Task AddPictures(Func<PictureHost, Task<IReadOnlyList<string>>> take)
    {
        if (taking || pictures is not { Owner: { } owner } host) return;
        taking = true;
        try
        {
            var names = await take(host);
            if (names.Count == 0 || host.Owner != owner) return;
            var (start, length) = Selection();
            var edit = MarkdownEdit.AddPictures(text, start, length, names);
            if (editing) Apply(edit);
            else SetAtRest(edit);
        }
        catch (Exception error) when (PictureHost.IsFileError(error) || error is InvalidOperationException)
        {
            shell.Model.ErrorMessage = $"The picture can't be added. {error.Message}";
        }
        finally
        {
            taking = false;
        }
    }

    /// An edit while nobody is in the field, saved as if it had been left.
    private void SetAtRest(MdEdit edit)
    {
        Remember(undo, text);
        redo.Clear();
        SetBox(edit.Text, edit.Start, edit.Length);
        ShowMode();
        Changed?.Invoke();
        FocusLost?.Invoke();
    }

    /// Takes one picture out of the text; its host deletes the file.
    internal void RemovePicture(string named)
    {
        var next = Tavlane.Core.Pictures.Without(text, [named]);
        if (next == text) return;
        var edit = new MdEdit(next, Math.Min(Selection().Start, next.Length));
        if (editing) Apply(edit);
        else SetAtRest(edit);
    }

    /// Undo can't bring back a picture whose file was deleted.
    internal void ForgetUndo()
    {
        undo.Clear();
        redo.Clear();
    }

    /// The host's pictures changed: one that was missing may be there.
    internal void RefreshPictures()
    {
        if (!text.Contains("![", StringComparison.Ordinal)) return;
        if (editing) Restyle(all: true);
        else if (text.Length > 0) RenderPreview();
    }

    /// The formatted view shows at most this many lines (0: all), so a long text folded by its host costs no more than a short one.
    public int PreviewLines
    {
        get => previewLines;
        set
        {
            if (previewLines == value) return;
            previewLines = value;
            if (preview.Visibility == Visibility.Visible && preview.Child is not null) RenderPreview();
        }
    }
    private int previewLines;
    /// The formatted view left lines out.
    public bool PreviewIsCut { get; private set; }

    /// A longer text scrolls inside the field while it is edited, which also opens it at once: only what shows is laid out.
    public double MaxEditorHeight { get; set; } = double.PositiveInfinity;

    /// A host's own part of the field, such as its Save: editing goes on while the keyboard is in it.
    public void AddPart(FrameworkElement part)
    {
        hostPart = part;
        part.LostFocus += (_, _) => EndEditingIfLeft();
    }
    private FrameworkElement? hostPart;

    /// Puts Markdown under what is there and the caret at its end, as one step to undo.
    public void Append(string markdown)
    {
        if (!editing)
        {
            editing = true;
            ShowMode();
        }
        var before = text.TrimEnd();
        var next = before.Length == 0 ? markdown : $"{before}\n\n{markdown}";
        Apply(new MdEdit(next, next.Length));
        box.Focus(FocusState.Programmatic);
    }

    private void UseDescriptionStyle(bool plain = false)
    {
        // Plain: the text starts where the page's other text does, and no box shows around it.
        var inset = plain ? new Thickness(0, 4, 0, 4) : new Thickness(16, 12, 16, 12);
        preview.Padding = inset;
        preview.Background = Ui.Transparent;
        box.Padding = inset;
        box.FontSize = BodySize;
        box.BorderThickness = new Thickness(0);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = Ui.Transparent;
            box.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
    }

    /// `plain` is the field of a task's full page: no box at rest and no toolbar; selected text
    /// brings up a small bar beside it.
    public MarkdownEditor(MainWindow shell, bool framedDescription = false, string inputId = "notes-input", string inputName = "Notes", bool plain = false)
    {
        this.shell = shell;
        this.plain = plain;
        if (framedDescription) (inputId, inputName) = ("sheet-description-input", "Description");
        name = inputId.EndsWith("-input", StringComparison.Ordinal) ? inputId[..^"-input".Length] : inputId;
        if (framedDescription || plain) UseDescriptionStyle(plain);
        box.Id(inputId, inputName);

        bar.Id($"{name}-toolbar", $"{inputName} formatting");
        paragraph = Toggle("paragraph", "Paragraph", "Ctrl Alt 0", Letters("¶"), MdFormats.None, () => Run((t, s, l) => MarkdownEdit.Block(t, s, l, MdBlock.Paragraph)));
        Block("heading-1", "Heading 1", "Ctrl Alt 1", Letters("H1"), MdFormats.Heading1, MdBlock.Heading1);
        Block("heading-2", "Heading 2", "Ctrl Alt 2", Letters("H2"), MdFormats.Heading2, MdBlock.Heading2);
        Block("heading-3", "Heading 3", "Ctrl Alt 3", Letters("H3"), MdFormats.Heading3, MdBlock.Heading3);
        bar.PrimaryCommands.Add(new AppBarSeparator());
        Mark("bold", "Bold", "Ctrl B", Ui.Icon("\uE8DD"), MdFormats.Bold, MdMark.Bold);
        Mark("italic", "Italic", "Ctrl I", Ui.Icon("\uE8DB"), MdFormats.Italic, MdMark.Italic);
        Mark("strikethrough", "Strikethrough", "Ctrl Shift X", Ui.Icon("\uEDE0"), MdFormats.Strike, MdMark.Strike);
        bar.PrimaryCommands.Add(new AppBarSeparator());
        Block("bulleted-list", "Bulleted list", "Ctrl Shift 8", Ui.Icon("\uE8FD"), MdFormats.Bullet, MdBlock.Bullet);
        Block("numbered-list", "Numbered list", "Ctrl Shift 7", Letters("1."), MdFormats.Numbered, MdBlock.Numbered);
        Block("checklist", "Checklist", "Ctrl Shift 9", Ui.Icon("\uE9D5"), MdFormats.Check, MdBlock.Check);
        Block("quote", "Quote", "Ctrl Shift .", Letters("\u201C"), MdFormats.Quote, MdBlock.Quote);
        bar.PrimaryCommands.Add(new AppBarSeparator());
        Toggle("link", "Link", "Ctrl Shift K", Ui.Icon("\uE71B"), MdFormats.Link, EditLink);
        image = new AppBarButton { Label = "Image", Icon = Ui.Icon("\uE8B9"), AllowFocusOnInteraction = false }
            .Id($"{name}-format-image", "Add a picture").Tip("Add a picture where the caret is");
        image.Click += (_, _) => _ = PickPicture();
        // As wide as an icon needs, so the panel shows what is used most; these go into More first.
        foreach (var toggle in bar.PrimaryCommands.OfType<AppBarToggleButton>())
        {
            if (toggle.Label is "Paragraph" or "Heading 3" or "Strikethrough" or "Quote") toggle.DynamicOverflowOrder = 1;
        }
        Narrow(false);
        bar.Opening += (_, _) => Narrow(true);
        bar.Closed += (_, _) => Narrow(false);
        More("code", "Inline code", "Ctrl E", (t, s, l) => MarkdownEdit.Mark(t, s, l, MdMark.Code));
        More("code-block", "Code block", "", MarkdownEdit.CodeBlock);
        More("rule", "Horizontal rule", "", MarkdownEdit.Rule);

        surface.Children.Add(preview);
        surface.Children.Add(rest);
        surface.Children.Add(box);
        surface.Children.Add(floats);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        if (!plain) root.Children.Add(bar);
        Grid.SetRow(surface, 1);
        root.Children.Add(surface);

        box.Document.UndoLimit = 0;
        box.TextChanged += (_, _) => SyncText();
        box.SelectionChanged += (_, _) => OnSelectionChanged();
        box.SizeChanged += (_, e) =>
        {
            if (!pictured) return;
            // Another width gives the pictures another height, and so their lines.
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5 && (editing || text.Length == 0)) Restyle();
            PlacePictures();
        };
        // What had the keyboard was taken off the page, and the system hands it to the next control: that is
        // nobody asking to edit. Tab has a direction, a click and the app's own calls another state.
        box.GettingFocus += (_, e) =>
        {
            if (!editing && e.FocusState == FocusState.Keyboard && e.Direction == FocusNavigationDirection.None) e.TryCancel();
        };
        box.GotFocus += (_, _) =>
        {
            keyDown = false;
            if (!editing)
            {
                editing = true;
                ShowMode();
            }
            ShowFormats();
        };
        // The toolbar and its menus are part of the field: editing ends when the focus has left them too.
        box.LostFocus += (_, _) => EndEditingIfLeft();
        bar.LostFocus += (_, _) => EndEditingIfLeft();
        bar.Closed += (_, _) => EndEditingIfLeft();
        box.Paste += (_, e) =>
        {
            e.Handled = true;
            Paste();
        };
        Ui.KeepInWindow(bar, "OverflowPopup");
        bar.Opening += (_, _) =>
        {
            // The More menu scrolls where the window has too little room over and under it.
            var top = bar.TransformToVisual(null).TransformPoint(default).Y;
            if ((Presenter.FindNamedDescendant(bar, "OverflowPopup") as Microsoft.UI.Xaml.Controls.Primitives.Popup)?.Child is { } more && Presenter.FindNamedDescendant(more, "SecondaryItemsControl") is { } list)
                list.MaxHeight = Math.Max(top, bar.XamlRoot.Size.Height - top - bar.ActualHeight) - 8;
        };
        box.ContextFlyout = null;
        Cursors.Menu[box] = Ui.TextMenu(box, Paste);
        box.PreviewKeyDown += OnKeyDown;
        box.PreviewKeyUp += (_, _) =>
        {
            keyDown = false;
            ShowSelectionBar();
        };
        box.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => ShowSelectionBar()), true);
        box.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, _) => ToggleClickedCheck()), true);
        preview.Tapped += (_, e) =>
        {
            if (readOnly || (e.OriginalSource is DependencyObject source && IsInteractive(source))) return;
            BeginEditing(e.GetPosition(box));
        };
        if (!framedDescription && !plain) preview.PointerEntered += (_, _) => preview.Background = toolbarWhileEditing ? Ui.Transparent : Ui.SubtleSecondary;
        preview.PointerExited += (_, _) => preview.Background = Ui.Transparent;
        ShowMode();
    }

    /// The formatted view alone: no field behind it, and its checkboxes don't toggle.
    internal static FrameworkElement ReadOnly(MainWindow shell, string markdown, PictureHost? pictures = null)
    {
        var view = new MarkdownEditor(shell, inputId: "archive-reader-input", inputName: "Description", plain: true) { readOnly = true, pictures = pictures };
        view.box.Visibility = Visibility.Collapsed;
        view.Text = markdown;
        return view.root;
    }

    private bool readOnly;

    public string Text
    {
        get => text == givenText ? given : text;
        set
        {
            var next = value ?? "";
            if (next == Text && (editing || preview.Child is not null)) return;
            given = next;
            text = givenText = next.Replace("\r\n", "\n").Replace('\r', '\n');
            undo.Clear();
            redo.Clear();
            lastCaret = text.Length;
            styling = true;
            try
            {
                box.Document.SetText(TextSetOptions.None, text);
                box.Document.Selection.SetRange(text.Length, text.Length);
            }
            finally
            {
                styling = false;
            }
            shown = BoxText();
            styled.Clear();
            ShowMode();
        }
    }

    public void RefreshTheme()
    {
        if (editing || text.Length == 0) Restyle(all: true);
        else
        {
            styled.Clear();
            RenderPreview();
        }
    }

    private void ShowMode()
    {
        var showsEditor = editing || text.Length == 0;
        if (toolbarWhileEditing) bar.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        box.Opacity = showsEditor ? 1 : 0;
        box.IsHitTestVisible = showsEditor;
        box.IsTabStop = true;
        // Keep the focusable hidden editor from setting the preview's scroll extent.
        box.MaxHeight = showsEditor ? MaxEditorHeight : preview.MinHeight;
        preview.Visibility = showsEditor ? Visibility.Collapsed : Visibility.Visible;
        floats.Visibility = showsEditor ? Visibility.Visible : Visibility.Collapsed;
        PreviewIsCut = false;
        if (!showsEditor) RenderPreview();
        // The box keeps its look while the formatted view is shown.
        else Restyle(all: styled.Count == 0);
        ShowFormats();
    }

    private readonly bool plain;
    private Flyout? selectionBar;

    /// The plain field's formatting: six buttons beside the selected text. It never takes the focus,
    /// and it goes when nothing is selected any more.
    private void ShowSelectionBar()
    {
        if (!plain || !editing) return;
        if (Selection().Length == 0)
        {
            selectionBar?.Hide();
            return;
        }
        if (selectionBar is null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            selectionBar = Motion.Opens(new Flyout { Content = row });
            selectionBar.FlyoutPresenterStyle = Ui.OverlayStyle<FlyoutPresenter>();
            selectionBar.FlyoutPresenterStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0));
            selectionBar.FlyoutPresenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0));
            void Add(string key, string label, string glyph, Action click)
            {
                var button = Ui.IconButton(glyph, label, click).Id($"{name}-select-{key}", label);
                button.AllowFocusOnInteraction = false;
                row.Children.Add(button);
            }
            Add("bold", "Bold", "\uE8DD", () => Run((t, s, l) => MarkdownEdit.Mark(t, s, l, MdMark.Bold)));
            Add("italic", "Italic", "\uE8DB", () => Run((t, s, l) => MarkdownEdit.Mark(t, s, l, MdMark.Italic)));
            Add("code", "Code", "\uE943", () => Run((t, s, l) => MarkdownEdit.Mark(t, s, l, MdMark.Code)));
            Add("link", "Link", "\uE71B", EditLink);
            Add("list", "List", "\uE8FD", () => Run((t, s, l) => MarkdownEdit.Block(t, s, l, MdBlock.Bullet)));
            Add("checklist", "Checklist", "\uE9D5", () => Run((t, s, l) => MarkdownEdit.Block(t, s, l, MdBlock.Check)));
        }
        if (selectionBar.IsOpen) return;
        try
        {
            box.Document.Selection.GetRect(PointOptions.ClientCoordinates, out var rect, out _);
            selectionBar.ShowAt(box, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Position = new Windows.Foundation.Point(rect.X + rect.Width / 2, rect.Y),
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top,
                ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Transient,
            });
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // No layout to ask for the selection's place: no bar this time.
        }
    }

    private void BeginEditing(Windows.Foundation.Point at)
    {
        editing = true;
        ShowMode();
        box.Focus(FocusState.Pointer);
        Select(text.Length, text.Length);
        // Put the caret where the click was, once the box has its full height. The two views lay
        // their lines out alike, not identically (a code block's panel is taller), so it lands near.
        box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!editing) return;
            try
            {
                var caret = Math.Min(box.Document.GetRangeFromPoint(at, PointOptions.ClientCoordinates).StartPosition, text.Length);
                caret = Math.Max(caret, MarkdownEdit.ContentStart(text, caret).ContentStart);
                Select(caret, caret);
                ShowFormats();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // No layout to ask yet: the caret stays at the end.
            }
        });
    }

    private void EndEditingIfLeft() => root.DispatcherQueue.TryEnqueue(() =>
    {
        // An open More menu or link box holds the focus for the field.
        if (bar.IsOpen || linking || Ui.TextMenuIsOpen || FocusIsInside()) return;
        EndEditing();
    });

    /// Shows the text formatted again: the focus left, or the host's Save or Cancel ended it.
    public void EndEditing()
    {
        if (!editing) return;
        editing = false;
        keyDown = false;
        ShowMode();
        FocusLost?.Invoke();
    }

    private bool FocusIsInside()
    {
        if (root.XamlRoot is null) return false;
        for (var node = FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, box) || ReferenceEquals(node, bar) || (hostPart is not null && ReferenceEquals(node, hostPart))) return true;
        }
        return false;
    }

    private static bool IsInteractive(DependencyObject source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or CheckBox) return true;
            if (node is Border { Tag: "preview" }) return false;
        }
        return false;
    }


    private static FontIcon Letters(string letters) => new()
    {
        Glyph = letters,
        FontFamily = new FontFamily(BodyFont),
        FontWeight = FontWeights.SemiBold,
    };

    private AppBarToggleButton Toggle(string key, string label, string shortcut, IconElement icon, MdFormats on, Action click)
    {
        var button = new AppBarToggleButton { Label = label, Icon = icon, AllowFocusOnInteraction = false, KeyboardAcceleratorTextOverride = shortcut }
            .Id($"{name}-format-{key}", label).Tip($"{label} ({shortcut})");
        button.Click += (_, _) => click();
        bar.PrimaryCommands.Add(button);
        if (on != MdFormats.None) toggles.Add((button, on));
        return button;
    }

    /// The bar's buttons are as wide as their icons; in the open More menu they show their names.
    private void Narrow(bool open)
    {
        foreach (var command in bar.PrimaryCommands)
        {
            if (command is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button) button.Width = open && command.IsInOverflow ? double.NaN : 34;
        }
    }

    private void Block(string key, string label, string shortcut, IconElement icon, MdFormats on, MdBlock block) =>
        Toggle(key, label, shortcut, icon, on, () => Run((t, s, l) => MarkdownEdit.Block(t, s, l, block)));

    private void Mark(string key, string label, string shortcut, IconElement icon, MdFormats on, MdMark mark) =>
        Toggle(key, label, shortcut, icon, on, () => Run((t, s, l) => MarkdownEdit.Mark(t, s, l, mark)));

    private void More(string key, string label, string shortcut, Func<string, int, int, MdEdit> edit)
    {
        var button = new AppBarButton { Label = label, KeyboardAcceleratorTextOverride = shortcut }.Id($"{name}-format-{key}", label);
        button.Click += (_, _) => Run(edit);
        bar.SecondaryCommands.Add(button);
    }

    /// A toolbar button: the edit goes on the selection, and the focus goes (back) to the text.
    private void Run(Func<string, int, int, MdEdit> edit)
    {
        if (!editing)
        {
            editing = true;
            ShowMode();
        }
        var (start, length) = Selection();
        Apply(edit(text, start, length));
        box.Focus(FocusState.Programmatic);
    }

    /// The buttons show as on for the formatting the caret is in.
    private void ShowFormats()
    {
        var formats = MdFormats.None;
        if (editing)
        {
            var selection = box.Document.Selection;
            var start = Math.Min(selection.StartPosition, text.Length);
            formats = MarkdownEdit.Formats(text, start, Math.Min(selection.EndPosition, text.Length) - start);
        }
        foreach (var (button, on) in toggles) button.IsChecked = formats.HasFlag(on);
        paragraph.IsChecked = editing && (formats & Blocks) == 0;
    }

    /// A link's address is hidden in the text, so it is typed and changed here.
    private void EditLink()
    {
        if (!editing)
        {
            editing = true;
            ShowMode();
        }
        var (start, length) = Selection();
        var address = new TextBox
        {
            PlaceholderText = "https://",
            Width = 280,
            Text = MarkdownEdit.LinkAt(text, start, length)?.Address ?? "",
        }.Id($"{name}-link-address", "Link address");
        var flyout = Motion.Opens(new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom });
        void Set(string value)
        {
            Apply(MarkdownEdit.Link(text, start, length, value));
            flyout.Hide();
        }
        var apply = Ui.Button("Apply", () => Set(address.Text), accent: true).Id($"{name}-link-apply");
        var remove = Ui.Button("Remove link", () => Set("")).Id($"{name}-link-remove");
        if (address.Text.Length == 0) remove.Visibility = Visibility.Collapsed;
        address.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Set(address.Text);
        };
        var content = Ui.Column(8, address, Ui.Row(8, apply, remove));
        Cursors.Watch(content);
        flyout.Content = content;
        flyout.Closed += (_, _) =>
        {
            linking = false;
            box.Focus(FocusState.Programmatic);
            ShowFormats();
        };
        linking = true;
        // After the More menu, when the button was in it, has closed and given the focus back.
        root.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                // The plain field has no bar: the box opens under the text, in place of the selection's bar.
                selectionBar?.Hide();
                flyout.ShowAt(plain ? box : bar);
            }
            catch (Exception)
            {
                // The bar is not on screen: without this the field would count as focused for good.
                linking = false;
                EndEditingIfLeft();
            }
        });
    }

    /// A click on a checklist line's `[ ]` put the caret in the line's marker: it toggles the box.
    private void ToggleClickedCheck()
    {
        var at = clickedMarker;
        clickedMarker = -1;
        if (at < 0 || MarkdownEdit.CheckAt(text, at) is not { } check) return;
        var (start, length) = Selection();
        Apply(new MdEdit(MarkdownStyler.ToggleCheck(text, check.LineStart, check.CheckIndex), start, length));
    }


    private string BoxText()
    {
        box.Document.GetText(TextGetOptions.None, out var raw);
        if (raw.EndsWith('\r')) raw = raw[..^1];
        return raw.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// The selection, in the text as the box has it now.
    private (int Start, int Length) Selection()
    {
        SyncText();
        var selection = box.Document.Selection;
        var start = Math.Min(selection.StartPosition, text.Length);
        return (start, Math.Min(selection.EndPosition, text.Length) - start);
    }

    /// Sets the selection without it counting as the user moving the caret. `active` is the end that moves.
    private void Select(int anchor, int active)
    {
        styling = true;
        try
        {
            box.Document.Selection.SetRange(anchor, active);
        }
        finally
        {
            styling = false;
        }
    }

    /// Puts new text in the box by replacing only the part that differs, so the rest keeps its
    /// layout and styling, then styles the lines that changed.
    private void SetBox(string value, int start, int length)
    {
        var (from, tail) = Difference(shown, value);
        styling = true;
        try
        {
            if (from < shown.Length - tail || from < value.Length - tail)
            {
                box.Document.GetRange(from, shown.Length - tail).SetText(TextSetOptions.None, value[from..(value.Length - tail)].Replace('\n', '\r'));
            }
            box.Document.Selection.SetRange(start, start + length);
        }
        finally
        {
            styling = false;
        }
        text = value;
        shown = BoxText();
        Restyle(changedFrom: from, changedTo: value.Length - tail);
        ShowFormats();
    }

    /// How two texts differ: the length of what they start with in common, and of what they end with.
    private static (int From, int Tail) Difference(string before, string after)
    {
        var from = 0;
        var limit = Math.Min(before.Length, after.Length);
        while (from < limit && before[from] == after[from]) from++;
        var tail = 0;
        while (tail < limit - from && before[^(tail + 1)] == after[^(tail + 1)]) tail++;
        // Never between the two halves of one character.
        if (from > 0 && char.IsHighSurrogate(before[from - 1])) from--;
        if (tail > 0 && char.IsLowSurrogate(before[^tail])) tail--;
        return (from, tail);
    }

    /// Takes what was typed in the box. Typing moves the caret before the box tells of its new
    /// text, so everything that reads the selection asks for this first.
    private void SyncText()
    {
        if (styling) return;
        var current = BoxText();
        if (current == shown) return;
        var now = DateTime.UtcNow;
        if (undo.Count == 0 || now - lastTyping > TimeSpan.FromSeconds(1)) Remember(undo, text);
        lastTyping = now;
        redo.Clear();
        var (from, tail) = Difference(shown, current);
        text = shown = current;
        var caret = Math.Min(box.Document.Selection.StartPosition, text.Length);
        if (MarkdownEdit.Settle(new MdEdit(text, caret)) is var settled && settled.Text != text) SetBox(settled.Text, settled.Start, 0);
        else Restyle(changedFrom: from, changedTo: current.Length - tail);
        Changed?.Invoke();
    }

    private void OnSelectionChanged()
    {
        if (styling) return;
        SyncText();
        var selection = box.Document.Selection;
        var start = Math.Min(selection.StartPosition, text.Length);
        var end = Math.Min(selection.EndPosition, text.Length);
        // Typed over: the bar beside the selection goes with it, or it would take the next Escape.
        if (start == end) selectionBar?.Hide();
        // The caret on a picture is before it or after it: its Markdown is not a place to type in.
        if (start == end && MarkdownEdit.PictureAt(text, start) is { } line)
        {
            if (start > line.Start && start < line.End)
            {
                start = lastCaret == line.End ? line.Start : line.End;
                Select(start, start);
            }
            lastCaret = start;
            ShowFormats();
            return;
        }
        lastCaret = start;
        // Moving the caret below can itself come back here: only another selection forgets the click.
        if (start != end || start != clickedCaret) clickedMarker = -1;
        // A line's marker is hidden (or, as a number or a checkbox, not text to type in): the caret
        // and a selection inside one line start after it.
        // Not when everything is selected (Ctrl+A): deleting that empties the field, marker and all.
        var (_, contentStart) = MarkdownEdit.ContentStart(text, start);
        var lineEnd = text.IndexOf('\n', start);
        if (start < contentStart && end <= (lineEnd < 0 ? text.Length : lineEnd) && !(start == 0 && end == text.Length && end > contentStart))
        {
            if (start == end && !keyDown) (clickedMarker, clickedCaret) = (start, contentStart);
            end = Math.Max(end, contentStart);
            if (selection.Options.HasFlag(SelectionOptions.StartActive)) Select(end, contentStart);
            else Select(contentStart, end);
        }
        ShowFormats();
    }

    private void Remember(List<(string, int, int)> stack, string value)
    {
        var selection = box.Document.Selection;
        stack.Add((value, Math.Min(selection.StartPosition, value.Length), 0));
        if (stack.Count > 200) stack.RemoveAt(0);
    }

    /// An edit made by a key or a button, as one step to undo.
    private void Apply(MdEdit edit)
    {
        edit = MarkdownEdit.Settle(edit);
        if (edit.Text == text)
        {
            Select(edit.Start, edit.Start + edit.Length);
            ShowFormats();
            return;
        }
        Remember(undo, text);
        redo.Clear();
        lastTyping = DateTime.MinValue;
        SetBox(edit.Text, edit.Start, edit.Length);
        Changed?.Invoke();
    }

    private void Step(List<(string Text, int Start, int Length)> from, List<(string Text, int Start, int Length)> to)
    {
        SyncText();
        if (from.Count == 0) return;
        var (value, start, length) = from[^1];
        from.RemoveAt(from.Count - 1);
        Remember(to, text);
        lastTyping = DateTime.MinValue;
        SetBox(value, Math.Min(start, value.Length), length);
        Changed?.Invoke();
    }

    private async void Paste()
    {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text))
        {
            if (PictureHost.CanTake(content)) PastePicture();
            return;
        }
        var pasted = (await content.GetTextAsync()).Replace("\r\n", "\n").Replace('\r', '\n');
        var (start, length) = Selection();
        Apply(MarkdownEdit.Insert(text, start, length, pasted));
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        keyDown = true;
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var alt = IsDown(VirtualKey.Menu);
        // The text size's keys: the box would take Ctrl with minus for a soft hyphen.
        if (ctrl && !alt && e.Key is (Commands.Plus or Commands.Minus or VirtualKey.Add or VirtualKey.Subtract))
        {
            e.Handled = true;
            shell.StepTextSize(e.Key is Commands.Plus or VirtualKey.Add ? 1 : -1);
            return;
        }
        var (start, length) = Selection();
        MdEdit? edit = null;
        if (!ctrl && !alt)
        {
            // Enter, Backspace, and Delete know about the hidden markers; when they have nothing to
            // add (null), the box does what it always does.
            edit = e.Key switch
            {
                VirtualKey.Enter => MarkdownEdit.Enter(text, start, length),
                VirtualKey.Back => MarkdownEdit.Backspace(text, start, length),
                VirtualKey.Delete when !shift => MarkdownEdit.Delete(text, start, length),
                _ => null,
            };
            if (e.Key == VirtualKey.Left) e.Handled = LeaveLineLeftwards(shift);
        }
        else if (ctrl && alt)
        {
            // AltGr is Ctrl with the right Alt, and types characters: only the left Alt is a shortcut here.
            if (IsDown(VirtualKey.RightMenu)) return;
            MdBlock? block = e.Key switch
            {
                VirtualKey.Number0 => MdBlock.Paragraph,
                VirtualKey.Number1 => MdBlock.Heading1,
                VirtualKey.Number2 => MdBlock.Heading2,
                VirtualKey.Number3 => MdBlock.Heading3,
                _ => null,
            };
            if (block is { } kind) edit = MarkdownEdit.Block(text, start, length, kind);
        }
        else if (ctrl)
        {
            switch (e.Key)
            {
                case VirtualKey.B when !shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Bold);
                    break;
                case VirtualKey.I when !shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Italic);
                    break;
                case VirtualKey.X when shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Strike);
                    break;
                case VirtualKey.E when !shift:
                    edit = MarkdownEdit.Mark(text, start, length, MdMark.Code);
                    break;
                case VirtualKey.Number7 when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Numbered);
                    break;
                case VirtualKey.Number8 when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Bullet);
                    break;
                case VirtualKey.Number9 when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Check);
                    break;
                case Period when shift:
                    edit = MarkdownEdit.Block(text, start, length, MdBlock.Quote);
                    break;
                case VirtualKey.K when shift:
                    EditLink();
                    e.Handled = true;
                    break;
                case VirtualKey.Z when !shift:
                    Step(undo, redo);
                    e.Handled = true;
                    break;
                case VirtualKey.Y:
                case VirtualKey.Z when shift:
                    Step(redo, undo);
                    e.Handled = true;
                    break;
                case VirtualKey.U:
                    e.Handled = true;
                    break;
                case VirtualKey.Left:
                    e.Handled = LeaveLineLeftwards(shift);
                    break;
            }
        }
        if (edit is not { } change) return;
        Apply(change);
        e.Handled = true;
    }

    /// Left from the start of a line's text goes to the end of the line above: the marker in
    /// between is not a place for the caret, and without this the caret would stop at it.
    private bool LeaveLineLeftwards(bool extend)
    {
        var selection = box.Document.Selection;
        var start = Math.Min(selection.StartPosition, text.Length);
        var end = Math.Min(selection.EndPosition, text.Length);
        // With a selection, only Shift+Left at its moving start end is this case.
        if (start != end && !(extend && selection.Options.HasFlag(SelectionOptions.StartActive))) return false;
        var (lineStart, contentStart) = MarkdownEdit.ContentStart(text, start);
        if (start > contentStart || contentStart == lineStart || lineStart == 0) return false;
        Select(extend ? end : lineStart - 1, lineStart - 1);
        ShowFormats();
        return true;
    }


    private static Color ColorOf(MdColor color) => color switch
    {
        MdColor.Secondary => ((SolidColorBrush)Ui.TextSecondary).Color,
        MdColor.Tertiary => ((SolidColorBrush)Ui.TextTertiary).Color,
        MdColor.Accent or MdColor.Link => ((SolidColorBrush)Ui.AccentText).Color,
        _ => Ui.Hex(CodeColors.Hex(color, Ui.IsDark)),
    };

    internal static Brush BrushOf(MdColor color) => Ui.Solid(ColorOf(color));

    /// Styles the box's lines from the Markdown in them, with every marker hidden. A line is styled
    /// again only when it changed (its text, or whether it is in a code block), or all of them are.
    /// `changedFrom` to `changedTo` is where the text was changed, when that is known.
    private void Restyle(bool all = false, int changedFrom = -1, int changedTo = -1)
    {
        var result = MarkdownStyler.Style(text, null);
        var lines = result.Lines;
        pictured |= pictures is not null && lines.Any(line => line.Picture is not null);
        var keys = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            // Its line gets its real height once the picture is read, whenever that is.
            if (line.Picture is { } unread) pictures?.Of(unread).WhenRead(() => Restyle());
            keys.Add($"{line.CodeBlock > 0}|{line.IsFence}|{line.Language}|{line.Start == 0}|{(line.Picture is { } shows && pictures is not null ? PictureSize(shows) : default).Height}|{text.AsSpan(line.Start, line.Length)}");
        }
        var first = 0;
        var same = 0;
        if (!all && styled.Count > 0)
        {
            var limit = Math.Min(keys.Count, styled.Count);
            while (first < limit && keys[first] == styled[first]) first++;
            while (same < limit - first && keys[^(same + 1)] == styled[^(same + 1)]) same++;
        }
        styled = keys;
        var last = keys.Count - same;
        if (first >= last) (first, last) = (keys.Count, 0);
        // And the lines the change itself was in: among lines that read the same, the new
        // characters can be in another one than the comparison above picks.
        for (var index = 0; changedFrom >= 0 && index < lines.Count; index++)
        {
            if (lines[index].Start > changedTo || lines[index].Start + lines[index].Length < changedFrom) continue;
            (first, last) = (Math.Min(first, index), Math.Max(last, index + 1));
        }
        if (first >= last) return;

        // Each line's spans: the styler gives them in the order of the lines.
        var spans = new List<MdSpan>[lines.Count];
        var next = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            spans[index] = new List<MdSpan>();
            var limit = index + 1 < lines.Count ? lines[index + 1].Start : int.MaxValue;
            while (next < result.Spans.Count && result.Spans[next].Start < limit) spans[index].Add(result.Spans[next++]);
        }

        var document = box.Document;
        styling = true;
        try
        {
            document.BatchDisplayUpdates();
            try
            {
                // The plain look goes on a whole text at once: on each line it took seconds for a long one.
                var whole = first == 0 && last == lines.Count;
                if (whole) StylePlain(document.GetRange(0, text.Length + 1));
                for (var index = first; index < last; index++) StyleLine(document, lines[index], spans[index], isPlain: whole);
            }
            finally
            {
                document.ApplyDisplayUpdates();
            }
            for (var index = first; index < last; index++) ApplyHangingIndent(document, lines[index]);
        }
        finally
        {
            styling = false;
        }
        // Once the box has laid its new lines out.
        if (pictured) box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PlacePictures);
    }

    /// As the formatted view draws it, with the line around it (1 px a side), so nothing moves as editing begins.
    private Windows.Foundation.Size PictureSize(string named)
    {
        var size = pictures!.Of(named).In(Math.Max(80, box.ActualWidth - box.Padding.Left - box.Padding.Right - 2));
        return new(size.Width + 2, size.Height + 2);
    }

    /// Puts each picture on the room its line has in the box.
    private void PlacePictures()
    {
        if (pictures is null || floats.Visibility == Visibility.Collapsed) return;
        try
        {
            var lines = MarkdownStyler.Style(text, null).Lines.Where(line => line.Picture is not null).ToList();
            var wanted = string.Join('|', lines.Select(line => $"{line.Picture}{pictures.Of(line.Picture!).IsRead}")) + Ui.IsDark;
            if (wanted != floating)
            {
                floating = wanted;
                floats.Children.Clear();
                foreach (var line in lines)
                {
                    floats.Children.Add(pictures.View(line.Picture!, line.PictureSays));
                }
            }
            for (var index = 0; index < lines.Count; index++)
            {
                var size = PictureSize(lines[index].Picture!);
                box.Document.GetRange(lines[index].Start, lines[index].Start).GetRect(PointOptions.ClientCoordinates, out var at, out _);
                var view = (FrameworkElement)floats.Children[index];
                (view.Width, view.Height) = (size.Width, size.Height);
                Canvas.SetLeft(view, box.Padding.Left);
                Canvas.SetTop(view, at.Bottom - size.Height - PictureGap - LineGap);
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // No layout to ask yet: the box's next size places them.
        }
    }

    /// Between a picture and the line under it.
    private const double PictureGap = 6;

    /// Between two lines of the formatted view.
    private const double LineGap = 2;

    private static void StylePlain(ITextRange range)
    {
        var format = range.CharacterFormat;
        format.Name = BodyFont;
        format.Size = (float)BodySize * Points;
        format.Bold = FormatEffect.Off;
        format.Italic = FormatEffect.Off;
        format.Strikethrough = FormatEffect.Off;
        format.Hidden = FormatEffect.Off;
        format.Underline = UnderlineType.None;
        format.ForegroundColor = Ui.TextPrimaryColor;
        format.BackgroundColor = Microsoft.UI.Colors.Transparent;
        var paragraph = range.ParagraphFormat;
        paragraph.SpaceBefore = 0;
        paragraph.SpaceAfter = 2 * Points;
        paragraph.ListType = MarkerType.None;
        paragraph.SetIndents(0, 0, 0);
    }

    private void StyleLine(RichEditTextDocument document, MdLine line, List<MdSpan> spans, bool isPlain)
    {
        if (isPlain && !pictured && spans.Count == 0 && line is { HeadingLevel: 0, CodeBlock: 0, IsQuote: false, IsRule: false, Symbol: MdSymbol.None }) return;
        var end = line.Start + line.Length;
        // With its paragraph mark, so an empty line has the right height and what is typed at its
        // end starts from plain text.
        var whole = document.GetRange(line.Start, Math.Min(end + 1, text.Length + 1));
        if (!isPlain) StylePlain(whole);
        if (pictured)
        {
            // A picture's line is as tall as the picture that lies on it.
            if (line.Picture is { } shows) whole.ParagraphFormat.SetLineSpacing(LineSpacingRule.Exactly, (float)(PictureSize(shows).Height + 2 * (PictureGap + LineGap)) * Points);
            else whole.ParagraphFormat.SetLineSpacing(LineSpacingRule.Single, 0);
        }
        // Opaque grays: the rich edit control drops a color's alpha, so a faint black drew as
        // solid black in the light theme and a faint white as nothing in the dark one.
        var codeBackground = Ui.Hex(CodeColors.Shade(Ui.IsDark));

        var range = document.GetRange(line.Start, end);
        if (line.HeadingLevel > 0)
        {
            whole.CharacterFormat.Size = (float)MarkdownStyler.HeadingSizes[line.HeadingLevel - 1] * Points;
            whole.CharacterFormat.Weight = 600;
            whole.ParagraphFormat.SpaceBefore = line.Start == 0 ? 0 : 6 * Points;
            whole.ParagraphFormat.SpaceAfter = 4 * Points;
        }
        if (line.CodeBlock > 0)
        {
            whole.CharacterFormat.Name = Ui.MonoFont;
            whole.CharacterFormat.Size = 13 * Points;
            if (line.Length > 0) range.CharacterFormat.BackgroundColor = codeBackground;
        }
        if (line.IsQuote) range.CharacterFormat.ForegroundColor = ((SolidColorBrush)Ui.TextSecondary).Color;
        if (line.IsRule) range.CharacterFormat.ForegroundColor = ((SolidColorBrush)Ui.TextTertiary).Color;
        if (line.Symbol != MdSymbol.None)
        {
            var marker = document.GetRange(line.Start, line.Start + line.SymbolLength);
            marker.CharacterFormat.ForegroundColor = ((SolidColorBrush)Ui.AccentText).Color;
            marker.CharacterFormat.Bold = FormatEffect.On;
        }
        foreach (var span in spans)
        {
            if (span.Length <= 0) continue;
            var character = document.GetRange(span.Start, span.Start + span.Length).CharacterFormat;
            // A code block's ``` lines stay in sight while editing: they are how the block is seen and removed.
            if (span.Style.HasFlag(MdStyle.Hidden) && !line.IsFence && (line.Picture is null || pictures is not null)) character.Hidden = FormatEffect.On;
            if (span.Style.HasFlag(MdStyle.Bold)) character.Weight = 600;
            if (span.Style.HasFlag(MdStyle.Italic)) character.Italic = FormatEffect.On;
            if (span.Style.HasFlag(MdStyle.Strike)) character.Strikethrough = FormatEffect.On;
            if (span.Style.HasFlag(MdStyle.Code))
            {
                character.Name = Ui.MonoFont;
                character.Size = 13 * Points;
                character.BackgroundColor = codeBackground;
                character.ForegroundColor = ColorOf(MdColor.Pink);
            }
            if (span.Style.HasFlag(MdStyle.Mono)) character.Name = Ui.MonoFont;
            if (span.Style.HasFlag(MdStyle.Small)) character.Size = 11 * Points;
            if (span.Color is { } color) character.ForegroundColor = ColorOf(color);
            if (span.Link is not null) character.Underline = UnderlineType.Single;
        }
        // The styler hides a list marker (the Mac app draws a bullet or a box in its place). Here
        // the box draws the bullet itself, and a checklist keeps its [ ], which a click toggles.
        if (line.Symbol == MdSymbol.Bullet)
        {
            document.GetRange(line.Start, line.Start + line.SymbolLength).CharacterFormat.Hidden = FormatEffect.On;
            var indent = text.Substring(line.Start, line.Length).TakeWhile(char.IsWhiteSpace).Count();
            range.ParagraphFormat.ListType = MarkerType.Bullet;
            range.ParagraphFormat.ListTab = BulletTab;
            range.ParagraphFormat.SetIndents(-BulletTab, indent * 6 * Points + 3 + BulletTab, 0);
        }
        else if (line.CheckIndex >= 0)
        {
            var mark = document.GetRange(line.Start + line.CheckIndex - 1, line.Start + line.SymbolLength);
            mark.CharacterFormat.Hidden = FormatEffect.Off;
            mark.CharacterFormat.Name = Ui.MonoFont;
            mark.CharacterFormat.Weight = 400;
        }
    }


    private void RenderPreview()
    {
        var result = MarkdownStyler.Style(text, null);
        var column = new StackPanel { Spacing = LineGap };
        var lines = result.Lines;
        PreviewIsCut = false;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (previewLines > 0 && column.Children.Count >= previewLines)
            {
                PreviewIsCut = true;
                break;
            }
            if (line.CodeBlock > 0)
            {
                var block = line.CodeBlock;
                var codeLines = new List<MdLine>();
                var language = line.Language;
                while (index < lines.Count && lines[index].CodeBlock == block)
                {
                    if (!lines[index].IsFence) codeLines.Add(lines[index]);
                    else if (lines[index].Language.Length > 0) language = lines[index].Language;
                    index++;
                }
                index--;
                column.Children.Add(CodePanel(result, codeLines, language, result.CodeBlocks.GetValueOrDefault(block, "")));
                continue;
            }
            if (line.Picture is { } shows && pictures is not null)
            {
                column.Children.Add(pictures.View(shows, line.PictureSays).Margin(0, PictureGap, 0, PictureGap));
                continue;
            }
            if (line.IsRule)
            {
                column.Children.Add(new Border { Height = 1, Background = Ui.Divider, Margin = new Thickness(0, 8, 0, 8) });
                continue;
            }
            column.Children.Add(LineView(result, line, line.Start == 0));
        }
        preview.Tag = "preview";
        KeepFocus(column);
        preview.Child = column;
        preview.Background = Ui.Transparent;
    }

    /// <summary>
    /// The formatted view is about to be replaced by `next`. With a checkbox or a link of it focused, the
    /// system would hand the keyboard to the box behind it, which begins editing and scrolls to the
    /// text's end. It rests beside the view instead, and a checkbox gets it back as the new view loads.
    /// </summary>
    private void KeepFocus(StackPanel next)
    {
        if (editing || preview.Child is null || root.XamlRoot is null) return;
        var focused = FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject;
        var check = focused as CheckBox;
        if (focused is Hyperlink link) focused = link.ContentStart.VisualParent;
        while (focused is not null && !ReferenceEquals(focused, preview)) focused = VisualTreeHelper.GetParent(focused);
        if (focused is null) return;
        var state = check?.FocusState ?? FocusState.Programmatic;
        var index = check is null ? -1 : Checks(preview.Child).IndexOf(check);
        rest.IsTabStop = true;
        rest.Focus(FocusState.Programmatic);
        next.Loaded += (_, _) =>
        {
            if (index >= 0 && rest.FocusState != FocusState.Unfocused) Checks(next).ElementAtOrDefault(index)?.Focus(state == FocusState.Unfocused ? FocusState.Programmatic : state);
            rest.IsTabStop = false;
        };
    }

    private static List<CheckBox> Checks(DependencyObject under)
    {
        var found = new List<CheckBox>();
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(under); index++)
        {
            var child = VisualTreeHelper.GetChild(under, index);
            if (child is CheckBox check) found.Add(check);
            else found.AddRange(Checks(child));
        }
        return found;
    }

    private FrameworkElement LineView(MdResult result, MdLine line, bool first)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = BodySize, Foreground = line.IsQuote ? Ui.TextSecondary : Ui.TextPrimary };
        if (line.HeadingLevel > 0)
        {
            block.FontSize = MarkdownStyler.HeadingSizes[line.HeadingLevel - 1];
            block.FontWeight = FontWeights.SemiBold;
            block.Margin = new Thickness(0, first ? 0 : 6, 0, 2);
        }
        var from = line.Start + (line.Symbol != MdSymbol.None ? line.SymbolLength : line.IsNumbered ? line.HangLength : 0);
        AddRuns(block.Inlines, result, from, line.Start + line.Length);
        if (line.Length == 0) block.Text = " ";
        if (line.Picture is not null) block.Text = text.Substring(line.Start, line.Length);
        if (line.Symbol == MdSymbol.Checked) block.Foreground = Ui.TextSecondary;

        FrameworkElement content = block;
        if (line.Symbol is MdSymbol.Bullet)
        {
            var indent = text.Substring(line.Start, line.Length).TakeWhile(char.IsWhiteSpace).Count();
            content = Ui.Columns("auto,*", Ui.Text("•", BodySize, FontWeights.Bold, Ui.TextSecondary).Align(HorizontalAlignment.Left, VerticalAlignment.Top).Margin(indent * 6 + 4, 0, 10, 0), block);
        }
        else if (line.IsNumbered)
        {
            var rawPrefix = text.Substring(line.Start, line.HangLength);
            var indent = rawPrefix.TakeWhile(char.IsWhiteSpace).Count();
            var marker = rawPrefix.Trim();
            content = Ui.Columns("auto,*", Ui.Text(marker, BodySize, null, Ui.TextSecondary).Align(HorizontalAlignment.Left, VerticalAlignment.Top).Margin(indent * 6, 0, 6, 0), block);
        }
        else if (line.Symbol is MdSymbol.Unchecked or MdSymbol.Checked)
        {
            var indent = text.Substring(line.Start, line.Length).TakeWhile(char.IsWhiteSpace).Count();
            var check = new CheckBox
            {
                IsChecked = line.Symbol == MdSymbol.Checked,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                // With no MinHeight the box is 20 px, one line of text: the same margin keeps the two level.
                Margin = new Thickness(indent * 6, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = !readOnly,
                IsTabStop = !readOnly,
            }.Id($"notes-check-{line.Start}");
            block.Margin = new Thickness(0, 2, 0, 2);
            var start = line.Start;
            var checkIndex = line.CheckIndex;
            check.Click += (_, _) =>
            {
                var toggled = MarkdownStyler.ToggleCheck(text, start, checkIndex);
                SetBox(toggled, toggled.Length, 0);
                RenderPreview();
                Changed?.Invoke();
                FocusLost?.Invoke();
            };
            content = Ui.Columns("auto,*", check, block);
        }
        if (line.IsQuote)
        {
            return new Border
            {
                Child = content,
                BorderBrush = Ui.ControlStrong,
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(10, 2, 0, 2),
                Margin = new Thickness(0, 2, 0, 2),
            };
        }
        return content;
    }

    /// A numbered item, a checklist item, and a quote hang their wrapped lines under their text.
    private void ApplyHangingIndent(RichEditTextDocument document, MdLine line)
    {
        if (line.HangLength <= 0 || line.Symbol == MdSymbol.Bullet) return;
        var markerWidth = HangingIndentPoints(document, line);
        var range = document.GetRange(line.Start, line.Start + line.Length);
        if (line.IsQuote) range.ParagraphFormat.SetIndents(0, markerWidth, 0);
        else range.ParagraphFormat.SetIndents(-markerWidth, markerWidth, 0);
    }

    private float HangingIndentPoints(RichEditTextDocument document, MdLine line)
    {
        var scale = (float)(BodySize / 14.0);
        if (line.IsQuote) return 12f * scale;
        var end = Math.Min(line.Start + line.HangLength, text.Length);
        if (editing && box.ActualWidth > 0 && end > line.Start)
        {
            try
            {
                var startRange = document.GetRange(line.Start, line.Start);
                var endRange = document.GetRange(end, end);
                startRange.GetRect(PointOptions.ClientCoordinates, out var startRect, out _);
                endRange.GetRect(PointOptions.ClientCoordinates, out var endRect, out _);
                var measuredDips = endRect.X - startRect.X;
                if (measuredDips > 1.0 && Math.Abs(endRect.Y - startRect.Y) < BodySize)
                {
                    return (float)(measuredDips * 72.0 / 96.0);
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // RichEditBox can throw before first layout; fall back to scaled character widths.
            }
        }
        var prefix = text.Substring(line.Start, Math.Min(line.HangLength, text.Length - line.Start));
        float width = 0f;
        foreach (var ch in prefix)
        {
            width += ch switch
            {
                '\t' => 14f,
                ' ' => 3.5f,
                '.' or ')' or '-' or '*' or '+' or '[' or ']' => 4.5f,
                _ => 6.5f,
            };
        }
        return Math.Max(width * scale, 12f * scale);
    }

    private void AddRuns(InlineCollection inlines, MdResult result, int from, int to)
    {
        if (to <= from) return;
        var styles = new MdStyle[to - from];
        var colors = new MdColor?[to - from];
        var links = new string?[to - from];
        foreach (var span in result.Spans)
        {
            var start = Math.Max(span.Start, from);
            var end = Math.Min(span.Start + span.Length, to);
            for (var i = start; i < end; i++)
            {
                styles[i - from] |= span.Style;
                if (span.Color is not null) colors[i - from] = span.Color;
                if (span.Link is not null) links[i - from] = span.Link;
            }
        }
        var position = from;
        while (position < to)
        {
            var style = styles[position - from];
            var color = colors[position - from];
            var link = links[position - from];
            var end = position + 1;
            while (end < to && styles[end - from] == style && colors[end - from] == color && links[end - from] == link) end++;
            if (!style.HasFlag(MdStyle.Hidden))
            {
                var run = new Run { Text = text[position..end] };
                if (style.HasFlag(MdStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
                if (style.HasFlag(MdStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (style.HasFlag(MdStyle.Strike)) run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
                if (style.HasFlag(MdStyle.Code) || style.HasFlag(MdStyle.Mono))
                {
                    run.FontFamily = Ui.Mono;
                    run.FontSize = 13;
                    if (style.HasFlag(MdStyle.Code) && color is null) run.Foreground = BrushOf(MdColor.Pink);
                }
                if (style.HasFlag(MdStyle.Small)) run.FontSize = 11;
                if (color is { } value) run.Foreground = BrushOf(value);
                if (link is not null && Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    var hyperlink = new Hyperlink { NavigateUri = uri };
                    hyperlink.Inlines.Add(run);
                    inlines.Add(hyperlink);
                }
                else
                {
                    inlines.Add(run);
                }
            }
            position = end;
        }
    }

    private FrameworkElement CodePanel(MdResult result, List<MdLine> lines, string language, string code)
    {
        var body = new StackPanel();
        foreach (var line in lines)
        {
            var block = new TextBlock { FontFamily = Ui.Mono, FontSize = 13, Foreground = Ui.TextPrimary, TextWrapping = TextWrapping.Wrap };
            AddRuns(block.Inlines, result, line.Start, line.Start + line.Length);
            if (line.Length == 0) block.Text = " ";
            body.Children.Add(block);
        }
        var copy = new Button
        {
            Content = Ui.Row(6, Ui.Icon("", 12), Ui.Text("Copy", 12)),
            Padding = new Thickness(8, 3, 8, 3),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
        }.Tip("Copy code").Id("notes-copy-code");
        copy.Click += async (_, _) =>
        {
            Ui.PutOnClipboard(code);
            copy.Content = Ui.Row(6, Ui.Icon("", 12), Ui.Text("Copied", 12));
            await Task.Delay(1500);
            copy.Content = Ui.Row(6, Ui.Icon("", 12), Ui.Text("Copy", 12));
        };
        // The language in the secondary text color: the tertiary one is 4.0 to 1 on the shading in dark and 3.2 in light.
        var header = Ui.Columns("*,auto", Ui.Caption(language.Length == 0 ? "code" : language).Align(vertical: VerticalAlignment.Center), copy);
        return new Border
        {
            Child = Ui.Column(4, header, body),
            // The shading the field has while it is edited, not a faint white or black over whatever
            // the field is on: the code's colors are checked against this one (`CodeColors`).
            Background = Ui.HexBrush(CodeColors.Shade(Ui.IsDark)),
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(MarkdownStyler.CodePadding, 6, 6, MarkdownStyler.CodePadding),
            Margin = new Thickness(0, 4, 0, 4),
        };
    }
}
