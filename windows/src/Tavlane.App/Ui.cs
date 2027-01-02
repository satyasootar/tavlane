using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.UI;

namespace Tavlane.App;

public static class Ui
{
    public static bool IsDark { get; set; }
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();
    public static string? OverlayTint { get; set; }
    public static bool UsesTintedOverlays => OverlayTint is not null && !Accessibility.HighContrast;

    // The colours are Theme's table (OB-46). The names pages already use stay, as views of it.
    public static Color TextPrimaryColor => Theme.Text.Color;
    public static Brush TextPrimary => Theme.Text.Brush;
    public static Brush TextSecondary => Theme.Text2.Brush;
    public static Brush TextTertiary => Theme.Text3.Brush;
    public static Brush WindowBackground => Theme.Window.Brush;
    public static Brush PageBackground => Theme.Page.Brush;
    public static Brush Raised => Theme.Raised.Brush;
    public static Brush Sunk => Theme.Sunk.Brush;
    /// See-through, for what fades to Sunk: Transparent is a white, and a fade from it is light gray halfway in dark.
    public static Brush SunkClear => Solid(Color.FromArgb(0, Theme.Sunk.Color.R, Theme.Sunk.Color.G, Theme.Sunk.Color.B));
    public static Brush Hover => Theme.Hover.Brush;
    public static Brush Selected => Theme.Selected.Brush;
    public static Brush Line => Theme.Line.Brush;
    public static Brush StrongLine => Theme.StrongLine.Brush;
    public static Brush AccentWash => Theme.AccentWash.Brush;
    public static Brush Late => Theme.Late.Brush;
    public static Brush InProgress => Theme.InProgress.Brush;
    public static Brush Today => Theme.Today.Brush;
    public static Brush Done => Theme.Done.Brush;
    public static Brush Review => Theme.Review.Brush;
    public static Brush CardBackground => Theme.Raised.Brush;
    public static Brush CardBackgroundSecondary => Theme.Sunk.Brush;
    public static Brush CardStroke => Theme.Line.Brush;
    public static Brush SurfaceStroke => Theme.StrongLine.Brush;
    public static Brush Divider => Theme.Line.Brush;
    public static Brush SubtleSecondary => Theme.Hover.Brush;
    public static Brush SubtleTertiary => Theme.Sunk.Brush;
    public static Brush ControlStrong => Theme.StrongLine.Brush;
    public static Brush Layer => Theme.Page.Brush;
    public static Brush LayerOnMicaAlt => Theme.Raised.Brush;
    public static Brush SolidBase => Theme.Window.Brush;
    public static Brush SolidLayer => Theme.Raised.Brush;
    public static Brush Smoke => Theme.Scrim;
    public static Brush Transparent => transparentBrush;
    private static readonly SolidColorBrush transparentBrush = new(Colors.Transparent);
    /// The accent of the theme the app shows: selection, focus, and live agent work. Never a button's fill.
    public static Color AccentColor => Theme.Accent.Color;
    public static Brush Accent => Theme.Accent.Brush;
    public static Brush AccentText => Theme.Accent.Brush;
    public static Color OnAccentColor => Theme.OnAccent.Color;
    public static Brush OnAccent => Theme.OnAccent.Brush;

    public static Color ContrastInk(Color background)
    {
        var whiteContrast = Theme.Contrast(Colors.White, background);
        if (whiteContrast >= 4.5) return Colors.White;
        var darkInk = Theme.Text.Of(false).Color;
        return Theme.Contrast(darkInk, background) >= whiteContrast ? darkInk : Colors.White;
    }

    public static Brush Critical => Theme.Late.Brush;
    public static Brush Success => Theme.Done.Brush;
    public static Brush Caution => Theme.Today.Brush;

    public const string MonoFont = "Cascadia Mono, Consolas";
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily Mono = new(MonoFont);

    private static readonly Dictionary<uint, SolidColorBrush> BrushCache = new(64);

