using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Tavlane.App;

/// <summary>
/// The hand pointer over what does something on a click. Plain elements with a click handler
/// (cards, rows) call <see cref="Hand"/> where they are built; buttons and the other clickable
/// controls get it from <see cref="Watch"/>, once for everything under a root, so no button has to ask.
/// Text fields keep their I-beam and the resize grips their arrows: they set their own.
/// The same watch makes small buttons give under a press.
/// </summary>
internal static class Cursors
{
    // WinUI lets only a subclass set an element's cursor (`ProtectedCursor`), so the one setter is reached by reflection.
    private static readonly PropertyInfo? Property =
        typeof(UIElement).GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);
    private static InputCursor? hand;

    public static T Hand<T>(this T element) where T : UIElement
    {
        Property?.SetValue(element, hand ??= InputSystemCursor.Create(InputSystemCursorShape.Hand));
        return element;
    }

    /// The open hand on what can be dragged, the closed one on what holds it, and nothing of its own again.
    public static void Grab(this UIElement element, bool closed = false)
    {
        if (HandCursors.Get(closed, element.XamlRoot?.RasterizationScale ?? 1) is { } cursor) Property?.SetValue(element, cursor);
        else element.Hand();
    }

    public static void Clear(this UIElement element) => Property?.SetValue(element, null);

    /// <summary>
    /// Gives the hand to each button, menu button, checkbox, switch, and picker under `root` as the
    /// pointer first moves onto it. A flyout or dialog is its own root: its content isn't under the window's.
    /// </summary>
    public static void Watch(UIElement root)
    {
        object? last = null;
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            // Moving inside one element asks nothing new.
            if (ReferenceEquals(e.OriginalSource, last)) return;
            last = e.OriginalSource;
            for (var current = e.OriginalSource as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                // Scroll bar arrows and a slider's track are RepeatButtons: not what "clickable" means here.
                if (current is RepeatButton) return;
                if (current is ButtonBase or ToggleSwitch or ComboBox or NavigationViewItem or SelectorBarItem or SelectorItem)
                {
                    ((UIElement)current).Hand();
                    // The fill of a row is there at once: a button's own fades for 83 ms.
                    if (current is ButtonBase { ActualWidth: > 240 } && VisualTreeHelper.GetChildrenCount(current) > 0 &&
                        VisualTreeHelper.GetChild(current, 0) is ContentPresenter { BackgroundTransition: not null } fill) fill.BackgroundTransition = null;
                    return;
                }
                if (ReferenceEquals(current, root)) return;
            }
        }), true);
        WatchPresses(root);
        WatchRightClicks(root);
        root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, _) => Motion.KeyPressed()), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Motion.PointerPressed()), true);
    }

    /// <summary>
    /// The menu a right click opens: `Cursors.Menu[card] = …`. Not the element's own ContextFlyout, which the
    /// system opens in a window of its own, whatever the menu asks for, without the app's text size.
    /// </summary>
    public static readonly RightClickMenus Menu = new();

    public sealed class RightClickMenus
    {
        private static readonly DependencyProperty Property = DependencyProperty.RegisterAttached("RightClickMenu", typeof(FlyoutBase), typeof(RightClickMenus), new PropertyMetadata(null));

        public FlyoutBase? this[UIElement element]
        {
            get => (FlyoutBase?)element.GetValue(Property);
            set => element.SetValue(Property, value);
        }
    }

    private static void WatchRightClicks(UIElement root)
    {
        // A text field comes with a menu of the system's in a window of its own: it gets one of ours with the same lines.
        root.GotFocus += (_, e) =>
        {
            if (e.OriginalSource is not FrameworkElement { ContextFlyout: TextCommandBarFlyout } field) return;
            field.ContextFlyout = null;
            Menu[field] = Ui.TextMenu(field);
        };
        root.ContextRequested += (_, e) => OpenMenu(root, e);
    }

    private static void OpenMenu(UIElement root, ContextRequestedEventArgs e)
    {
        for (var current = e.OriginalSource as DependencyObject; current is not null && !e.Handled; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement element && Menu[element] is { } menu)
            {
                e.Handled = true;
                // Over a text field the keyboard stays in the field: some are done once it leaves.
                // In a popover the menu opens at the row: anywhere else would close the popover.
                if (InWindow(element) && e.TryGetPosition(Overlay, out var at)) ShowAt(menu, at, element is TextBox or RichEditBox);
                else menu.ShowAt(element);
            }
            if (ReferenceEquals(current, root)) return;
        }
    }

    private static bool InWindow(DependencyObject element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, Overlay.Parent)) return true;
        }
        return false;
    }

    /// Over the whole window; set by it.
    public static Canvas Overlay { get; set; } = null!;
    private static readonly Border point = new() { Width = 1, Height = 1 };

    /// Opens a menu with its corner at a point of `Overlay`. Under an element there and not at the point
    /// itself, and without options: for either the system makes a window of its own again.
    public static void ShowAt(FlyoutBase menu, Point at, bool keepFocus = false)
    {
        if (point.Parent is null) Overlay.Children.Add(point);
        Canvas.SetLeft(point, at.X);
        Canvas.SetTop(point, at.Y - 1);
        point.UpdateLayout();
        menu.Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft;
        menu.ShowMode = keepFocus ? FlyoutShowMode.Transient : FlyoutShowMode.Standard;
        menu.ShowAt(point);
    }

    /// <summary>
    /// A small button gives a little under a press (0.97) and comes back on release. Rows and cards
    /// that are buttons too stay as they are: 3 percent of a wide row is a jump, not a press.
    /// </summary>
    private static void WatchPresses(UIElement root)
    {
        ButtonBase? pressed = null;
        void Release()
        {
            if (pressed is null) return;
            Motion.Press(pressed, down: false);
            pressed = null;
        }
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            Release();
            for (var current = e.OriginalSource as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is RepeatButton) return;
                if (current is ButtonBase button)
                {
                    if (button.ActualHeight > 32 || button.ActualWidth > 240) return;
                    pressed = button;
                    Motion.Press(button, down: true);
                    return;
                }
                if (ReferenceEquals(current, root)) return;
            }
        }), true);
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Release()), true);
        root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Release()), true);
        root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => Release()), true);
    }
}
