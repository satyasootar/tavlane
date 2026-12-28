using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Tavlane.App;

/// <summary>
/// One colour of the app: a light and a dark value, both opaque, each one brush for the whole app.
/// In a high contrast theme it is the system colour named with it, so the user's own colours show.
/// </summary>
public sealed class Tone
{
    private readonly SolidColorBrush light;
    private readonly SolidColorBrush dark;
    private readonly UIElementType system;

    internal Tone(uint light, uint dark, UIElementType system)
    {
        this.light = new SolidColorBrush(Theme.Rgb(light));
        this.dark = new SolidColorBrush(Theme.Rgb(dark));
        this.system = system;
    }

    public Color Color => Theme.HighContrast ? Theme.System(system) : Ui.IsDark ? dark.Color : light.Color;
    public SolidColorBrush Brush => Theme.HighContrast ? Ui.Solid(Theme.System(system)) : Ui.IsDark ? dark : light;

    /// The brush of one theme, whatever the app shows now: what the control resources are made of.
    internal SolidColorBrush Of(bool isDark) => isDark ? dark : light;

    /// Changes the colour in place, so everything already drawn with the brush follows.
    internal void Set(Color lightColor, Color darkColor)
    {
        if (light.Color != lightColor) light.Color = lightColor;
        if (dark.Color != darkColor) dark.Color = darkColor;
    }
}

/// <summary>
/// The app's colours and the look of its controls (OB-46). Every colour of the interface is in
/// this table; a page asks <see cref="Ui"/> for a brush and never writes a colour. Code keeps its
/// own shades (<c>CodeColors</c>), and labels and projects their palette (<c>Palette</c>).
/// <see cref="Install"/> gives the WinUI controls the same colours through their own resources,
/// per theme, so a switch between light and dark needs no restart.
/// </summary>
public static class Theme
{
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly UISettings SystemSettings = new();

    public static bool HighContrast => Accessibility.HighContrast;

    internal static Color System(UIElementType type) => SystemSettings.UIElementColor(type);