    public static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);

    public static SolidColorBrush Solid(Color color)
    {
        var key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (BrushCache.TryGetValue(key, out var cached)) return cached;
        if (BrushCache.Count >= 256) BrushCache.Clear();
        var brush = new SolidColorBrush(color);
        BrushCache[key] = brush;
        return brush;
    }

    public static Color Hex(string hex, double opacity = 1)
    {
        var digits = hex.TrimStart('#');
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return Colors.Gray;
        return Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    public static SolidColorBrush HexBrush(string hex, double opacity = 1) => Solid(Hex(hex, opacity));

    public static Color Token(string token, double opacity = 1) => Hex(token.StartsWith('#') ? token : Palette.Hex(token), opacity);

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Color Lighten(Color color, double amount) => Color.FromArgb(color.A,
        (byte)(color.R + (255 - color.R) * amount), (byte)(color.G + (255 - color.G) * amount), (byte)(color.B + (255 - color.B) * amount));

    public static Color Darken(Color color, double amount) => Color.FromArgb(color.A,
        (byte)(color.R * (1 - amount)), (byte)(color.G * (1 - amount)), (byte)(color.B * (1 - amount)));


    public static T Id<T>(this T element, string id, string? name = null) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, id);
        if (name is not null) AutomationProperties.SetName(element, name);
        return element;
    }

    /// The window as the app measures it: a dialog is never wider (`Dialogs.Popover`).
    public static double WindowWidth { get; set; } = double.PositiveInfinity;

    /// A drag that starts on a button: Windows gives the pointer to nobody else while the button has it, so it lets go first.
    public static bool TakePointer(UIElement taker, Control? button, Pointer pointer)
    {
        button?.ReleasePointerCapture(pointer);
        return taker.CapturePointer(pointer);
    }

    /// The list a control opens (its template's popup) opens in the window, as menus do (`Motion.Opens`).
    public static void KeepInWindow(Control control, string popup) => control.Loaded += (_, _) =>
    {
        // A control that isn't shown yet has not made its parts.
        control.ApplyTemplate();
        if (Presenter.FindNamedDescendant(control, popup) is Popup { IsOpen: false, ShouldConstrainToRootBounds: false } list) list.ShouldConstrainToRootBounds = true;
    };

    public static T Tip<T>(this T element, string tip) where T : FrameworkElement
    {
        ToolTipService.SetToolTip(element, tip);
        if (string.IsNullOrEmpty(AutomationProperties.GetName(element))) AutomationProperties.SetName(element, tip);
        return element;
    }

    public static T Margin<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }

    public static T Margin<T>(this T element, double all) where T : FrameworkElement
    {
        element.Margin = new Thickness(all);
        return element;
    }

    public static T Align<T>(this T element, HorizontalAlignment horizontal = HorizontalAlignment.Stretch,
        VerticalAlignment vertical = VerticalAlignment.Stretch) where T : FrameworkElement
    {
        element.HorizontalAlignment = horizontal;
        element.VerticalAlignment = vertical;
        return element;
    }

    public static T Center<T>(this T element) where T : FrameworkElement => element.Align(HorizontalAlignment.Center, VerticalAlignment.Center);

    public static T Width<T>(this T element, double width) where T : FrameworkElement
    {
        element.Width = width;
        return element;
    }

    public static T Height<T>(this T element, double height) where T : FrameworkElement
    {
        element.Height = height;
        return element;
    }

    public static TextBlock Text(string text, double size = 13, FontWeight? weight = null, Brush? brush = null, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = brush ?? TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return block;
    }

    // The text sizes of the app: 26/34 a page's title, 20/28 a panel's, 14/20 a section's, 14/23 reading
    // text, 13 everything else, 12/16 ids, dates, and counts.
    public static TextBlock Caption(string text, Brush? brush = null) => Text(text, 13, null, brush ?? TextSecondary);
    public static TextBlock Small(string text, Brush? brush = null) => Sized(Text(text, 12, null, brush ?? TextTertiary), 16);
    public static TextBlock BodyStrong(string text) => Sized(Text(text, 14, FontWeights.SemiBold), 20);
    public static TextBlock Reading(string text, Brush? brush = null) => Sized(Text(text, 14, null, brush, wrap: true), 23);
    public static TextBlock Subtitle(string text) => Sized(Text(text, 20, FontWeights.SemiBold), 28, -10);
    public static TextBlock Title(string text) => Sized(Text(text, 26, FontWeights.SemiBold), 34, -15);

    private static TextBlock Sized(TextBlock block, double lineHeight, int spacing = 0)
    {
        block.LineHeight = lineHeight;
        block.CharacterSpacing = spacing;
        return block;
    }

    public static FontIcon Icon(string glyph, double size = 16, Brush? brush = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size, FontFamily = Icons, VerticalAlignment = VerticalAlignment.Center };
        if (brush is not null) icon.Foreground = brush;
        return icon;
    }

    /// One of the app's own line icons, in the text colour when no brush is given.
    public static Microsoft.UI.Xaml.Shapes.Path Icon(LineIcon icon, double size = 16, Brush? brush = null) =>
        global::Tavlane.App.Icons.Of(icon, brush ?? TextPrimary, size);

    public static StackPanel Row(double spacing, params UIElement?[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Column(double spacing, params UIElement?[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static Grid Columns(string definition, params UIElement?[] children)
    {
        var grid = new Grid { ColumnSpacing = 0 };
        foreach (var part in definition.Split(',', StringSplitOptions.TrimEntries))
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(part) });
        }
        for (var index = 0; index < children.Length; index++)
        {
            if (children[index] is not { } child) continue;
            Grid.SetColumn((FrameworkElement)child, index);
            grid.Children.Add(child);
        }
        return grid;
    }

    public static Grid Rows(string definition, params UIElement?[] children)
    {
        var grid = new Grid();
        foreach (var part in definition.Split(',', StringSplitOptions.TrimEntries))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = Length(part) });
        }
        for (var index = 0; index < children.Length; index++)
        {
            if (children[index] is not { } child) continue;
            Grid.SetRow((FrameworkElement)child, index);
            grid.Children.Add(child);
        }
        return grid;
    }

    private static GridLength Length(string part) => part switch
    {
        "auto" => GridLength.Auto,
        "*" => new GridLength(1, GridUnitType.Star),
        _ when part.EndsWith('*') => new GridLength(double.Parse(part[..^1], CultureInfo.InvariantCulture), GridUnitType.Star),
        _ => new GridLength(double.Parse(part, CultureInfo.InvariantCulture)),
    };

    /// A card: a flat Raised fill, a Line edge, 8 px corners, no shadow.
    public static Border Card(UIElement content, double padding = 16, double radius = 8) => new()
    {
        Child = content,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(radius),
        Background = Raised,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
    };

    /// A popover's surface for what the app floats itself: Raised, a Strong line edge, 10 px corners, a shadow from 16 up.
    public static Border Popover(UIElement content, double padding = 6) => new()
    {
        Child = content,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(10),
        Background = Raised,
        BorderBrush = StrongLine,
        BorderThickness = new Thickness(1),
        Shadow = new ThemeShadow(),
        Translation = new System.Numerics.Vector3(0, 0, 16),
    };

    /// <summary>
    /// A button with words, 28 px high: Second unless `kind` says otherwise (`accent` is Primary, the
    /// one a view has at most one of). The mark is a line icon, or a Segoe glyph where no line icon is drawn yet.
    /// </summary>
    public static Button Button(string text, Action click, bool accent = false, string? glyph = null, ButtonKind? kind = null, LineIcon? icon = null)
    {
        var look = kind ?? (accent ? ButtonKind.Primary : ButtonKind.Second);
        var filled = look is ButtonKind.Primary or ButtonKind.Danger;
        var label = Text(text, 13, filled ? FontWeights.SemiBold : null);
        // The button's states colour its words.
        label.ClearValue(TextBlock.ForegroundProperty);
        var ink = filled ? PageBackground : look == ButtonKind.Quiet ? TextSecondary : TextPrimary;
        UIElement? mark = icon is { } line ? Icon(line, 16, ink) : glyph is not null ? Icon(glyph, 14) : null;
        var button = new Button
        {
            Content = mark is null ? label : Row(6, mark, label),
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(filled ? 11 : 9, 0, filled ? 11 : 9, 0),
            CornerRadius = new CornerRadius(6),
            FontSize = 13,
        };
        switch (look)
        {
            case ButtonKind.Primary:
                button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                break;
            case ButtonKind.Danger:
                button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                button.Resources["AccentButtonBackground"] = Late;
                button.Resources["AccentButtonBackgroundPointerOver"] = Solid(Theme.Mix(Theme.Late.Color, Theme.Page.Color, 0.12));
                button.Resources["AccentButtonBackgroundPressed"] = Late;
                break;
            case ButtonKind.Quiet:
                Quiet(button);
                break;
        }
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    /// A search field with its magnifier; the field leaves 30 px for it.
    public static Grid WithSearchIcon(TextBox field)
    {
        var icon = Icon(LineIcon.Search, 16, TextTertiary).Margin(9, 0, 0, 0).Align(HorizontalAlignment.Left, VerticalAlignment.Center);
        icon.IsHitTestVisible = false;
        return new Grid { Children = { field, icon } };
    }

    /// The one place text goes to the clipboard. A test run with APP_CLIPBOARD writes it to that file instead,
    /// so a run on a desktop of its own leaves the person's clipboard alone.
    public static void PutOnClipboard(string text)
    {
        if (Environment.GetEnvironmentVariable("APP_STORE") is { Length: > 0 } && Environment.GetEnvironmentVariable("APP_CLIPBOARD") is { Length: > 0 } file)
        {
            File.WriteAllText(file, text);
            return;
        }
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }

    /// No fill and no edge until the pointer is over it, when the app's Hover fill shows.
    private static void Quiet(Button button)
    {
        button.Background = Transparent;
        button.BorderThickness = new Thickness(0);
        button.Foreground = TextSecondary;
        button.CornerRadius = new CornerRadius(6);
    }

    /// An icon alone, 28 by 28. Its tooltip names it, with the shortcut when it has one.
    public static Button IconButton(string glyph, string tip, Action click, double size = 16, string? shortcut = null) =>
        IconButton(Icon(glyph, size), tip, click, shortcut);

    public static Button IconButton(LineIcon icon, string tip, Action click, string? shortcut = null) =>
        IconButton(Icon(icon, 16, TextSecondary), tip, click, shortcut);

    private static Button IconButton(UIElement content, string tip, Action click, string? shortcut)
    {
        var button = new Button { Content = content, Width = 28, Height = 28, MinWidth = 0, Padding = new Thickness(0) };
        Quiet(button);
        AutomationProperties.SetName(button, tip);
        ToolTipService.SetToolTip(button, shortcut is null ? tip : $"{tip} ({shortcut})");
        button.Click += (_, _) => click();
        return button;
    }

    public static Button Subtle(UIElement content, Action click)
    {
        var button = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
        };
        Quiet(button);
        button.Foreground = TextPrimary;
        button.Click += (_, _) => click();
        return button;
    }

    public static MenuFlyoutItem Item(string text, Action click, LineIcon? icon = null, string? id = null, bool enabled = true, string keys = "")
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled, KeyboardAcceleratorTextOverride = keys };
        // A line that can do nothing now is not shown (OB-46); Tidy sees to the separators around it.
        if (!enabled) item.Visibility = Visibility.Collapsed;
        if (icon is { } line) item.Icon = Tavlane.App.Icons.ForMenu(line);
        if (icon == LineIcon.Trash) Red(item);
        if (id is not null) AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => click();
        return item;
    }

    /// The line of a menu that takes something away: red, under the pointer too.
    public static void Red(MenuFlyoutItem item)
    {
        item.Foreground = Late;
        item.Icon.Foreground = Late;
        foreach (var state in new[] { "PointerOver", "Pressed" }) item.Resources[$"MenuFlyoutItemForeground{state}"] = Late;
    }

    /// A line that is on or off.
    public static MenuFlyoutItem Toggle(string text, bool isOn, Action<bool> changed, IconElement? icon = null)
    {
        var item = new CheckItem(isOn) { Text = text, Icon = icon };
        item.Click += (_, _) => changed(!isOn);
        return item;
    }

    /// One of several choices, of which one is chosen. The group is only for the reader of the code.
    public static MenuFlyoutItem Radio(string text, string group, bool isOn, Action pick, IconElement? icon = null)
    {
        var item = new CheckItem(isOn) { Text = text, Icon = icon };
        item.Click += (_, _) => pick();
        return item;
    }

    public static MenuFlyoutSubItem Submenu(string text, LineIcon? icon, params MenuFlyoutItemBase[] items)
    {
        var sub = new MenuFlyoutSubItem { Text = text };
        if (icon is { } line) sub.Icon = Tavlane.App.Icons.ForMenu(line);
        foreach (var item in items) sub.Items.Add(item);
        return sub;
    }

    public static MenuFlyout LazyMenu(Func<MenuFlyout> build)
    {
        // Under its button also when it is short enough to fit above.
        var menu = Motion.Opens(new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        if (UsesTintedOverlays) menu.MenuFlyoutPresenterStyle = OverlayStyle<MenuFlyoutPresenter>();
        menu.Opening += (_, _) =>
        {
            if (UsesTintedOverlays) menu.MenuFlyoutPresenterStyle = OverlayStyle<MenuFlyoutPresenter>();
            else menu.ClearValue(MenuFlyout.MenuFlyoutPresenterStyleProperty);
            menu.Items.Clear();
            var built = build();
            var items = built.Items.ToList();
            built.Items.Clear();
            foreach (var item in items)
            {
                menu.Items.Add(item);
            }
            Tidy(menu.Items);
        };
        return menu;
    }

    /// A text field's right click: what the system's own menu has. `paste` is for a field that pastes in its own way.
    public static MenuFlyout TextMenu(FrameworkElement field, Action? paste = null)
    {
        var menu = LazyMenu(() =>
        {
            var (selected, writes, undo) = field switch
            {
                TextBox box => (box.SelectionLength > 0, !box.IsReadOnly, box.CanUndo),
                RichEditBox box => (box.Document.Selection.Length != 0, !box.IsReadOnly, box.Document.CanUndo()),
                TextBlock text => (text.SelectedText.Length > 0, false, false),
                _ => (false, false, false),
            };
            return Menu(
                Item("Undo", () => { if (field is TextBox box) box.Undo(); else (field as RichEditBox)?.Document.Undo(); }, LineIcon.Undo, "text-undo", undo, "Ctrl Z"),
                Item("Cut", () => { if (field is TextBox box) box.CutSelectionToClipboard(); else (field as RichEditBox)?.Document.Selection.Cut(); }, null, "text-cut", selected && writes, "Ctrl X"),
                Item("Copy", () =>
                {
                    if (field is TextBox box) box.CopySelectionToClipboard();
                    else if (field is RichEditBox rich) rich.Document.Selection.Copy();
                    else (field as TextBlock)?.CopySelectionToClipboard();
                }, LineIcon.Copy, "text-copy", selected, "Ctrl C"),
                Item("Paste", () => { if (paste is not null) paste(); else (field as TextBox)?.PasteFromClipboard(); }, null, "text-paste", writes, "Ctrl V"),
                Item("Select all", () =>
                {
                    if (field is TextBox box) box.SelectAll();
                    else if (field is RichEditBox rich) rich.Document.Selection.Expand(Microsoft.UI.Text.TextRangeUnit.Story);
                    else (field as TextBlock)?.SelectAll();
                }, null, "text-select-all", keys: "Ctrl A"));
        });
        menu.Opening += (_, _) =>
        {
            foreach (var item in menu.Items) item.AllowFocusOnInteraction = false;
        };
        menu.Opened += (_, _) => TextMenuIsOpen = true;
        menu.Closed += (_, _) => TextMenuIsOpen = false;
        return menu;
    }

    /// The field it is over is still being edited (`MarkdownEditor.EndEditingIfLeft`).
    public static bool TextMenuIsOpen { get; private set; }

    public static MenuFlyout Menu(params MenuFlyoutItemBase?[] items)
    {
        var menu = Motion.Opens(new MenuFlyout());
        if (UsesTintedOverlays) menu.MenuFlyoutPresenterStyle = OverlayStyle<MenuFlyoutPresenter>();
        foreach (var item in items) if (item is not null) menu.Items.Add(item);
        menu.Opening += (_, _) => Tidy(menu.Items);
        return menu;
    }

    /// Hides what the lines that are not shown leave behind: a submenu without a line, and a
    /// separator with nothing before or after it.
    public static void Tidy(IList<MenuFlyoutItemBase> items)
    {
        // A heading starts where the icons do, not where the words after them do.
        var icons = items.Any(item => item is MenuFlyoutItem { Icon: not null } or MenuFlyoutSubItem { Icon: not null });
        foreach (var heading in items.Where(item => item.Tag is "heading")) heading.Translation = new System.Numerics.Vector3(icons ? -28 : 0, 0, 0);
        MenuFlyoutSeparator? waiting = null;
        var any = false;
        foreach (var item in items)
        {
            if (item is MenuFlyoutSeparator line)
            {
                line.Visibility = Visibility.Collapsed;
                if (any) waiting = line;
                continue;
            }
            if (item is MenuFlyoutSubItem sub)
            {
                Tidy(sub.Items);
                sub.Visibility = sub.Items.Any(inner => inner.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (item.Visibility != Visibility.Visible) continue;
            any = true;
            if (waiting is null) continue;
            waiting.Visibility = Visibility.Visible;
            waiting = null;
        }
    }

    public static Brush OverlayBackground()
    {
        if (!UsesTintedOverlays) return SolidLayer;
        var neutral = ToHex(Theme.Raised.Color);
        return HexBrush(Hsb.Mix(neutral, OverlayTint!, IsDark ? 0.17 : 0.10));
    }

    public static Style OverlayStyle<T>() where T : Control
    {
        var style = new Style(typeof(T));
        style.Setters.Add(new Setter(Control.BackgroundProperty, OverlayBackground()));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, SurfaceStroke));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6)));
        return style;
    }

    public static MenuFlyoutSeparator Separator() => new();

    /// A shortcut as a small key: "Ctrl N".
    public static Border KeyCap(string keys) => new()
    {
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 0, 5, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = Small(keys, TextSecondary),
    };

    /// A menu's heading: a line that can't be chosen, in the second text color and not a disabled line's gray.
    public static MenuFlyoutItem Header(string text)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = false, FontSize = 12, FontWeight = FontWeights.SemiBold, Tag = "heading" };
        item.Resources["MenuFlyoutItemForegroundDisabled"] = TextSecondary;
        return item;
    }

    public static ScrollViewer Scroll(UIElement content, bool horizontal = false) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        HorizontalScrollMode = horizontal ? ScrollMode.Enabled : ScrollMode.Disabled,
        VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
        VerticalScrollMode = horizontal ? ScrollMode.Disabled : ScrollMode.Enabled,
    };

    public static Microsoft.UI.Xaml.Shapes.Ellipse Dot(Color color, double size = 8) => new()
    {
        Width = size,
        Height = size,
        Fill = Solid(color),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// For a field to search or type an address in. Where Windows shows typing suggestions, they would
    /// take the first Escape; IsTextPredictionEnabled doesn't stop that, a search scope does.
    public static InputScope NoSuggestions() => new() { Names = { new InputScopeName(InputScopeNameValue.Search) } };

    public static void Flyout(FrameworkElement anchor, UIElement content, FlyoutPlacementMode placement = FlyoutPlacementMode.Bottom, Action? closed = null)
    {
        var flyout = Motion.Opens(new Flyout { Content = content, Placement = placement });
        Cursors.Watch(content);
        if (closed is not null) flyout.Closed += (_, _) => closed();
        flyout.ShowAt(anchor);
    }
}

