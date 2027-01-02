using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

public static class Dialogs
{
    /// <summary>
    /// The one question before something that can't be undone: 380 px, what goes with it, and buttons
    /// that name the action. The keyboard starts at Cancel. `instead` is a milder way out, at the left.
    /// </summary>
    public static ContentDialog Confirmation(string title, string message, string confirm, bool destructive, Action act, (string Title, Action Act)? instead = null)
    {
        var dialog = Popover(title, "confirmation");
        Button Choice(string text, string id, ButtonKind kind, Action? then) => Ui.Button(text, () =>
        {
            dialog.Hide();
            then?.Invoke();
        }, kind: kind).Id(id, text);
        var cancel = Choice("Cancel", "confirmation-cancel", ButtonKind.Second, null);
        var go = Choice(confirm, "confirmation-confirm", destructive ? ButtonKind.Danger : ButtonKind.Primary, act);
        FrameworkElement milder = instead is { } other ? Choice(other.Title, "confirmation-instead", ButtonKind.Quiet, other.Act).Margin(-9, 0, 0, 0) : new Border();
        dialog.Content = Ui.Column(18, Ui.Text(message, 13, null, Ui.TextSecondary, wrap: true),
            Ui.Columns("auto,*,auto,auto", milder, new Border(), cancel.Margin(0, 0, 8, 0), go));
        var first = destructive ? cancel : go;
        first.Loaded += (_, _) => first.Focus(FocusState.Programmatic);
        return dialog;
    }

