using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// What Settings and a project's settings share: a 48 px bar, the groups at the left (a row of tabs
/// above the content where there is less room), and the content of one group, 640 px wide at most.
/// The frame is kept; `Draw` builds the bar and the groups again, `Show` puts other content in, and
/// `Refresh` the same content as it is now, with its scroll place, its keyboard, and rows that glide.
/// </summary>
public sealed class SettingsFrame
{
    public sealed record Group(string Id, string Title, LineIcon Icon, bool Current, Action Pick);

    /// The page beside the strip of icons in a window of 800 px.
    private const double Narrow = 760;
    private const double ContentWidth = 640;

    private readonly Func<IReadOnlyList<Group>> groups;
    private readonly TextBlock title;
    private readonly Border bar = new() { Height = 48, Padding = new Thickness(24, 0, 16, 0), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly Grid body = new();
    private readonly Border list = new();
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    public Grid Element { get; } = new();

    /// `right` is what the bar has at its right end; `back` is Escape and Alt+Left.
    public SettingsFrame(string heading, FrameworkElement right, Func<IReadOnlyList<Group>> groups, Action<bool> back)
    {
        this.groups = groups;
        title = Ui.BodyStrong(heading);
        Element.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Element.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        bar.Child = Ui.Columns("*,auto", title.Align(vertical: VerticalAlignment.Center), right.Align(vertical: VerticalAlignment.Center));
        Element.Children.Add(bar);
        Grid.SetRow(body, 1);
        Element.Children.Add(body);
        body.Children.Add(list);
        body.Children.Add(scroll);
        Element.KeyDown += (_, e) =>
        {
            var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (e.Handled || (e.Key != VirtualKey.Escape && !(e.Key == VirtualKey.Left && alt))) return;
            e.Handled = true;
            back(e.Key == VirtualKey.Escape);
        };
        Element.SizeChanged += (_, e) =>
        {
            if (drawnNarrow != e.NewSize.Width < Narrow) Draw();
        };
    }

    /// How it was drawn last: the first time it has no width yet.
    private bool drawnNarrow;

    public void Draw()
    {
        title.Foreground = Ui.TextPrimary;
        bar.BorderBrush = Ui.Line;
        var narrow = drawnNarrow = Element.ActualWidth is > 0 and < Narrow;
        var held = Element.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focused && ProjectView.IsIn(focused, list);
        body.ColumnDefinitions.Clear();
        body.RowDefinitions.Clear();
        if (narrow)
        {
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        else
        {
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(208) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        Grid.SetColumn(scroll, narrow ? 0 : 1);
        Grid.SetRow(scroll, narrow ? 1 : 0);
        scroll.Padding = narrow ? new Thickness(24, 20, 24, 32) : new Thickness(56, 24, 56, 48);
        list.BorderBrush = Ui.Line;
        list.BorderThickness = narrow ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);
        list.Padding = narrow ? new Thickness(16, 8, 16, 8) : new Thickness(10, 20, 10, 20);
        var rows = new StackPanel
        {
            Spacing = 1,
            Orientation = narrow ? Orientation.Horizontal : Orientation.Vertical,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };
        foreach (var group in groups())
        {
            var ink = group.Current ? Ui.TextPrimary : Ui.TextSecondary;
            var label = Ui.Text(group.Title, 13, group.Current ? FontWeights.SemiBold : null, ink);
            var button = new Button
            {
                Content = narrow ? label : Ui.Row(9, Ui.Icon(group.Icon, 16, ink), label),
                Height = 30,
                MinWidth = 0,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                Background = group.Current ? Ui.Selected : Ui.Transparent,
                HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            }.Id(group.Id, group.Title);
            if (group.Current) AutomationProperties.SetItemStatus(button, "Selected");
            button.Click += (_, _) => group.Pick();
            rows.Children.Add(button);
        }
        list.Child = narrow
            ? new ScrollViewer { Content = rows, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }
            : rows;
        if (held) FocusGroup();
    }

    /// Other content, from its top.
    public void Show(StackPanel column)
    {
        Put(column);
        scroll.ChangeView(null, 0, null, true);
        Motion.Reveal(column, y: 0);
    }

    /// The same content as it is now. A row that names itself in its Tag glides from where it was.
    public void Refresh(StackPanel column, string? focus = null)
    {
        var before = Tops();
        var id = focus ?? (Element.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is Control held && Under(held) ? AutomationProperties.GetAutomationId(held) : "");
        var at = scroll.VerticalOffset;
        Put(column);
        scroll.UpdateLayout();
        scroll.ChangeView(null, at, null, true);
        foreach (var (name, top) in Tops())
        {
            var (row, y) = top;
            if (before.TryGetValue(name, out var was) && Math.Abs(was.Top - y) > 1) Motion.Settle(row, 0, (float)(was.Top - y));
        }
        if (id.Length == 0 || Named(scroll, id) is not { } control) return;
        control.Focus(FocusState.Programmatic);
        if (control is TextBox box) box.Select(box.Text.Length, 0);
    }

    public void Clear() => scroll.Content = null;

    private void Put(StackPanel column)
    {
        // As wide as there is room, up to 640 px, at the left.
        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = ContentWidth });
        host.Children.Add(column);
        scroll.Content = host;
    }

