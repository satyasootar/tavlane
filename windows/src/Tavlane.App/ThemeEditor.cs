using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The project theme panel (OB-51): the sidebar's tone, up to three colours on a field of dots,
/// three palettes, Strength and Grain as sliders, and where the theme shows. Every change is
/// previewed in the real sidebar at once (`AppModel.PreviewTheme`); nothing is written until the
/// panel closes (`Sidebar.Closed` calls `SaveTheme`).
/// </summary>
public static class ThemeEditor
{
    private const double FieldWidth = 262;
    private const double FieldHeight = 176;
    private const double HandleSize = 20;

    private static readonly (string Name, string Id, string[] Colors)[] Presets =
    {
        ("Bright", "bright", new[] { "#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F" }),
        ("Soft", "soft", new[] { "#F4C2C2", "#F8D5B5", "#F6E7A8", "#C8E6C0", "#B8E3DC", "#BBD8F2", "#C9C8F2", "#DCC6EE", "#F1C4DD" }),
        ("Gray", "gray", new[] { "#FFFFFF", "#E4E4E4", "#C4C4C4", "#9C9C9C", "#747474", "#4E4E4E", "#2C2C2C", "#000000" }),
    };

    public static FrameworkElement Build(MainWindow shell, Project project)
    {
        var model = shell.Model;
        var settings = shell.Settings;
        Project draft = project with { ThemeColors = project.ThemeColors.ToList() };
        List<Hsb> Handles(Project from) => SpaceTheme.Colors(from).Take(3).Select(hex => Hsb.FromHex(hex) ?? new Hsb(0.6, 0.5, 0.9)).ToList();
        var handles = Handles(project);
        var selected = 0;
        var palette = 0;
        var syncing = false;
        // What the functions below write to, made before the first of them can run.
        var strengthTrack = new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5) };
        Slider strength = null!, grain = null!;
        TextBlock strengthValue = null!, grainValue = null!;
        Button noColour = null!;
        var paletteTabs = new List<Button>();
        // A button is 6 px wider than its colour, for the ring of the chosen one.
        var swatches = new Grid { Margin = new Thickness(-3) };
        for (var index = 0; index < 9; index++) swatches.ColumnDefinitions.Add(new ColumnDefinition());
        var root = new StackPanel { Spacing = 13, Padding = new Thickness(16, 14, 16, 12), Width = 296 }.Id("theme-editor", "Project theme");

        void Close() => model.ThemeEditorProjectId = null;

        // 1. Whose theme, and close.
        var heading = Ui.Text(string.IsNullOrWhiteSpace(project.Name) ? "Theme of the new project" : $"Theme of {project.Name}", 13, FontWeights.SemiBold);
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(Ui.Columns("*,auto", heading, Ui.IconButton(LineIcon.Close, "Close", Close, "Esc").Id("theme-close").Margin(0, 0, -6, 0)));

        // 2. The sidebar's tone. The page keeps the app's theme.
        var modes = new[] { ThemeMode.Auto, ThemeMode.Light, ThemeMode.Dark };
        Action<int> markMode = _ => { };
        var (modeRow, modeMark) = Segments("Sidebar light or dark", equal: true, new[]
        {
            ("Match app", "theme-mode-auto"), ("Light", "theme-mode-light"), ("Dark", "theme-mode-dark"),
        }, index =>
        {
            draft.ThemeMode = modes[index];
            markMode(index);
            Publish();
        });
        markMode = modeMark;
        root.Children.Add(modeRow);

        // 3. The colour field: the angle is the hue, the distance from the middle how strong the colour is.
        var field = new Canvas
        {
            Width = FieldWidth,
            Height = FieldHeight,
            Background = Ui.Transparent,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        }.Id("theme-field", "Colour field. Left and right change the hue, up and down change how strong it is. 1, 2, and 3 choose a colour.");
        var dotMatrix = new Image { Width = FieldWidth, Height = FieldHeight, IsHitTestVisible = false };
        field.Children.Add(dotMatrix);
        var handleLayer = new Canvas { IsHitTestVisible = false };
        field.Children.Add(handleLayer);

        var center = new Windows.Foundation.Point(FieldWidth / 2, FieldHeight / 2);
        var radius = Math.Min(FieldWidth, FieldHeight) / 2 - 14;
        dotMatrix.Source = DotMatrixField(radius, shell.Content?.XamlRoot?.RasterizationScale ?? 1.0);
        root.Loaded += (_, _) =>
        {
            if (root.XamlRoot is not { } xamlRoot) return;
            dotMatrix.Source = DotMatrixField(radius, xamlRoot.RasterizationScale);
            xamlRoot.Changed += (_, _) => dotMatrix.Source = DotMatrixField(radius, xamlRoot.RasterizationScale);
        };

        // A thin dashed line joins the colours in order, under the handles.
        var joining = new Polyline
        {
            Stroke = Ui.TextTertiary,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 3 },
        };
        handleLayer.Children.Add(joining);
        var markers = new Border[3];
        var dragging = (int?)null;
        for (var i = 0; i < markers.Length; i++)
        {
            // A white ring, and a thin dark line around it so it shows on a light field.
            markers[i] = new Border
            {
                Width = HandleSize,
                Height = HandleSize,
                CornerRadius = new CornerRadius(HandleSize / 2),
                BorderThickness = new Thickness(1),
                BorderBrush = Ui.Solid(Theme.Ink(false, 0.3)),
                Child = new Ellipse { Fill = new SolidColorBrush(), Stroke = Ui.Solid(Colors.White), StrokeThickness = 2.5 },
            };
            handleLayer.Children.Add(markers[i]);
        }

        var count = Ui.Small("", Ui.TextSecondary);
        count.VerticalAlignment = VerticalAlignment.Center;
        Button removeButton = null!, addButton = null!;
        removeButton = Ui.IconButton(LineIcon.Minimize, "Remove the chosen colour", () =>
        {
            if (handles.Count <= 1) return;
            handles.RemoveAt(Math.Min(selected, handles.Count - 1));
            selected = Math.Min(selected, handles.Count - 1);
            // The button that was pressed may be off now: the keyboard stays in the panel.
            if (handles.Count == 1) addButton.Focus(FocusState.Programmatic);
            RenderHandles();
            Publish();
        }).Id("theme-remove");
        addButton = Ui.IconButton(LineIcon.Plus, "Add a colour", () =>
        {
            if (handles.Count >= markers.Length) return;
            var last = handles[^1];
            // The new colour sits 65 degrees further round.
            handles.Add(new Hsb((last.Hue + 65.0 / 360) % 1, Math.Max(0.35, last.Saturation), last.Brightness));
            selected = handles.Count - 1;
            if (handles.Count == markers.Length) removeButton.Focus(FocusState.Programmatic);
            if (draft.ThemeIntensity == 0) SetIntensity(50);
            RenderHandles();
            Publish();
        }).Id("theme-add");
        var countRow = Ui.Columns("*,auto,auto", count, removeButton, addButton);
        countRow.Height = 36;
        countRow.Padding = new Thickness(12, 0, 6, 0);
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Ui.Sunk,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            Child = Ui.Column(0, field, new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = countRow }),
        });

        // 4. Palettes, No colour, and the swatches of the chosen palette.
        var paletteRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        for (var index = 0; index < Presets.Length; index++)
        {
            var at = index;
            var tab = Ui.Button(Presets[index].Name, () =>
            {
                palette = at;
                RenderSwatches();
            }, kind: ButtonKind.Quiet).Id($"theme-palette-{Presets[index].Id}", $"{Presets[index].Name} palette");
            paletteTabs.Add(tab);
            paletteRow.Children.Add(tab);
        }
        noColour = Ui.Button("No colour", () => SetIntensity(0), kind: ButtonKind.Quiet).Tip("Draw this project without a colour").Id("theme-no-color").Margin(0, 0, -9, 0);
        root.Children.Add(Ui.Column(8, Ui.Columns("*,auto", paletteRow, noColour), swatches));

        // 5 and 6. Strength and Grain: real sliders over a track that shows what they do.
        FrameworkElement strengthBlock, grainBlock;
        (strengthBlock, strength, strengthValue) = Range("Strength", "theme-intensity", new Border { Background = strengthTrack });
        strength.ValueChanged += (_, e) =>
        {
            if (!syncing) SetIntensity(e.NewValue);
        };
        root.Children.Add(strengthBlock);

        // The grain's track: the grain itself, uncovered from left to right.
        var cover = new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5) };
        var sunk = Theme.Sunk.Color;
        cover.GradientStops.Add(new GradientStop { Color = sunk, Offset = 0 });
        cover.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, sunk.R, sunk.G, sunk.B), Offset = 1 });
        var grainTrack = new Grid { Background = Ui.Sunk };
        grainTrack.Children.Add(new Image { Source = ThemeBackdrop.Noise, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Right });
        grainTrack.Children.Add(new Border { Background = cover });
        (grainBlock, grain, grainValue) = Range("Grain", "theme-grain", grainTrack);
        grain.ValueChanged += (_, e) =>
        {
            if (!syncing) SetGrain(e.NewValue);
        };
        root.Children.Add(grainBlock);

        // 7. Where the theme shows. This one is the app's setting, for all projects.
        var scopes = new[] { ThemeTint.Window, ThemeTint.Sidebar, ThemeTint.Off };
        Action<int> markScope = _ => { };
        var (scopeRow, scopeMark) = Segments("Where the theme shows", equal: false, new[]
        {
            ("Sidebar and window", "theme-scope-window"), ("Sidebar", "theme-scope-sidebar"), ("Off", "theme-scope-off"),
        }, index =>
        {
            settings.Set(SettingKey.ThemeTint, scopes[index].ToString().ToLowerInvariant());
            markScope(index);
        });
        markScope = scopeMark;
        scopeRow.Id("theme-scope", "Where the theme shows");
        var showIn = Ui.Text("Show in", 13, FontWeights.Medium);
        root.Children.Add(new Border
        {
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0),
            Child = Ui.Column(7, Ui.Columns("*,auto", showIn, Ui.Small("all projects")), scopeRow),
        });

        // 8. Reset takes the theme away: the project has the look its own colour gives it. Done closes, which saves.
        var reset = Ui.Button("Reset", () =>
        {
            var plain = new Project();
            draft = project with { ThemeColors = new(), ThemeMode = plain.ThemeMode, ThemeIntensity = plain.ThemeIntensity, ThemeGrain = plain.ThemeGrain };
            handles = Handles(draft);
            selected = 0;
            SyncAll();
            // Without the handles' colours, so the project really has no theme of its own again.
            model.PreviewTheme(draft with { });
        }, kind: ButtonKind.Quiet).Tip("The look without a theme").Id("theme-reset").Margin(-9, 0, 0, 0);
        var done = Ui.Button("Done", Close, accent: true).Id("theme-done");
        root.Children.Add(Ui.Columns("auto,*,auto", reset, null, done));

        void Publish()
        {
            draft.ThemeColors = handles.Select(handle => handle.Hex).ToList();
            draft.Color = draft.ThemeColors[0];
            model.PreviewTheme(draft with { });
            SyncStrengthTrack();
        }

        void SetIntensity(double value)
        {
            var clamped = (long)Math.Clamp(Math.Round(value), 0, 100);
            if (draft.ThemeIntensity == clamped) return;
            draft.ThemeIntensity = clamped;
            SyncSliders();
            RenderSwatches();
            Publish();
        }

        void SetGrain(double value)
        {
            var clamped = (long)Math.Clamp(Math.Round(value), 0, 100);
            if (draft.ThemeGrain == clamped) return;
            draft.ThemeGrain = clamped;
            SyncSliders();
            Publish();
        }

        void SyncSliders()
        {
            syncing = true;
            strength.Value = draft.ThemeIntensity;
            grain.Value = draft.ThemeGrain;
            syncing = false;
            strengthValue.Text = draft.ThemeIntensity == 0 ? "Off" : $"{draft.ThemeIntensity}%";
            grainValue.Text = draft.ThemeGrain == 0 ? "Off" : $"{draft.ThemeGrain}%";
        }

        // The Strength track runs from no colour to the theme's own colours.
        void SyncStrengthTrack()
        {
            var colors = handles.Select(handle => Ui.Hex(handle.Hex)).ToList();
            var stops = strengthTrack.GradientStops;
            while (stops.Count > colors.Count + 1) stops.RemoveAt(stops.Count - 1);
            while (stops.Count < colors.Count + 1) stops.Add(new GradientStop());
            stops[0].Color = Theme.Line.Color;
            stops[0].Offset = 0;
            for (var index = 0; index < colors.Count; index++)
            {
                stops[index + 1].Color = colors[index];
                stops[index + 1].Offset = colors.Count == 1 ? 1 : 0.4 + 0.6 * index / (colors.Count - 1);
            }
        }

        void SyncAll()
        {
            markMode(Array.IndexOf(modes, draft.ThemeMode));
            markScope(Array.IndexOf(scopes, settings.Choice(SettingKey.ThemeTint, ThemeTint.Window)));
            SyncSliders();
            SyncStrengthTrack();
            RenderHandles();
            RenderSwatches();
        }

        void Select(int index)
        {
            selected = index;
            RenderHandles();
        }

        void RenderHandles()
        {
            joining.Points.Clear();
            for (var index = 0; index < markers.Length; index++)
            {
                var active = index < handles.Count;
                var marker = markers[index];
                marker.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (!active) continue;
                ((SolidColorBrush)((Ellipse)marker.Child).Fill).Color = Ui.Hex(handles[index].Hex);
                Canvas.SetZIndex(marker, index == selected ? 2 : 1);
                var spot = Point(handles[index]);
                Canvas.SetLeft(marker, spot.X - HandleSize / 2);
                Canvas.SetTop(marker, spot.Y - HandleSize / 2);
                // The chosen handle is 25 px: it grows there, the one it was shrinks back.
                Motion.Scale(marker, index == selected ? 1.25f : 1f, 160);
                joining.Points.Add(spot);
            }
            joining.Visibility = handles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            count.Text = handles.Count == 1 ? "1 colour" : $"{handles.Count} colours";
            addButton.IsEnabled = handles.Count < markers.Length;
            removeButton.IsEnabled = handles.Count > 1;
            AutomationProperties.SetItemStatus(field, $"Colour {selected + 1} of {handles.Count}, {handles[Math.Min(selected, handles.Count - 1)].Hex}");
        }

        Windows.Foundation.Point Point(Hsb handle)
        {
            var angle = handle.Hue * 2 * Math.PI;
            var distance = handle.Saturation * radius;
            return new(center.X + Math.Cos(angle) * distance, center.Y - Math.Sin(angle) * distance);
        }

        (double Hue, double Saturation) At(Windows.Foundation.Point point)
        {
            var dx = point.X - center.X;
            var dy = center.Y - point.Y;
            var hue = Math.Atan2(dy, dx) / (2 * Math.PI);
            if (hue < 0) hue += 1;
            return (hue, Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / radius));
        }

        // Pressing near a handle takes that handle; pressing elsewhere moves the chosen one there.
        field.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(field).Position;
            var nearest = handles.Select((handle, index) =>
            {
                var spot = Point(handle);
                return (index, distance: Math.Sqrt(Math.Pow(spot.X - point.X, 2) + Math.Pow(spot.Y - point.Y, 2)));
            }).Where(item => item.distance < 22).OrderBy(item => item.distance).Select(item => (int?)item.index).FirstOrDefault();
            dragging = nearest ?? selected;
            Select(dragging.Value);
            field.Focus(FocusState.Pointer);
            field.CapturePointer(e.Pointer);
            if (nearest is null) Drag(point);
            e.Handled = true;
        };
        field.PointerMoved += (_, e) =>
        {
            if (dragging is not null) Drag(e.GetCurrentPoint(field).Position);
        };
        field.PointerReleased += (_, e) =>
        {
            EndDrag();
            field.ReleasePointerCapture(e.Pointer);
        };
        field.PointerCaptureLost += (_, _) => EndDrag();
        field.KeyDown += (_, e) =>
        {
            if (e.Key is >= VirtualKey.Number1 and <= VirtualKey.Number3)
            {
                if (e.Key - VirtualKey.Number1 < handles.Count) Select(e.Key - VirtualKey.Number1);
                e.Handled = true;
                return;
            }
            var color = handles[selected];
            var (turn, reach) = e.Key switch
            {
                VirtualKey.Left => (-0.025, 0.0),
                VirtualKey.Right => (0.025, 0.0),
                VirtualKey.Up => (0.0, 0.05),
                VirtualKey.Down => (0.0, -0.05),
                _ => (0.0, 0.0),
            };
            if (turn == 0 && reach == 0) return;
            AdjustColor(selected, (color.Hue + turn + 1) % 1, Math.Clamp(color.Saturation + reach, 0, 1));
            RenderSwatches();
            e.Handled = true;
        };

        void EndDrag()
        {
            if (dragging is null) return;
            dragging = null;
            RenderSwatches();
        }

        void Drag(Windows.Foundation.Point point)
        {
            if (dragging is not { } index || index >= handles.Count) return;
            var (hue, saturation) = At(point);
            AdjustColor(index, hue, saturation);
        }

        // Moving the first colour turns the others with it; moving another one moves only that.
        void AdjustColor(int index, double hue, double saturation)
        {
            if (draft.ThemeIntensity == 0) SetIntensity(50);
            if (index == 0)
            {
                var old = handles[0];
                var turn = hue - old.Hue;
                var reach = saturation - old.Saturation;
                for (var other = 0; other < handles.Count; other++)
                {
                    var handle = handles[other];
                    handles[other] = other == 0
                        ? handle with { Hue = hue, Saturation = saturation }
                        : handle with { Hue = ((handle.Hue + turn) % 1 + 1) % 1, Saturation = Math.Clamp(handle.Saturation + reach, 0, 1) };
                }
            }
            else
            {
                handles[index] = handles[index] with { Hue = hue, Saturation = saturation };
            }
            RenderHandles();
            Publish();
        }

        // A swatch sets the first colour, and the others keep their distance to it.
        void Recolor(Hsb swatch)
        {
            if (draft.ThemeIntensity == 0) SetIntensity(50);
            var first = handles[0];
            for (var index = 0; index < handles.Count; index++)
            {
                var handle = handles[index];
                handles[index] = swatch.Saturation < 0.05
                    ? new Hsb(handle.Hue, 0, swatch.Brightness)
                    : new Hsb(((swatch.Hue + handle.Hue - first.Hue) % 1 + 1) % 1, Math.Clamp(swatch.Saturation + handle.Saturation - first.Saturation, 0.15, 1), swatch.Brightness);
            }
            handles[0] = swatch;
            RenderHandles();
            RenderSwatches();
            Publish();
        }

        void RenderSwatches()
        {
            for (var index = 0; index < paletteTabs.Count; index++)
            {
                paletteTabs[index].Background = index == palette ? Ui.Selected : Ui.Transparent;
                AutomationProperties.SetItemStatus(paletteTabs[index], index == palette ? "Chosen" : "");
            }
            AutomationProperties.SetItemStatus(noColour, draft.ThemeIntensity == 0 ? "Chosen" : "");
            var keyboard = swatches.Children.OfType<Button>().Select((button, index) => (button, index))
                .FirstOrDefault(item => item.button.FocusState == FocusState.Keyboard);
            swatches.Children.Clear();
            var currentHex = draft.ThemeIntensity == 0 ? null : handles[0].Hex;
            foreach (var hex in Presets[palette].Colors)
            {
                var swatch = Hsb.FromHex(hex) ?? new Hsb(0, 0, 0.5);
                var chosen = string.Equals(currentHex, swatch.Hex, StringComparison.OrdinalIgnoreCase);
                var button = new Button
                {
                    Content = new Grid
                    {
                        Width = 28,
                        Height = 28,
                        Children =
                        {
                            new Ellipse { Margin = new Thickness(3), Fill = Ui.HexBrush(hex), Stroke = Ui.StrongLine, StrokeThickness = 1 },
                            new Ellipse { Stroke = Ui.TextPrimary, StrokeThickness = 1.6, Visibility = chosen ? Visibility.Visible : Visibility.Collapsed },
                        },
                    },
                    Padding = new Thickness(0),
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(14),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    MinWidth = 0,
                    MinHeight = 0,
                }.Tip(hex).Id($"theme-swatch-{hex.TrimStart('#')}", chosen ? $"{hex}, chosen" : hex);
                button.Click += (_, _) => Recolor(swatch);
                Grid.SetColumn(button, swatches.Children.Count);
                swatches.Children.Add(button);
            }
            // The swatches are made again by a pick: the keyboard stays on the one that was pressed.
            if (keyboard.button is not null && keyboard.index < swatches.Children.Count)
                ((Button)swatches.Children[keyboard.index]).Focus(FocusState.Keyboard);
        }

        SyncAll();
        return root;
    }

    /// A few words in a row, one of them chosen: the chosen one is raised. `equal` gives every word
    /// the same width; without it each takes what it needs. Returns the row and what marks the chosen one.
    internal static (Border Row, Action<int> Mark) Segments(string name, bool equal, IReadOnlyList<(string Text, string Id)> items, Action<int> pick)
    {
        var grid = new Grid { ColumnSpacing = 2 };
        var buttons = new List<(Button Button, TextBlock Label)>();
        for (var index = 0; index < items.Count; index++)
        {
            var at = index;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = equal ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            var label = Ui.Text(items[index].Text, 12.5);
            var button = new Button
            {
                Content = label,
                Height = 26,
                MinWidth = 0,
                Padding = new Thickness(10, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
            }.Id(items[index].Id, items[index].Text);
            button.Click += (_, _) => pick(at);
            Grid.SetColumn(button, index);
            grid.Children.Add(button);
            buttons.Add((button, label));
        }
        var row = new Border
        {
            Child = grid,
            Background = Ui.Hover,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(2),
        };
        AutomationProperties.SetName(row, name);
        void Mark(int chosen)
        {
            for (var index = 0; index < buttons.Count; index++)
            {
                var (button, label) = buttons[index];
                button.Background = index == chosen ? Ui.Raised : Ui.Transparent;
                button.BorderBrush = index == chosen ? Ui.StrongLine : Ui.Transparent;
                label.Foreground = index == chosen ? Ui.TextPrimary : Ui.TextSecondary;
                AutomationProperties.SetItemStatus(button, index == chosen ? "Chosen" : "");
            }
        }
        return (row, Mark);
    }

    /// A named slider, 0 to 100, over a track of its own that shows what it changes: arrows move it
    /// by 1, Page Up and Page Down by 10, and a screen reader reads its value.
    private static (FrameworkElement Block, Slider Slider, TextBlock Value) Range(string name, string id, FrameworkElement track)
    {
        var value = Ui.Small("", Ui.TextSecondary);
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            SmallChange = 1,
            LargeChange = 10,
            IsThumbToolTipEnabled = false,
        }.Id(id, name);
        // The slider's own track is not drawn: the one under it is.
        foreach (var key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed", "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed" })
        {
            slider.Resources[key] = Ui.Transparent;
        }
        // A plain white thumb on both tracks: the accent would be one more colour among the theme's.
        foreach (var key in new[] { "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed", "SliderOuterThumbBackground" })
        {
            slider.Resources[key] = Ui.Solid(Colors.White);
        }
        slider.Resources["SliderThumbBorderBrush"] = Ui.Solid(Theme.Ink(false, 0.3));
        var groove = new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(4),
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = track,
        };
        var rail = new Grid();
        rail.Children.Add(groove);
        rail.Children.Add(slider);
        return (Ui.Column(2, Ui.Columns("*,auto", Ui.Text(name, 13, FontWeights.Medium), value), rail), slider, value);
    }

    private static readonly Dictionary<int, WriteableBitmap> CachedMatrices = new();

    private static WriteableBitmap DotMatrixField(double radius, double scale)
    {
        var clamped = Math.Clamp(scale, 1.0, 4.0);
        var key = (int)Math.Round(clamped * 100);
        if (CachedMatrices.TryGetValue(key, out var cached)) return cached;

        var width = Math.Max(1, (int)Math.Round(FieldWidth * clamped));
        var height = Math.Max(1, (int)Math.Round(FieldHeight * clamped));
        var pixels = new byte[width * height * 4];
        const int step = 14;
        var dotRadius = 1.6 * clamped;
        var pad = (int)Math.Ceiling(dotRadius) + 1;
        var cx = FieldWidth / 2;
        var cy = FieldHeight / 2;

        for (var gy = 8; gy + 4 < (int)FieldHeight; gy += step)
        {
            for (var gx = 5; gx < (int)FieldWidth; gx += step)
            {
                var dx = gx - cx;
                var dy = cy - gy;
                var dist = Math.Sqrt(dx * dx + dy * dy);
                var hue = (Math.Atan2(dy, dx) / (2 * Math.PI) + 1) % 1;
                var sat = Math.Clamp(dist / (radius * 1.15), 0.12, 1.0);
                var (r, g, b) = new Hsb(hue, sat, 0.96).Rgb();
                var dotAlpha = Math.Clamp(0.28 + 0.55 * (dist / (radius * 1.1)), 0.25, 0.85);

                var sx = gx * clamped;
                var sy = gy * clamped;
                var minY = Math.Max(0, (int)Math.Floor(sy) - pad);
                var maxY = Math.Min(height - 1, (int)Math.Ceiling(sy) + pad);
                var minX = Math.Max(0, (int)Math.Floor(sx) - pad);
                var maxX = Math.Min(width - 1, (int)Math.Ceiling(sx) + pad);

                for (var py = minY; py <= maxY; py++)
                {
                    for (var px = minX; px <= maxX; px++)
                    {
                        var dd = Math.Sqrt((px + 0.5 - sx) * (px + 0.5 - sx) + (py + 0.5 - sy) * (py + 0.5 - sy));
                        var cov = Math.Clamp(dotRadius + 0.5 - dd, 0, 1) * dotAlpha;
                        if (cov <= 0) continue;
                        var idx = (py * width + px) * 4;
                        pixels[idx] = (byte)(b * 255 * cov);
                        pixels[idx + 1] = (byte)(g * 255 * cov);
                        pixels[idx + 2] = (byte)(r * 255 * cov);
                        pixels[idx + 3] = (byte)(255 * cov);
                    }
                }
            }
        }

        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        CachedMatrices[key] = bitmap;
        return bitmap;
    }
}
