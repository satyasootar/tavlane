using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// Draws the model's messages (<see cref="ToastQueue"/>) at the bottom centre of the page: one at a
/// time, 340 px, an icon, one line, and an action. It dims nothing and never takes the keyboard
/// focus. It goes when its time runs out, unless the pointer or the focus is in it; an error stays
/// until it is closed. F6 moves the focus into it; Esc in it is its close button.
/// </summary>
internal sealed class ToastHost
{
    private const double Width = 340, Edge = 16;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);

    private readonly MainWindow shell;
    private readonly FrameworkElement page;
    private readonly Grid layer = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        Width = Width,
    };
    private readonly DispatcherTimer clock = new() { Interval = Step };
    private Toast? shown;
    private Border? card;
    private TimeSpan left;
    private bool pointerOver, showsDetails;
    // Someone went into the message with F6 or Tab. Focus that only landed there, since what had it is gone, stops no clock.
    private bool entered;
    // What had the keyboard before the message took it.
    private Control? from;

    public FrameworkElement Element => layer;

    /// <param name="page">What the messages are centred on: the page beside the sidebar.</param>
    public ToastHost(MainWindow shell, FrameworkElement page)
    {
        this.shell = shell;
        this.page = page;
        // Over the search bar and New task, which have messages of their own.
        Canvas.SetZIndex(layer, 100);
        shell.Model.Toasts.Changed += Sync;
        page.SizeChanged += (_, _) => Place();
        clock.Tick += (_, _) => Tick();
        shell.Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.F6 || card is null) return;
            entered = true;
            FirstButton(card)?.Focus(FocusState.Keyboard);
            e.Handled = true;
        }), true);
    }

    /// <summary>The colors follow the theme: draw the card again when it changes.</summary>
    public void Restyle()
    {
        if (shown is { } toast && card is not null) Fill(card, toast);
    }

    /// A design page has its tools at the bottom: messages stand over them.
    private bool OverTools => shell.Model is { ProjectTab: ProjectTab.Canvas, ShowsPrototype: false, SelectedProject: not null, ShowsSettings: false, ShowsArchive: false };

    private void Place()
    {
        if (page.ActualWidth <= 0 || page.XamlRoot is null) return;
        var at = page.TransformToVisual(shell.Root).TransformPoint(default).X;
        layer.Margin = new Thickness(Math.Max(Edge, at + (page.ActualWidth - Width) / 2), 0, 0, Edge + (OverTools ? 56 : 0));
    }

    private void Sync()
    {
        var toasts = shell.Model.Toasts;
        // The clock runs only while there is something to show.
        if (toasts.Current is null) clock.Stop();
        else if (!clock.IsEnabled) clock.Start();
        var toast = toasts.Current;
        if (ReferenceEquals(toast, shown)) return;
        var replaces = toast is not null && shown is not null && toast.Id == shown.Id && card is not null;
        shown = toast;
        if (toast is null)
        {
            Leave();
            return;
        }
        left = toast.Stays;
        showsDetails = false;
        if (replaces)
        {
            // The same message saying something new: it stays where it is.
            Fill(card!, toast);
            return;
        }
        Leave();
        Place();
        card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 32),
        };
        card.PointerEntered += (_, _) => pointerOver = true;
        card.PointerExited += (_, _) => pointerOver = false;
        card.GettingFocus += (_, e) =>
        {
            if (e.OldFocusedElement is Control before && card is { } open && !ProjectView.IsIn(before, open)) from = before;
        };
        card.GettingFocus += (_, e) => entered |= e.InputDevice == FocusInputDeviceKind.Keyboard && e.Direction is FocusNavigationDirection.Next or FocusNavigationDirection.Previous;
        card.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || shown is not { } open) return;
            Close(open);
            e.Handled = true;
        };
        pointerOver = entered = false;
        Fill(card, toast);
        layer.Children.Add(card);
        Motion.Reveal(card, 0, 8, 160);
        Announce(card);
    }

    private void Tick()
    {
        if (shown is not { } toast || card is null || toast.Stays <= TimeSpan.Zero) return;
        if (pointerOver || entered && FocusIsIn(card)) return;
        left -= Step;
        // Out of time: it just goes.
        if (left <= TimeSpan.Zero) shell.Model.Toasts.Dismiss(toast.Id);
    }

    private void Close(Toast toast) => shell.Model.Toasts.Dismiss(toast.Id);

    private void Fill(Border target, Toast toast)
    {
        FrameworkElement icon = toast.Look switch
        {
            ToastLook.Error => Ui.Icon(LineIcon.Warning, 16, Ui.Late),
            ToastLook.Agent => new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = Ui.Accent, Margin = new Thickness(4, 0, 5, 0) },
            _ => Parts.StatusIcon(Tavlane.Core.TaskStatus.Done, name: ""),
        };
        icon.VerticalAlignment = VerticalAlignment.Center;
        // One line where it fits; the actions go under words that need the whole width.
        var actions = Ui.Row(0);
        foreach (var button in toast.Buttons)
        {
            // The message goes with its action, so Undo can't be pressed twice.
            var action = Ui.Button(button.Title, () =>
            {
                Close(toast);
                button.Run();
            }, kind: ButtonKind.Quiet).Id(button.Id);
            action.Foreground = Ui.TextPrimary;
            actions.Children.Add(action);
        }
        if (toast.Details.Length > 0)
        {
            var details = Ui.Button(showsDetails ? "Hide details" : "Details", () =>
            {
                showsDetails = !showsDetails;
                Fill(target, toast);
                FindById(target, "toast-details")?.Focus(FocusState.Programmatic);
            }, kind: ButtonKind.Quiet).Id("toast-details");
            actions.Children.Add(details);
        }
        var beside = toast.Title.Length + toast.Buttons.Sum(button => button.Title.Length + 3) + (toast.Details.Length > 0 ? 10 : 0) <= 44;
        var words = Ui.Column(1, Ui.Text(toast.Title, 13, null, null, wrap: true));
        if (toast.Text.Length > 0) words.Children.Add(Ui.Small(toast.Text, Ui.TextSecondary));
        if (toast.Text.Length > 0) ((TextBlock)words.Children[1]).TextWrapping = TextWrapping.Wrap;
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(9, 4, 4, 4);
        FrameworkElement? close = null;
        if (toast.Stays <= TimeSpan.Zero) close = Ui.IconButton(LineIcon.Close, "Close", () => Close(toast), "Esc").Id("toast-close");
        var line = Ui.Columns("auto,*,auto,auto", icon, words, beside ? actions : new Border(), close ?? new Border());
        line.MinHeight = 28;
        var column = Ui.Column(4, line);
        if (!beside && actions.Children.Count > 0)
        {
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            column.Children.Add(actions);
        }
        if (showsDetails)
        {
            var text = Ui.Text(toast.Details, 12, null, Ui.TextSecondary, wrap: true).Id("toast-details-text");
            text.IsTextSelectionEnabled = true;
            column.Children.Add(new Border
            {
                Background = Ui.Sunk, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 4, 6, 0),
                Child = new ScrollViewer { Content = text, MaxHeight = 160 },
            });
            var copy = Ui.Button("Copy", () => shell.PutOnClipboard(toast.Details), kind: ButtonKind.Quiet, icon: LineIcon.Copy).Id("toast-details-copy");
            copy.HorizontalAlignment = HorizontalAlignment.Right;
            column.Children.Add(copy);
        }
        column.Margin = new Thickness(14, 7, 7, 7);
        target.Child = column;
        target.Background = Ui.Raised;
        target.BorderBrush = Ui.StrongLine;
        target.Id(toast.Id, toast.Text.Length > 0 ? $"{toast.Title}. {toast.Text}" : toast.Title);
        AutomationProperties.SetLiveSetting(target, toast.Look == ToastLook.Error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
    }

    /// <summary>Fades the card and takes it out of the window.</summary>
    private void Leave()
    {
        if (card is not { } leaving) return;
        card = null;
        leaving.IsHitTestVisible = false;
        // The keyboard goes back to where it was, not to the first thing in the window.
        if (FocusIsIn(leaving) && !(from is { IsLoaded: true } && from.Focus(FocusState.Programmatic))) shell.FocusPage();
        from = null;
        if (!Motion.Enabled)
        {
            layer.Children.Remove(leaving);
            return;
        }
        Motion.FadeOut(leaving);
        var gone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        gone.Tick += (_, _) =>
        {
            gone.Stop();
            layer.Children.Remove(leaving);
        };
        gone.Start();
    }

    /// <summary>Narrator reads the message when it appears, without the focus moving to it.</summary>
    private static void Announce(FrameworkElement element)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(element) ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static bool FocusIsIn(FrameworkElement element)
    {
        if (element.XamlRoot is null) return false;
        for (var current = FocusManager.GetFocusedElement(element.XamlRoot) as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, element)) return true;
        }
        return false;
    }

    // The close button comes first or last; the message's own buttons are what F6 is for.
    private static Control? FirstButton(DependencyObject parent) =>
        Find(parent, id => id != "toast-close") ?? Find(parent, _ => true);

    private static Control? FindById(DependencyObject parent, string id) => Find(parent, other => other == id);

    private static Control? Find(DependencyObject parent, Func<string, bool> wanted)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button button && wanted(AutomationProperties.GetAutomationId(button))) return button;
            if (Find(child, wanted) is { } found) return found;
        }
        return null;
    }
}