    /// A dialog that looks like a popover: 380 px, a 15 px title with a cross at its right, no row
    /// of buttons of its own. One that needs an answer (`asks`) has no cross.
    public static ContentDialog Popover(string title, string id, double width = 380, bool asks = false)
    {
        width = Math.Min(width, Ui.WindowWidth - 24);
        var dialog = new ContentDialog().Id(id, title);
        var close = asks ? null : Ui.IconButton(LineIcon.Close, "Close", dialog.Hide).Id($"{id}-close", "Close").Margin(8, -4, -6, -4);
        var head = Ui.Columns("*,auto", Ui.Text(title, 15, FontWeights.SemiBold, null, wrap: true), close);
        head.Width = width - 42;
        dialog.Title = head;
        dialog.Resources["ContentDialogMinWidth"] = dialog.Resources["ContentDialogMaxWidth"] = width;
        dialog.Resources["ContentDialogPadding"] = new Thickness(20);
        dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0, 0, 0, 6);
        return dialog;
    }

    public static Style DangerButtonStyle()
    {
        var style = new Style(typeof(Button)) { BasedOn = (Style)Application.Current.Resources["AccentButtonStyle"] };
        style.Setters.Add(new Setter(Control.BackgroundProperty, Ui.Late));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Ui.PageBackground));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Ui.Late));
        return style;
    }

    /// <summary>
    /// You and an agent changed the same text: both, with yours chosen. It closes only with a choice,
    /// since only one of them is kept.
    /// </summary>
    public static ContentDialog PickText(MainWindow shell, OpenConflict conflict)
    {
        var (model, text) = (shell.Model, conflict.Text);
        var actor = model.ActorTitle(text.Actor);
        var dialog = Popover($"{actor} changed this while you typed", "conflict", asks: true);
        var (mine, picked) = (true, false);
        dialog.Closing += (_, e) => e.Cancel = !picked;
        var keep = Ui.Button("Keep mine", () =>
        {
            picked = true;
            dialog.Hide();
            model.Pick(conflict, mine);
        }, kind: ButtonKind.Primary).Id("conflict-keep");
        Button Version(string who, string words, string id, bool isMine)
        {
            var body = Ui.Text(words.Length == 0 ? "Empty" : words, 13, null, words.Length == 0 ? Ui.TextTertiary : null, wrap: true);
            var button = Ui.Subtle(Ui.Column(2, Ui.Small(who), new ScrollViewer { Content = body, MaxHeight = 140 }), () =>
            {
                mine = isMine;
                Dress();
            }).Id(id, $"{who}: {words}");
            button.Padding = new Thickness(12, 9, 12, 9);
            button.CornerRadius = new CornerRadius(8);
            button.BorderThickness = new Thickness(1);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            return button;
        }
        Button yours = null!, theirs = null!;
        yours = Version("Yours", text.Mine, "conflict-mine", true);
        theirs = Version(text.At > 0 ? $"{actor}, {Day.Relative(text.At)}" : actor, text.Theirs, "conflict-theirs", false);
        void Dress()
        {
            (yours.BorderBrush, theirs.BorderBrush) = mine ? (Ui.TextPrimary, Ui.Line) : (Ui.Line, Ui.TextPrimary);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(yours, mine ? "Chosen" : "");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(theirs, mine ? "" : "Chosen");
            var label = mine ? "Keep mine" : "Keep theirs";
            ((TextBlock)keep.Content).Text = label;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(keep, label);
        }
        Dress();
        Button copy = null!;
        copy = Ui.Button("Copy both", () =>
        {
            shell.PutOnClipboard($"{text.Mine}\n\n{text.Theirs}");
            ((TextBlock)copy.Content).Text = "Both versions copied";
        }, kind: ButtonKind.Quiet).Id("conflict-copy");
        dialog.Content = Ui.Column(8,
            Ui.Text($"{conflict.FieldTitle} of {model.Identifier(conflict.Task)}. Both versions are kept until you pick one.", 13, null, Ui.TextSecondary, wrap: true),
            yours.Margin(0, 6, 0, 0), theirs, Ui.Columns("*,auto,auto", new Border(), copy.Margin(0, 0, 8, 0), keep).Margin(0, 6, 0, 0));
        keep.Loaded += (_, _) => keep.Focus(FocusState.Programmatic);
        return dialog;
    }

    public static ContentDialog RenameLane(MainWindow shell, Lane lane)
    {
        var name = new TextBox { Text = lane.Name }.Id("rename-lane-name", "Column name");
        var dialog = Popover("Rename column", "rename-lane");
        void Rename()
        {
            if (name.Text.Trim().Length == 0)
            {
                Missing(name, "Write a name first.");
                return;
            }
            dialog.Hide();
            shell.Model.RenameLane(lane, name.Text);
        }
        dialog.Content = Ui.Column(16, name.Margin(0, 6, 0, 0),
            Ui.Row(8, Ui.Button("Cancel", dialog.Hide, kind: ButtonKind.Quiet), Ui.Button("Rename", Rename, kind: ButtonKind.Primary).Id("rename-lane-save")).Align(HorizontalAlignment.Right));
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Rename();
        };
        name.Loaded += (_, _) =>
        {
            name.Focus(FocusState.Programmatic);
            name.SelectAll();
        };
        return dialog;
    }

    public enum Deleting { No, Yes, ExportFirst }

    /// A project goes with everything in it (`goes`: "14 tasks go"), and nothing brings it back, so its key is asked for.
    public static async Task<Deleting> DeleteProject(MainWindow shell, string name, string key, string goes, string id, bool canExport = false)
    {
        var answer = Deleting.No;
        var dialog = Popover($"Delete {name}?", $"{id}-dialog", 440);
        var field = new TextBox { InputScope = Ui.NoSuggestions(), PlaceholderText = key, CharacterCasing = CharacterCasing.Upper }.Id($"{id}-key", $"Type {key} to confirm");
        bool Agreed() => field.Text.Trim().Equals(key, StringComparison.OrdinalIgnoreCase);
        var delete = Ui.Button("Delete project", Delete, kind: ButtonKind.Danger).Id($"{id}-confirm");
        void Delete()
        {
            if (!Agreed())
            {
                Missing(field, $"Type {key} to delete it.");
                return;
            }
            answer = Deleting.Yes;
            dialog.Hide();
        }
        void Shows() => delete.Opacity = Agreed() ? 1 : 0.45;
        Shows();
        field.TextChanged += (_, _) => Shows();
        field.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Delete();
        };
        field.Loaded += (_, _) => field.Focus(FocusState.Programmatic);
        var says = Ui.Text("", 13, null, Ui.TextSecondary, wrap: true);
        says.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{goes} with it. This cannot be undone. Type " });
        says.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = key, FontWeight = FontWeights.SemiBold, Foreground = Ui.TextPrimary });
        says.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " to confirm." });
        dialog.Content = Ui.Column(14, says, field, Ui.Columns("auto,*,auto,auto",
            !canExport ? null : Ui.Button("Export first", () =>
            {
                answer = Deleting.ExportFirst;
                dialog.Hide();
            }, kind: ButtonKind.Quiet).Id($"{id}-export").Margin(-9, 0, 0, 0), null,
            Ui.Button("Cancel", dialog.Hide).Margin(0, 0, 8, 0), delete).Margin(0, 4, 0, 0));
        await shell.ShowDialog(dialog);
        return answer;
    }

    /// The button was pressed before the dialog has what it needs: it stays open, says what is
    /// missing, and puts the keyboard there. So no dialog has a gray button (OB-46).
    public static void Missing(ContentDialogButtonClickEventArgs press, Control field, string says)
    {
        press.Cancel = true;
        if (field is TextBox box) Missing(box, says);
        else field.Focus(FocusState.Programmatic);
    }

    public static void Missing(TextBox box, string says)
    {
        if (box.Description is null) box.TextChanged += (_, _) => box.Description = "";
        box.Description = Ui.Small(says, Ui.Late);
        box.Focus(FocusState.Programmatic);
    }

    public static ContentDialog DeleteLane(MainWindow shell, Lane lane)
    {
        var receiving = shell.Model.LaneReceivingTasks(lane)?.Name ?? "";
        return Confirmation("Delete this column?", $"Its tasks move to {receiving}. Nothing else changes.", "Delete column", true, () => shell.Model.DeleteLane(lane));
    }

    public static ContentDialog DeleteTask(MainWindow shell, TaskItem task) =>
        Confirmation($"Delete {shell.Model.Identifier(task)}?",
            $"Its history and files go too. You can undo this for {AppModel.DeleteAfter.TotalSeconds:0} seconds, or archive it and keep everything.",
            "Delete", true, () => shell.Model.DeleteTask(task), ("Archive instead", () => shell.Model.ArchiveTask(task)));

    public static ContentDialog ModuleEditor(MainWindow shell, Module module, bool isNew, Action<string?>? made = null)
    {
        var name = new TextBox { Header = "Name", PlaceholderText = "Name, such as Launch", Text = module.Name }.Id("module-name");
        var description = new TextBox
        {
            Header = "Description",
            PlaceholderText = "What must be true when it is done?",
            Text = module.Description,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 80,
            MaxHeight = 140,
        }.Id("module-description");
        var dialog = new ContentDialog
        {
            Title = isNew ? "New module" : "Edit module",
            Content = Ui.Column(12, name, description).Width(380),
            PrimaryButtonText = isNew ? "Add module" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        }.Id("module-editor");
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (name.Text.Trim().Length == 0) Missing(e, name, "Write a name first.");
            else if (!shell.Model.SaveModule(module with { Name = name.Text.Trim(), Description = description.Text }, isNew)) e.Cancel = true;
            else made?.Invoke(shell.Model.ModulesFor(module.ProjectId).LastOrDefault(item => item.Name == name.Text.Trim())?.Id);
        };
        return dialog;
    }

    /// New label, from a task's label list: a name and one of the eight colors. `made` puts it on the task.
    /// <summary>What is missing from a task that waits in review: its text goes to the task, and the task back to In Progress.</summary>
    public static ContentDialog SendBack(MainWindow shell, TaskItem task, string by)
    {
        var dialog = Popover(by.Length > 0 ? $"Send back to {by}" : "Send back", "send-back", 420);
        var note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 84, PlaceholderText = "The second line is too long on a phone." }.Id("send-back-note", "What is missing");
        var says = Ui.Small("Say what is missing first.", Ui.Late).Id("send-back-problem");
        says.Visibility = Visibility.Collapsed;
        void Send()
        {
            if (note.Text.Trim().Length > 0 && shell.Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now)
            {
                dialog.Hide();
                shell.Model.SendBack(now, note.Text.ReplaceLineEndings("\n"), by);
                return;
            }
            says.Visibility = Visibility.Visible;
            note.Focus(FocusState.Programmatic);
        }
        note.TextChanged += (_, _) => says.Visibility = Visibility.Collapsed;
        note.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            Send();
        };
        note.Loaded += (_, _) => note.Focus(FocusState.Programmatic);
        dialog.Content = Ui.Column(14, Ui.Column(8, Ui.Text("Say what is missing. It goes to the task as a note, and the task moves to In Progress.", 13, null, Ui.TextSecondary, wrap: true), note, says),
            Ui.Row(8, Ui.Button("Cancel", dialog.Hide, kind: ButtonKind.Quiet), Ui.Button("Send back", Send, kind: ButtonKind.Primary).Tip("Send back (Ctrl Enter)").Id("send-back-send")).Align(HorizontalAlignment.Right));
        return dialog;
    }

    public static ContentDialog NewLabel(MainWindow shell, string projectId, Action<TaskLabel> made, Action? closed = null)
    {
        var dialog = Popover("New label", "new-label", 360);
        var name = new TextBox { PlaceholderText = "Name" }.Id("new-label-name", "Name");
        var says = Ui.Small("", Ui.Late).Id("new-label-problem");
        says.Visibility = Visibility.Collapsed;
        var color = "teal";
        dialog.Closed += (_, _) => closed?.Invoke();
        void Add()
        {
            var refused = name.Text.Trim().Length == 0 ? "Write a name first." : null;
            if (refused is null && shell.Model.CreateLabel(projectId, name.Text.Trim(), color, out refused) is { } label)
            {
                dialog.Hide();
                made(label);
                return;
            }
            says.Text = refused ?? "";
            says.Visibility = Visibility.Visible;
            name.Focus(FocusState.Programmatic);
        }
        name.TextChanged += (_, _) => says.Visibility = Visibility.Collapsed;
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Add();
        };
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        dialog.Content = Ui.Column(14, Ui.Column(6, name.Margin(0, 6, 0, 0), says), Parts.Swatches(color, token => color = token, checks: true),
            Ui.Row(8, Ui.Button("Cancel", dialog.Hide, kind: ButtonKind.Quiet), Ui.Button("Add label", Add, kind: ButtonKind.Primary).Id("new-label-add")).Align(HorizontalAlignment.Right));
        return dialog;
    }
}
