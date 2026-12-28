using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// Hand off (OB-57): one popover that gives any AI what it needs about a task, a project, or a
/// diagram, as one Markdown text. The core writes the text (`get_handoff`, the call the command and
/// MCP make too) and says which parts it has and how long each is. The popover lists them, keeps the
/// ones turned off per kind (`handOffOff.task`, `.project`, `.diagram`), and copies the text or the
/// command that prints it. Nothing is sent anywhere: copying is all it does.
/// </summary>
public sealed class HandOff(MainWindow shell)
{
    private const double PanelWidth = 380;
    private static readonly TimeSpan SaysCopiedFor = TimeSpan.FromMilliseconds(2400);

    private AppModel Model => shell.Model;
    private Flyout? open;
    /// The Hand off buttons that are in the window now, for a shortcut or a menu to open the popover under.
    private readonly List<(Button Button, Func<string?> Id)> bars = [];

    /// The Hand off button of a bar. `id` says what it hands off when pressed.
    public Button Button(Func<string?> id, ButtonKind kind = ButtonKind.Primary, string name = "handoff-button")
    {
        Button button = null!;
        button = Ui.Button("Hand off", () =>
        {
            if (id() is { } wanted) Show(wanted, button);
        }, kind: kind, icon: LineIcon.HandOff).Tip("Hand off to an AI (Ctrl Shift H)").Id(name, "Hand off");
        button.Loaded += (_, _) => bars.Add((button, id));
        button.Unloaded += (_, _) => bars.RemoveAll(bar => bar.Button == button);
        return button;
    }

    /// The button on screen that hands off `id`, if there is one.
    private Button? BarOf(string id) => bars.LastOrDefault(bar => bar.Id() == id && OnScreen(bar.Button)).Button;