    internal static Color Rgb(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // Surfaces.
    public static readonly Tone Window = new(0xF6F6F4, 0x101010, UIElementType.Window);
    public static readonly Tone Page = new(0xFFFFFF, 0x181817, UIElementType.Window);
    public static readonly Tone Raised = new(0xFFFFFF, 0x212120, UIElementType.Window);
    public static readonly Tone Sunk = new(0xFAFAF9, 0x141413, UIElementType.Window);
    public static readonly Tone Hover = new(0xF1F1EF, 0x222221, UIElementType.ButtonFace);
    public static readonly Tone Selected = new(0xE8E8E5, 0x2B2B29, UIElementType.ButtonFace);
    // Lines.
    public static readonly Tone Line = new(0xE9E9E6, 0x292927, UIElementType.WindowText);
    public static readonly Tone StrongLine = new(0xD6D6D2, 0x3B3B38, UIElementType.WindowText);
    // Text.
    public static readonly Tone Text = new(0x1B1B19, 0xEDEDEA, UIElementType.WindowText);
    public static readonly Tone Text2 = new(0x585853, 0xB3B3AD, UIElementType.WindowText);
    public static readonly Tone Text3 = new(0x6D6D67, 0x94948D, UIElementType.GrayText);
    // The accent: selection, focus, and live agent work. Accent.Apply sets it from the setting.
    public static readonly Tone Accent = new(DefaultAccentLight, DefaultAccentDark, UIElementType.Highlight);
    public static readonly Tone AccentWash = new(0xEAF0FE, 0x1E2943, UIElementType.Window);
    /// What is written on the accent.
    public static readonly Tone OnAccent = new(0xFFFFFF, 0x181817, UIElementType.HighlightText);
    // Meaning, always beside a word or an icon.
    public static readonly Tone Late = new(0xC2362F, 0xFF8A80, UIElementType.WindowText);
    public static readonly Tone InProgress = new(0xB85A12, 0xF0A063, UIElementType.WindowText);
    public static readonly Tone Today = new(0x8A5B00, 0xE5BD62, UIElementType.WindowText);
    public static readonly Tone Done = new(0x2B7A4B, 0x74CC95, UIElementType.WindowText);
    public static readonly Tone Review = new(0x0C7480, 0x62C6D2, UIElementType.WindowText);
    public static readonly Tone Pink = new(0xB2357C, 0xEE8DC0, UIElementType.WindowText);
    public static readonly Tone Violet = new(0x6B4FC0, 0xB7A3FA, UIElementType.WindowText);
    /// The card in the logo. It follows neither the accent nor the project's theme.
    public static readonly Tone Logo = new(DefaultAccentLight, DefaultAccentDark, UIElementType.WindowText);
    /// The blue of a label, whatever the accent is.
    private static readonly Tone LabelBlue = new(DefaultAccentLight, DefaultAccentDark, UIElementType.WindowText);

    /// The colour of a label, one value for each theme. A name from before the eight, or a hex value, is as it was.
    public static Color Label(string token) => token switch
    {
        "blue" => LabelBlue.Color,
        "teal" => Review.Color,
        "green" => Done.Color,
        "yellow" => Today.Color,
        "orange" => InProgress.Color,
        "red" => Late.Color,
        "pink" => Pink.Color,
        "purple" => Violet.Color,
        _ => Ui.Token(token),
    };

    /// The knob of a switch, white in both themes.
    private static readonly Tone Knob = new(0xFFFFFF, 0xFFFFFF, UIElementType.Window);
    /// A primary button under the pointer: the ink, a little towards the page.
    private static readonly Tone TextHover = new(0x363634, 0xD3D3D1, UIElementType.WindowText);

    public const uint DefaultAccentLight = 0x2C5BDB;
    public const uint DefaultAccentDark = 0x8CABFF;

    private static readonly SolidColorBrush scrimLight = new(Color.FromArgb(0x38, 0x1B, 0x1B, 0x19));
    private static readonly SolidColorBrush scrimDark = new(Color.FromArgb(0x80, 0, 0, 0));
    private static readonly SolidColorBrush disabledTextLight = new(Color.FromArgb(0x66, 0x1B, 0x1B, 0x19));
    private static readonly SolidColorBrush disabledTextDark = new(Color.FromArgb(0x66, 0xED, 0xED, 0xEA));
    private static readonly SolidColorBrush clear = new(Colors.Transparent);

    /// What dims the window behind a dialog or the search: the one see-through brush of the table.
    public static Brush Scrim => Ui.IsDark ? scrimDark : scrimLight;

    /// Text of a control that is off: the ink at 40 percent.
    public static Brush DisabledText => Ui.IsDark ? disabledTextDark : disabledTextLight;

    /// <summary>
    /// The contrast of two opaque colours, 1 to 21 (WCAG).
    /// </summary>
    public static double Contrast(Color one, Color other)
    {
        var (a, b) = (Luminance(one), Luminance(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    /// <summary>
    /// `color` moved towards black (on a light ground) or white (on a dark one) just far enough to
    /// read at 4.5 to 1 on `ground`. A colour that reads already is returned as it is.
    /// </summary>
    public static Color Readable(Color color, Color ground, double least = 4.5)
    {
        var towardsWhite = Luminance(ground) < 0.5;
        for (var step = 0; step <= 20 && Contrast(color, ground) < least; step++)
        {
            color = towardsWhite ? Ui.Lighten(color, 0.08) : Ui.Darken(color, 0.08);
        }
        return color;
    }

    /// Black, or white on a dark ground, at an opacity: what is written and drawn over a project theme.
    public static Color Ink(bool onDark, double opacity)
    {
        var alpha = (byte)Math.Round(255 * Math.Clamp(opacity, 0, 1));
        return onDark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);
    }

    public static Color Mix(Color from, Color to, double amount) => Color.FromArgb(0xFF,
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    /// <summary>
    /// Sets the accent from one colour: per theme the colour brought to 4.5 to 1 on the page, and
    /// its wash. Null is the app's own blue. The brushes are changed in place, so nothing is rebuilt.
    /// </summary>
    public static void SetAccent(Color? color)
    {
        if (color is not { } chosen)
        {
            Accent.Set(Rgb(DefaultAccentLight), Rgb(DefaultAccentDark));
            AccentWash.Set(Rgb(0xEAF0FE), Rgb(0x1E2943));
            return;
        }
        var (pageLight, pageDark) = (Page.Of(false).Color, Page.Of(true).Color);
        var (light, dark) = (Readable(chosen, pageLight), Readable(chosen, pageDark));
        Accent.Set(light, dark);
        AccentWash.Set(Mix(pageLight, light, 0.10), Mix(pageDark, dark, 0.16));
    }

    /// <summary>
    /// Adds the WinUI controls with the table's colours, once, at start: a dictionary with a part per
    /// theme, inside the controls' own. Beside it, only the theme Windows is in gets them: a light
    /// app on a dark Windows had the controls' own light colours. High contrast has no part, so
    /// there the controls keep the system's colours.
    /// </summary>
    public static void Install(ResourceDictionary resources)
    {
        var controls = new Microsoft.UI.Xaml.Controls.XamlControlsResources();
        var colors = new ResourceDictionary();
        colors.ThemeDictionaries["Light"] = Build(isDark: false);
        colors.ThemeDictionaries["Dark"] = Build(isDark: true);
        controls.MergedDictionaries.Add(colors);
        resources.MergedDictionaries.Add(controls);
        var overrides = new ResourceDictionary();
        overrides["ControlCornerRadius"] = new CornerRadius(6);
        overrides["OverlayCornerRadius"] = new CornerRadius(10);
        overrides["ControlContentThemeFontSize"] = 13.0;
        overrides["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        overrides["ButtonPadding"] = new Thickness(9, 4, 9, 5);
        resources.MergedDictionaries.Add(overrides);
    }

    private static ResourceDictionary Build(bool isDark)
    {
        var part = new ResourceDictionary();
        void Set(Brush brush, params string[] keys)
        {
            foreach (var key in keys) part[key] = brush;
        }
        void Tone(Tone tone, params string[] keys) => Set(tone.Of(isDark), keys);
        // A key and its PointerOver and Pressed forms.
        static string[] States(params string[] keys) =>
            keys.SelectMany(key => new[] { key, key + "PointerOver", key + "Pressed" }).ToArray();
        var disabledText = isDark ? disabledTextDark : disabledTextLight;

        // The names the controls' templates ask for directly.
        Tone(Text, "TextFillColorPrimaryBrush", "DefaultTextForegroundThemeBrush");
        Tone(Text2, "TextFillColorSecondaryBrush");
        Tone(Text3, "TextFillColorTertiaryBrush");
        Set(disabledText, "TextFillColorDisabledBrush");
        Tone(Raised, "ControlFillColorDefaultBrush", "ControlFillColorInputActiveBrush", "CardBackgroundFillColorDefaultBrush",
            "AcrylicBackgroundFillColorDefaultBrush", "AcrylicInAppFillColorDefaultBrush", "LayerFillColorAltBrush",
            "SolidBackgroundFillColorQuarternaryBrush");
        Tone(Hover, "ControlFillColorSecondaryBrush", "SubtleFillColorSecondaryBrush");
        Tone(Selected, "ControlFillColorTertiaryBrush", "SubtleFillColorTertiaryBrush");
        Tone(Sunk, "ControlFillColorDisabledBrush", "CardBackgroundFillColorSecondaryBrush", "SolidBackgroundFillColorSecondaryBrush",
            "SolidBackgroundFillColorTertiaryBrush");
        Tone(Page, "LayerFillColorDefaultBrush", "ApplicationPageBackgroundThemeBrush");
        Tone(Window, "SolidBackgroundFillColorBaseBrush");
        Tone(Line, "DividerStrokeColorDefaultBrush", "CardStrokeColorDefaultBrush", "ControlStrokeColorSecondaryBrush");
        Tone(StrongLine, "ControlStrokeColorDefaultBrush", "ControlStrongStrokeColorDefaultBrush", "SurfaceStrokeColorDefaultBrush",
            "SurfaceStrokeColorFlyoutBrush", "ControlElevationBorderBrush", "CircleElevationBorderBrush");
        Tone(Accent, "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
            "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
            "AccentControlElevationBorderBrush", "SystemControlHighlightAccentBrush");
        Tone(OnAccent, "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush", "TextOnAccentFillColorSelectedTextBrush");

        // Focus: a 2 px ring in the accent, 1 px outside the control. The inner ring is not drawn.
        Tone(Accent, "SystemControlFocusVisualPrimaryBrush", "FocusStrokeColorOuterBrush");
        Set(clear, "SystemControlFocusVisualSecondaryBrush", "FocusStrokeColorInnerBrush");

        // Button: the Second kind is what a plain Button is. Raised, a Strong line edge.
        Tone(Raised, "ButtonBackground", "ButtonBackgroundDisabled", "ToggleButtonBackground", "ToggleButtonBackgroundDisabled");
        Tone(Hover, "ButtonBackgroundPointerOver", "ToggleButtonBackgroundPointerOver");
        Tone(Selected, "ButtonBackgroundPressed", "ToggleButtonBackgroundPressed");
        Tone(StrongLine, States("ButtonBorderBrush", "ToggleButtonBorderBrush", "ToggleButtonBorderBrushChecked"));
        Tone(StrongLine, "ButtonBorderBrushDisabled", "ToggleButtonBorderBrushDisabled", "ToggleButtonBorderBrushCheckedDisabled");
        Tone(Text, States("ButtonForeground", "ToggleButtonForeground", "ToggleButtonForegroundChecked"));
        Set(disabledText, "ButtonForegroundDisabled", "ToggleButtonForegroundDisabled", "ToggleButtonForegroundCheckedDisabled");
        // A pressed-in toggle is the Selected fill, not the accent.
        Tone(Selected, States("ToggleButtonBackgroundChecked"));
        Tone(Selected, "ToggleButtonBackgroundCheckedDisabled");
        // The accent button is the Primary kind: the ink as the fill, the page as the text.
        Tone(Text, "AccentButtonBackground", "AccentButtonBackgroundPressed", "AccentButtonBackgroundDisabled");
        Tone(TextHover, "AccentButtonBackgroundPointerOver");
        Tone(Page, States("AccentButtonForeground"));
        Tone(Page, "AccentButtonForegroundDisabled");
        Set(clear, States("AccentButtonBorderBrush"));
        Set(clear, "AccentButtonBorderBrushDisabled");
        Tone(Accent, States("HyperlinkButtonForeground"));

        // Text fields, and the boxes built on them.
        Tone(Raised, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Tone(Sunk, "TextControlBackgroundDisabled");
        Tone(StrongLine, "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushDisabled",
            "TextControlElevationBorderBrush");
        Tone(Accent, "TextControlBorderBrushFocused", "TextControlElevationBorderFocusedBrush", "TextControlSelectionHighlightColor");
        Tone(Text, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused");
        Tone(Text3, "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused");
        Set(disabledText, "TextControlForegroundDisabled", "TextControlPlaceholderForegroundDisabled");
        Tone(Text2, States("TextControlButtonForeground"));
        Tone(Text2, "TextControlHeaderForeground");

        Tone(Raised, "ComboBoxBackground", "ComboBoxBackgroundFocused", "ComboBoxDropDownBackground");
        Tone(Hover, "ComboBoxBackgroundPointerOver", "ComboBoxItemBackgroundPointerOver");
        Tone(Selected, "ComboBoxBackgroundPressed", "ComboBoxItemBackgroundPressed", "ComboBoxItemBackgroundSelected",
            "ComboBoxItemBackgroundSelectedPointerOver", "ComboBoxItemBackgroundSelectedPressed");
        Tone(Sunk, "ComboBoxBackgroundDisabled");
        Tone(StrongLine, States("ComboBoxBorderBrush"));
        Tone(StrongLine, "ComboBoxBorderBrushDisabled", "ComboBoxBorderBrushFocused", "ComboBoxDropDownBorderBrush");
        Tone(Text, States("ComboBoxForeground", "ComboBoxItemForeground", "ComboBoxItemForegroundSelected"));
        Tone(Text, "ComboBoxForegroundFocused");
        Tone(Text3, States("ComboBoxPlaceHolderForeground"));
        Tone(Text2, "ComboBoxDropDownGlyphForeground");
        Tone(Accent, "ComboBoxItemPillFillBrush");

        // Switch: the accent when on, a Strong line track when off, a white knob.
        Tone(Accent, States("ToggleSwitchFillOn", "ToggleSwitchStrokeOn"));
        Tone(StrongLine, States("ToggleSwitchFillOff", "ToggleSwitchStrokeOff"));
        Tone(Knob, States("ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOff"));
        Tone(Text, "ToggleSwitchContentForeground", "ToggleSwitchHeaderForeground");

        // A ticked box is ink, as a primary button is: the accent marks what is chosen, not what is done.
        Tone(Text, States("CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
            "CheckBoxCheckBackgroundFillIndeterminate", "CheckBoxCheckBackgroundStrokeIndeterminate",
            "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke"));
        Tone(Page, States("CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundIndeterminate", "RadioButtonCheckGlyphFill"));
        Tone(Raised, "CheckBoxCheckBackgroundFillUnchecked", "RadioButtonOuterEllipseFill");
        Tone(Hover, "CheckBoxCheckBackgroundFillUncheckedPointerOver", "RadioButtonOuterEllipseFillPointerOver");
        Tone(Selected, "CheckBoxCheckBackgroundFillUncheckedPressed", "RadioButtonOuterEllipseFillPressed");
        Tone(Text3, States("CheckBoxCheckBackgroundStrokeUnchecked", "RadioButtonOuterEllipseStroke"));
        Tone(Text, States("CheckBoxForegroundUnchecked", "CheckBoxForegroundChecked", "CheckBoxForegroundIndeterminate", "RadioButtonForeground"));

        // Menus and popovers: Raised, a Strong line edge. The corners are OverlayCornerRadius.
        Tone(Raised, "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground", "ToolTipBackground", "ToolTipBackgroundBrush",
            "ContentDialogBackground", "ContentDialogTopOverlay", "CommandBarOverflowPresenterBackground", "CommandBarFlyoutBackground",
            "TeachingTipBackgroundBrush", "CalendarViewBackground", "DatePickerFlyoutPresenterBackground");
        Tone(StrongLine, "MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush", "ToolTipBorderBrush", "ContentDialogBorderBrush",
            "CommandBarOverflowPresenterBorderBrush", "CalendarViewBorderBrush", "DatePickerFlyoutPresenterBorderBrush");
        Tone(Line, "MenuFlyoutSeparatorThemeBrush", "MenuFlyoutSeparatorBackground", "ContentDialogSeparatorBorderBrush");
        Tone(Text, "ToolTipForeground", "ToolTipForegroundBrush", "ContentDialogForeground");
        Set(isDark ? scrimDark : scrimLight, "ContentDialogSmokeFill", "SmokeFillColorDefaultBrush");
        Tone(Hover, "MenuFlyoutItemBackgroundPointerOver", "MenuFlyoutSubItemBackgroundPointerOver", "MenuFlyoutSubItemBackgroundSubMenuOpened",
            "ToggleMenuFlyoutItemBackgroundPointerOver", "RadioMenuFlyoutItemBackgroundPointerOver", "MenuBarItemBackgroundPointerOver",
            "AppBarButtonBackgroundPointerOver", "AppBarToggleButtonBackgroundPointerOver",
            "ListViewItemBackgroundPointerOver", "NavigationViewItemBackgroundPointerOver");
        Tone(Selected, "MenuFlyoutItemBackgroundPressed", "MenuFlyoutSubItemBackgroundPressed", "ToggleMenuFlyoutItemBackgroundPressed",
            "RadioMenuFlyoutItemBackgroundPressed", "MenuBarItemBackgroundPressed", "MenuBarItemBackgroundSelected",
            "AppBarButtonBackgroundPressed", "AppBarToggleButtonBackgroundPressed",
            "ListViewItemBackgroundPressed", "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver",
            "ListViewItemBackgroundSelectedPressed", "NavigationViewItemBackgroundPressed", "NavigationViewItemBackgroundSelected",
            "NavigationViewItemBackgroundSelectedPointerOver", "NavigationViewItemBackgroundSelectedPressed");
        Tone(Selected, States("AppBarToggleButtonBackgroundChecked"));
        Tone(Text, States("MenuFlyoutItemForeground", "MenuFlyoutSubItemForeground", "ToggleMenuFlyoutItemForeground",
            "RadioMenuFlyoutItemForeground", "MenuBarItemForeground", "AppBarButtonForeground", "AppBarToggleButtonForeground",
            "AppBarToggleButtonForegroundChecked"));
        Tone(Text, "MenuFlyoutSubItemForegroundSubMenuOpened");
        Set(disabledText, "MenuFlyoutItemForegroundDisabled", "MenuFlyoutSubItemForegroundDisabled", "ToggleMenuFlyoutItemForegroundDisabled",
            "RadioMenuFlyoutItemForegroundDisabled", "AppBarButtonForegroundDisabled");
        Tone(Text3, States("MenuFlyoutItemKeyboardAcceleratorTextForeground"));
        Tone(Text2, States("MenuFlyoutSubItemChevron"));
        Tone(Accent, States("ToggleMenuFlyoutItemCheckGlyphForeground", "RadioMenuFlyoutItemCheckGlyphForeground"));
        Tone(Accent, "ListViewItemSelectionIndicatorBrush", "NavigationViewSelectionIndicatorForeground");

        // The rest that showed the accent.
        Tone(Accent, States("SliderTrackValueFill", "SliderThumbBackground"));
        Tone(StrongLine, States("SliderTrackFill"));
        Tone(Accent, "ProgressBarForeground", "ProgressRingForegroundThemeBrush", "ProgressBarIndeterminateForeground",
            "CalendarViewTodayBackground", "CalendarViewTodayHoverBackground", "CalendarViewTodayPressedBackground",
            "CalendarViewSelectedBorderBrush", "CalendarViewSelectedHoverBorderBrush", "CalendarViewSelectedPressedBorderBrush");
        Tone(OnAccent, "CalendarViewTodayForeground");
        Tone(Line, "ProgressBarBackground", "ProgressRingBackgroundThemeBrush");
        return part;
    }
}
