using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Tavlane.Core;

namespace Tavlane.App;

/// A work item's properties as chips that change the value in place: each is a button that opens
/// the property's menu, or the two date pickers. The List rows, the Kanban cards, and the
/// Spreadsheet's cells share them, so a property is edited the same way everywhere.
public static class TaskChips
{
    /// The button a tap landed in, when it was inside one in `within` (a row, a card): chips and
    /// menus handle their own taps, so the row or card leaves those alone.
    public static ButtonBase? ButtonAt(object source, DependencyObject within)
    {
        for (var at = source as DependencyObject; at is not null && !ReferenceEquals(at, within); at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is ButtonBase button) return button;
        }
        return null;
    }

    /// Chips for values an item doesn't have ("Due date", "Module") stay out of sight until the
    /// pointer is over their row or the keyboard is on them, so a list of plain items isn't a wall of empty chips.
    /// `revealed` hears whether any of them shows: a row that draws them over the end of its text
    /// makes room there only then, so the text has that room while they are out of sight.
    public static void RevealOnHover(FrameworkElement row, IReadOnlyList<Button> quiet, Action<bool>? revealed = null)
    {
        if (quiet.Count == 0) return;
        var inside = false;
        void Show(Button chip, bool shown)
        {
            chip.Opacity = shown ? 1 : 0;
            revealed?.Invoke(quiet.Any(each => each.Opacity > 0));
        }
        foreach (var chip in quiet)
        {
            Show(chip, false);
            chip.GotFocus += (_, _) => Show(chip, true);
            chip.LostFocus += (_, _) => Show(chip, inside);
        }
        row.PointerEntered += (_, _) =>
        {
            inside = true;
            foreach (var chip in quiet) Show(chip, true);
        };
        row.PointerExited += (_, _) =>
        {
            inside = false;
            foreach (var chip in quiet) Show(chip, chip.FocusState != FocusState.Unfocused);
        };
    }
}