    private static bool OnScreen(DependencyObject? node)
    {
        for (; node is not null; node = VisualTreeHelper.GetParent(node)) if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    /// What Ctrl+Shift+H hands off: the selected task, else the open prototype or design page, else the project.
    public string? Selection => Model.SelectedTask is { } task ? Model.Identifier(task)
        : Model.ShowsPrototype && Model.OpenPrototype is { } prototype ? Model.Identifier(prototype)
        : Model.ProjectTab == ProjectTab.Canvas && Model.SelectedProject is not null && Model.OpenCanvasId is { } canvas ? canvas
        : (Model.SelectedProject ?? Model.SpaceProject)?.Key;

    /// Opens the popover for a task (`WEB-7`), a project (`WEB`), a design page (`WEB-C1`; `group` names one diagram of it), or a prototype (`WEB-P3`): under
    /// `anchor`, else under the button on screen that hands off the same, else at the page's top right. `module` names one module of the project.
    public void Show(string id, FrameworkElement? anchor = null, string? module = null, string? group = null)
    {
        open?.Hide();
        if (module is null && group is null) anchor ??= BarOf(id);
        // What was just typed belongs in the text.
        shell.FlushText();
        if (Model.HandOff(id, [], full: false, module, group) is not { } read) return;
        var kind = read.Kind;
        var setting = $"{SettingKey.HandOffOff}.{kind}";
        var except = shell.Settings.String(setting).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        // The designs, asked for again after the core left them out for length.
        var full = false;
        var boxes = new Dictionary<string, CheckBox>();

        var parts = new StackPanel().Id("handoff-parts", "Parts");
        var note = Ui.Small("Linked designs left out to keep it short", Ui.TextSecondary).Margin(16, 6, 16, 0).Id("handoff-note");
        var size = Ui.Small("", Ui.TextSecondary).Id("handoff-words");
        size.VerticalAlignment = VerticalAlignment.Center;
        var preview = new TextBlock
        {
            FontFamily = Ui.Mono,
            FontSize = 12,
            LineHeight = 18,
            Foreground = Ui.TextSecondary,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 3,
            IsTextSelectionEnabled = false,
        }.Id("handoff-preview");
        var tick = new Grid { Width = 16, Height = 16, Children = { Parts.StatusIcon(TaskStatus.Done, 16) } };
        var said = Ui.Text("", 13).Id("handoff-copied");
        var copied = Ui.Row(8, tick, said);
        copied.Visibility = Visibility.Collapsed;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, AreOpenCloseAnimationsEnabled = false };
        // What a copy button says after a press, and how to put its own words back.
        Action? answered = null;
        var quiet = new DispatcherTimer { Interval = SaysCopiedFor };
        quiet.Tick += (_, _) => Rest();

        void Rest()
        {
            quiet.Stop();
            answered?.Invoke();
            answered = null;
            copied.Visibility = Visibility.Collapsed;
            preview.Visibility = Visibility.Visible;
        }

        void Fill()
        {
            if (except.Count > 0 || full) read = Model.HandOff(id, except, full, module, group) ?? read;
            foreach (var part in read.Parts)
            {
                if (!boxes.TryGetValue(part.Key, out var box)) parts.Children.Add(boxes[part.Key] = box = Part(part));
                if (box.IsChecked != part.On) box.IsChecked = part.On;
            }
            note.Visibility = read.LeftOut.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            size.Text = Day.Counted(read.Words, "word");
            preview.Text = read.Preview();
        }

        CheckBox Part(HandOffPart part)
        {
            var words = Day.Counted(part.Words, "word");
            var box = new CheckBox
            {
                Content = Ui.Columns("*,auto", Ui.Text(part.Name, 13), Ui.Small(words)),
                Height = 36,
                MinHeight = 36,
                Padding = new Thickness(8, 0, 0, 0),
                Margin = new Thickness(16, 0, 16, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
            }.Id($"handoff-part-{part.Key}", $"{part.Name}, {words}");
            box.Click += (_, _) =>
            {
                var on = box.IsChecked == true;
                if (on) except.Remove(part.Key);
                else except.Add(part.Key);
                if (part.Key == "designs") full = on;
                shell.Settings.Set(setting, string.Join(',', except.Order(StringComparer.Ordinal)));
                // With nothing off and no more asked for, the text is the first one again.
                if (except.Count == 0 && !full) read = Model.HandOff(id, [], full: false, module, group) ?? read;
                Fill();
            };
            return box;
        }

        Button command = null!, context = null!;
        // The window stays open, so the text can be copied again.
        void Copy(Button pressed, string text, string says)
        {
            Rest();
            Ui.PutOnClipboard(text);
            said.Text = says;
            preview.Visibility = Visibility.Collapsed;
            copied.Visibility = Visibility.Visible;
            Motion.Tick(tick, Theme.Done.Color, Theme.Sunk.Color);
            FrameworkElementAutomationPeer.CreatePeerForElement(said)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, says, "handoff-copied");
            var words = pressed.Content;
            pressed.MinWidth = pressed.ActualWidth;
            pressed.Content = Ui.Row(6, Ui.Icon(LineIcon.Check, 16, pressed == context ? Ui.PageBackground : Ui.TextPrimary), new TextBlock { Text = "Copied", FontWeight = pressed == context ? FontWeights.SemiBold : FontWeights.Normal });
            answered = () => pressed.Content = words;
            quiet.Start();
        }

        command = Ui.Button("Copy command", () => Copy(command, read.Command(except, full), "Command copied. Run it in your terminal."),
            kind: ButtonKind.Second, icon: LineIcon.Terminal).Id("handoff-copy-command");
        context = Ui.Button("Copy context", () => Copy(context, read.Markdown, "Context copied. Paste it into any AI."),
            kind: ButtonKind.Primary, icon: LineIcon.Copy).Id("handoff-copy-context");
        var actions = Ui.Columns("*,auto,auto", size, command, context);
        actions.ColumnSpacing = 8;
        actions.Padding = new Thickness(16, 12, 16, 12);

        var title = Ui.Text($"Hand off {read.Id}", 15, FontWeights.SemiBold).Id("handoff-title");
        title.VerticalAlignment = VerticalAlignment.Center;
        var head = Ui.Column(0,
            Ui.Columns("*,auto", title, Ui.IconButton(LineIcon.Close, "Close", flyout.Hide, "Esc").Id("handoff-close")),
            Ui.Text("Everything an AI needs to start, as one Markdown text.", 13, brush: Ui.TextSecondary, wrap: true));
        head.Padding = new Thickness(16, 14, 16, 10);
        var foot = new Border
        {
            Background = Ui.Sunk,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 10, 10),
            Padding = new Thickness(16, 12, 16, 12),
            Child = new Grid { Children = { preview, copied } },
        };
        var panel = Ui.Column(0, head, parts, note, actions, foot).Width(PanelWidth).Id("handoff-panel", $"Hand off {read.Id}");
        AutomationProperties.SetLandmarkType(panel, AutomationLandmarkType.Custom);

        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, PanelWidth + 2));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Ui.Raised));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Ui.StrongLine));
        flyout.FlyoutPresenterStyle = style;
        flyout.Content = panel;
        flyout.Opened += (_, _) =>
        {
            // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
            Cursors.Watch(panel);
            Motion.PopIn(panel);
            // Copy context has the keyboard: Ctrl+Shift+H, then Return, is all it takes.
            context.Focus(FocusState.Programmatic);
        };
        flyout.Closed += (_, _) =>
        {
            quiet.Stop();
            if (open == flyout) open = null;
        };
        Fill();
        open = flyout;
        if (anchor is { XamlRoot: not null, ActualWidth: > 0 }) flyout.ShowAt(anchor);
        else
        {
            // No button to grow from: the page's top right corner, under the title strip.
            flyout.ShowAt(shell.Overlay, new FlyoutShowOptions
            {
                Position = new Windows.Foundation.Point(Math.Max(shell.Overlay.ActualWidth - 16, PanelWidth), 48),
                Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            });
        }
    }
}