    private Dictionary<string, (FrameworkElement Row, double Top)> Tops()
    {
        var tops = new Dictionary<string, (FrameworkElement, double)>();
        if (scroll.Content is Grid { Children: [StackPanel column] })
        {
            foreach (var row in column.Children.OfType<FrameworkElement>())
                if (row.Tag is string name) tops[name] = (row, row.ActualOffset.Y);
        }
        return tops;
    }

    private bool Under(DependencyObject element)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, scroll)) return true;
        return false;
    }

    /// The keyboard goes to the group that shows.
    public void FocusGroup()
    {
        // The row of tabs lies in a viewer, which has nothing in it before its first layout.
        list.UpdateLayout();
        if (groups().FirstOrDefault(group => group.Current) is { } current) Named(list, current.Id)?.Focus(FocusState.Programmatic);
    }

    /// The control with this AutomationId in the content.
    public Control? Named(string id) => Named(scroll, id);

    private static Control? Named(DependencyObject under, string id)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(under); index++)
        {
            var child = VisualTreeHelper.GetChild(under, index);
            if (child is Control control && AutomationProperties.GetAutomationId(control) == id) return control;
            if (Named(child, id) is { } found) return found;
        }
        return null;
    }

    /// The heading over a part of a group.
    public static TextBlock Heading(string text)
    {
        var heading = Ui.BodyStrong(text);
        heading.Margin = new Thickness(0, 28, 0, 4);
        return heading;
    }

    /// One setting: its name and a line of help, and its control at the right, over a line.
    public static Border Row(string name, string help, FrameworkElement? control) =>
        Row(name, help.Length == 0 ? null : Ui.Text(help, 12, null, Ui.TextSecondary, wrap: true), control);

    public static Border Row(string name, FrameworkElement? help, FrameworkElement? control) =>
        Row(Ui.Text(name, 13, FontWeights.Medium, wrap: true), help, control);

    public static Border Row(TextBlock name, FrameworkElement? help, FrameworkElement? control) => new()
    {
        Child = new RowPanel(Ui.Column(2, name, help), control),
        MinHeight = 60,
        Padding = new Thickness(0, 10, 0, 10),
        BorderBrush = Ui.Line,
        BorderThickness = new Thickness(0, 0, 0, 1),
        Background = Ui.Transparent,
    };

    /// The words, and the control at the right, or under them where it would leave them too little room.
    private sealed class RowPanel : Panel
    {
        private const double Gap = 24;
        private const double LeastWords = 200;
        private readonly FrameworkElement words;
        private readonly FrameworkElement? control;
        private bool under;

        public RowPanel(FrameworkElement words, FrameworkElement? control)
        {
            (this.words, this.control) = (words, control);
            Children.Add(words);
            if (control is not null) Children.Add(control);
        }

        protected override Size MeasureOverride(Size available)
        {
            if (control is null)
            {
                words.Measure(available);
                return words.DesiredSize;
            }
            control.Measure(available);
            var side = control.DesiredSize;
            under = side.Width + Gap + LeastWords > available.Width;
            words.Measure(new Size(under ? available.Width : available.Width - side.Width - Gap, double.PositiveInfinity));
            var text = words.DesiredSize;
            return new Size(available.Width, under ? text.Height + 8 + side.Height : Math.Max(text.Height, side.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var text = words.DesiredSize;
            var side = control?.DesiredSize ?? default;
            words.Arrange(new Rect(0, under ? 0 : (final.Height - text.Height) / 2, under || control is null ? final.Width : Math.Max(0, final.Width - side.Width - Gap), text.Height));
            control?.Arrange(under ? new Rect(0, text.Height + 8, side.Width, side.Height) : new Rect(final.Width - side.Width, (final.Height - side.Height) / 2, side.Width, side.Height));
            return final;
        }
    }
}