/// The three looks of a button with words, and the red one for what deletes.
public enum ButtonKind
{
    /// Raised fill, a Strong line edge.
    Second,
    /// The ink as the fill. One at most per view.
    Primary,
    /// No edge, Second text, the Hover fill under the pointer.
    Quiet,
    /// Primary in the Late colour, for a delete that has been asked for.
    Danger,
}

public static class Accent
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();
    public static Color SystemColor => SystemSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
    private static (Color Light, Color Dark)? applied;

    /// The colour a choice stands for, before it is made readable; null is the app's own blue.
    public static Color? Chosen(AccentChoice choice, string? projectColor) => choice switch
    {
        AccentChoice.Project => projectColor is { Length: > 0 } token ? Ui.Token(token) : null,
        AccentChoice.System => SystemColor,
        _ => choice.Hex() is { } hex ? Ui.Hex(hex) : null,
    };

    /// <summary>
    /// Sets the accent from the setting: one colour, or with Project the open project's own
    /// (`projectColor`, its token), brought to 4.5 to 1 on the page in each theme. Called on every
    /// render, so a call that changes nothing does nothing.
    /// </summary>
    public static void Apply(ResourceDictionary resources, AppSettings settings, string? projectColor = null)
    {
        Theme.SetAccent(Chosen(settings.Choice(SettingKey.Accent, AccentChoice.Project), projectColor));
        var (light, dark) = (Theme.Accent.Of(false).Color, Theme.Accent.Of(true).Color);
        if (applied == (light, dark)) return;
        applied = (light, dark);
        // What Theme's resources don't name still follows: WinUI makes its accent brushes from these,
        // the light theme from Dark1 and the dark theme from Light2.
        resources["SystemAccentColor"] = light;
        resources["SystemAccentColorDark1"] = light;
        resources["SystemAccentColorDark2"] = Ui.Darken(light, 0.2);
        resources["SystemAccentColorDark3"] = Ui.Darken(light, 0.4);
        resources["SystemAccentColorLight1"] = Ui.Lighten(light, 0.3);
        resources["SystemAccentColorLight2"] = dark;
        resources["SystemAccentColorLight3"] = Ui.Lighten(dark, 0.3);
    }
}

/// <summary>
/// A menu's line with a check mark at its right while it is on, where the design has it. The
/// system's own checked items keep a column for the mark at the left, which pushes every line in.
/// The menu closes on a click and is built again as it opens, so the state never changes in place.
/// </summary>
public sealed partial class CheckItem : MenuFlyoutItem
{
    private readonly bool isOn;

    public CheckItem(bool isOn, string shortcut = "")
    {
        this.isOn = isOn;
        KeyboardAcceleratorTextOverride = isOn ? shortcut.Length > 0 ? $"\u2713  {shortcut}" : "\u2713" : shortcut;
        if (isOn && shortcut.Length == 0)
        {
            foreach (var state in new[] { "", "PointerOver", "Pressed" }) Resources[$"MenuFlyoutItemKeyboardAcceleratorTextForeground{state}"] = Ui.Accent;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(CheckItem item) : MenuFlyoutItemAutomationPeer(item), IToggleProvider
    {
        public ToggleState ToggleState => item.isOn ? ToggleState.On : ToggleState.Off;
        public void Toggle() => Invoke();
        protected override object GetPatternCore(PatternInterface pattern) => pattern == PatternInterface.Toggle ? this : base.GetPatternCore(pattern);
        protected override string GetAcceleratorKeyCore() => "";
    }
}
