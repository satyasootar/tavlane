using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;

namespace Tavlane.App;

/// Adjust (the knobs a prototype's `tweaks.json` lists, moved while the page runs) and options
/// (up to three takes on one version; the core calls them variants).
public sealed partial class ProjectView
{
    private List<TweakKnob> prototypeKnobs = new();
    private string? prototypeKnobsKey;
    /// The values while they are being moved, and the prototype they are of; null once they are saved.
    private Dictionary<string, object>? tweakValues;
    private Prototype? tweakOf;
    private bool tweakFrame;
    private DispatcherTimer? tweakSave;
    private readonly Border adjustPane = new();
    private string? adjustStamp;

    /// The knobs of the version on screen, read once per version from its `tweaks.json`.
    private List<TweakKnob> KnobsOf(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var key = $"{shown.Id}|{shown.Version}|{shown.Variant}";
        if (key == prototypeKnobsKey) return prototypeKnobs;
        prototypeKnobsKey = key;
        prototypeKnobs = new List<TweakKnob>();
        try
        {
            var folder = Model.Store.PrototypeFolder(prototype.Id, shown.Version, shown.Variant);
            if (PrototypeSite.FileIn(folder, "tweaks.json") is { } path && File.Exists(path)) prototypeKnobs = PrototypeTweaks.Read(File.ReadAllText(path));
        }
        catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException)
        {
            // No knobs: the page still runs at its own values.
        }
        return prototypeKnobs;
    }

    /// Adjust: a control for each knob. It is built again for another version, theme, or state, and when
    /// the saved values are not the ones it shows; never under a control that is being moved.
    private void RenderAdjust(Prototype prototype)
    {
        var knobs = KnobsOf(prototype);
        var stamp = AdjustStamp(prototype, knobs, tweakValues ?? PrototypeTweaks.Saved(prototype.Tweaks));
        if (stamp == adjustStamp) return;
        adjustStamp = stamp;
        adjustPane.Id("prototype-tweaks-list", "Adjust");
        if (knobs.Count == 0)
        {
            adjustPane.Child = Ui.Text("Nothing to adjust here. Ask your AI to add a tweaks.json that names the sizes and colours worth trying.", 13, null, Ui.TextSecondary, wrap: true)
                .Margin(16, 8, 16, 16).Id("prototype-tweaks-empty");
            return;
        }
        // What was approved stays as it was approved.
        var locked = prototype.State == "approved";
        var rows = Ui.Column(20);
        rows.Padding = new Thickness(16, 8, 16, 16);
        foreach (var knob in knobs) rows.Children.Add(KnobRow(prototype, knobs, knob, locked));
        var reset = Ui.Button($"Reset to version {ShownOf(prototype).Version}", () =>
        {
            // Back to where the file starts every knob.
            tweakValues = new Dictionary<string, object>(StringComparer.Ordinal);
            tweakOf = prototype;
            adjustStamp = null;
            SavePrototypeTweaks();
            RedrawPrototype();
        }).Tip("Back to the prototype's own values").Id("prototype-tweaks-reset");
        reset.HorizontalAlignment = HorizontalAlignment.Stretch;
        reset.IsEnabled = !locked;
        var foot = Ui.Column(8, Ui.Text(locked ? "It is approved with these values. Reopen it to change them."
            : "Your values are kept and go along when you hand off.", 12, null, Ui.TextTertiary, wrap: true), reset);
        foot.Padding = new Thickness(16, 8, 16, 16);
        adjustPane.Child = Ui.Rows("*,auto", Ui.Scroll(rows), foot);
    }

    private string AdjustStamp(Prototype prototype, List<TweakKnob> knobs, IReadOnlyDictionary<string, object> values) =>
        $"{Look}|{ShownOf(prototype)}|{prototype.State == "approved"}|{string.Join('|', PrototypeTweaks.Variables(knobs, values))}";

    private FrameworkElement KnobRow(Prototype prototype, List<TweakKnob> knobs, TweakKnob knob, bool locked)
    {
        var value = PrototypeTweaks.Value(knob, tweakValues ?? PrototypeTweaks.Saved(prototype.Tweaks));
        var id = $"prototype-tweak-{knob.Name}";
        void Set(object now) => MoveKnob(prototype, knobs, knob, now);
        var name = Ui.Text(knob.Name, 13);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        switch (knob.Kind)
        {
            case "number":
            {
                var says = Ui.Small(PrototypeTweaks.Says(knob, value)).Align(vertical: VerticalAlignment.Center);
                var slider = new Slider { Minimum = knob.Min, Maximum = knob.Max, StepFrequency = knob.Step, SmallChange = knob.Step, Value = (double)value, IsEnabled = !locked, IsThumbToolTipEnabled = false }.Id(id, knob.Name);
                slider.ValueChanged += (_, e) =>
                {
                    Set(e.NewValue);
                    says.Text = PrototypeTweaks.Says(knob, e.NewValue);
                };
                return Ui.Column(4, Ui.Columns("*,auto", name, says), slider);
            }
            case "switch":
            {
                var toggle = new ToggleSwitch { IsOn = (bool)value, OnContent = "", OffContent = "", MinWidth = 0, IsEnabled = !locked }.Id(id, knob.Name);
                toggle.Toggled += (_, _) => Set(toggle.IsOn);
                return Ui.Columns("*,auto", name, toggle);
            }
            case "choice" when knob.Options.Count <= 4 && knob.Options.Sum(option => option.Length) <= 24:
            {
                // A few short words fit side by side; the pressed one is known again from the value.
                var host = new Grid();
                void Fill(string current) => host.Children.Add(Segments(id, knob.Name, knob.Options.Select(option => new Segment(
                    $"{id}-{option}", option, option, Ui.Text(option, 13, null, option == current ? Ui.TextPrimary : Ui.TextSecondary), option == current, () =>
                    {
                        if (locked) return;
                        Set(option);
                        Rebuild(host, () => Fill(option));
                    }))).Align(HorizontalAlignment.Left));
                Fill((string)value);
                return Ui.Column(8, name, host);
            }
            case "choice":
            {
                var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = !locked }.Id(id, knob.Name);
                foreach (var option in knob.Options) box.Items.Add(option);
                box.SelectedItem = (string)value;
                Ui.KeepInWindow(box, "Popup");
                box.SelectionChanged += (_, _) =>
                {
                    if (box.SelectedItem is string picked) Set(picked);
                };
                return Ui.Column(8, name, box);
            }
            default:
            {
                var host = new Grid();
                void Fill(string current) => host.Children.Add(Swatches(knob, id, current, locked, picked =>
                {
                    Set(picked);
                    Rebuild(host, () => Fill(picked));
                }, Set).Id(id, $"{knob.Name}, {current}"));
                Fill(SixDigits((string)value));
                return Ui.Column(8, name, host);
            }
        }
    }

    /// A color knob: the colors its file offers and the one it starts at as round swatches, then any other.
    private static FrameworkElement Swatches(TweakKnob knob, string id, string current, bool locked, Action<string> pick, Action<object> preview)
    {
        var colors = knob.Options.Append(knob.Start as string ?? "").Where(PrototypeTweaks.IsColor).Select(color => SixDigits(color).ToLowerInvariant()).Distinct().Take(8).ToList();
        if (!colors.Contains(current)) colors.Add(current);
        var row = new FlowPanel();
        Button Round(UIElement content, string name, Action click)
        {
            var button = new Button
            {
                Content = content, Width = 28, Height = 28, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(0), Background = Ui.Transparent, IsEnabled = !locked,
            };
            button.Click += (_, _) => click();
            return button.Tip(name);
        }
        foreach (var color in colors)
        {
            var on = color == current;
            var disc = new Grid { Width = 28, Height = 28 };
            if (on) disc.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Stroke = Ui.TextPrimary, StrokeThickness = 2 });
            disc.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Fill = Ui.HexBrush(color), Stroke = Ui.Line, StrokeThickness = 1, Margin = new Thickness(on ? 4 : 2) });
            var swatch = Round(disc, color, () => pick(color)).Id($"{id}-{color.TrimStart('#')}", color);
            if (on) AutomationProperties.SetItemStatus(swatch, "Current");
            row.Children.Add(swatch);
        }
        Button other = null!;
        other = Round(Ui.Icon(LineIcon.Plus, 16, Ui.TextSecondary), "Another color", () =>
        {
            var picker = new ColorPicker { Color = Ui.Hex(current), IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorChannelTextInputVisible = false, IsHexInputVisible = true }.Id($"{id}-picker", knob.Name);
            var picked = current;
            picker.ColorChanged += (_, e) =>
            {
                // The page follows while the picker is open; the swatches when it closes, which would close it.
                picked = Ui.ToHex(e.NewColor).ToLowerInvariant();
                preview(picked);
            };
            Ui.Flyout(other, picker, closed: () => { if (picked != current) pick(picked); });
        }).Id($"{id}-other", "Another color");
        row.Children.Add(other);
        return row;
    }

    /// A knob moved: the page follows, at most once a frame, and the values are written once it rests.
    private void MoveKnob(Prototype prototype, List<TweakKnob> knobs, TweakKnob knob, object value)
    {
        // From the values as they are saved now: the controls outlive a save.
        tweakValues ??= new Dictionary<string, object>(PrototypeTweaks.Saved((Model.OpenPrototype ?? prototype).Tweaks), StringComparer.Ordinal);
        tweakOf = prototype;
        tweakValues[knob.Name] = value;
        adjustStamp = AdjustStamp(prototype, knobs, tweakValues);
        if (!tweakFrame)
        {
            tweakFrame = true;
            CompositionTarget.Rendering += PushTweaks;
        }
        if (tweakSave is null)
        {
            tweakSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            tweakSave.Tick += (_, _) => SavePrototypeTweaks();
        }
        tweakSave.Stop();
        tweakSave.Start();
    }

    private void PushTweaks(object? sender, object e)
    {
        CompositionTarget.Rendering -= PushTweaks;
        tweakFrame = false;
        if (tweakValues is { } values && tweakOf is { } of && prototypeWeb?.Shown?.Id == of.Id) prototypeWeb.SetVariables(PrototypeTweaks.Variables(KnobsOf(of), values));
    }

    /// Writes the values Adjust was left at, if they differ from the saved ones. Only this version's
    /// knobs are kept, each at a value it allows.
    public void SavePrototypeTweaks()
    {
        tweakSave?.Stop();
        if (tweakValues is not { } values || tweakOf is not { } of) return;
        tweakValues = null;
        tweakOf = null;
        var saved = PrototypeTweaks.Saved((Model.Prototypes.FirstOrDefault(prototype => prototype.Id == of.Id) ?? of).Tweaks);
        // The knobs are of the version on screen; once another prototype is there, the values go as they are.
        var knobs = prototypeKnobsKey?.StartsWith(of.Id + "|", StringComparison.Ordinal) == true ? prototypeKnobs : null;
        var kept = knobs is null ? values : knobs.Where(knob => values.ContainsKey(knob.Name))
            .ToDictionary(knob => knob.Name, knob => PrototypeTweaks.Value(knob, values), StringComparer.Ordinal);
        if (kept.Count == saved.Count && kept.All(value => saved.TryGetValue(value.Key, out var before) && Equals(before, value.Value))) return;
        if (Model.Attempt(() => { Model.Store.SetPrototypeTweaks(of.Id, kept); })) Model.PrototypesChanged();
    }

    /// #abc as #aabbcc: the color helpers take six digits.
    private static string SixDigits(string hex) =>
        hex.Length == 4 ? $"#{hex[1]}{hex[1]}{hex[2]}{hex[2]}{hex[3]}{hex[3]}" : hex;

    /// The options of a version: A, or up to A, B, and C.
    private List<string> OptionsOf(Prototype prototype, long version)
    {
        if (version == prototype.Version && prototype.Variants.Count > 0) return prototype.Variants;
        return (Model.Attempt(() => Model.Store.PrototypeVersions(prototype.Id)) ?? new List<PrototypeVersion>())
            .Where(one => one.Number == version).Select(one => one.Variant).Order(StringComparer.Ordinal).ToList();
    }

    /// Option A, B, C, when the version on screen has more than one take.
    private Border? OptionButtons(Prototype prototype, (string Id, long Version, string Variant) shown, List<string> options, bool words)
    {
        if (options.Count < 2) return null;
        return Segments("prototype-variant", "Option", options.Select(option => new Segment(
            $"prototype-variant-{option}", $"Option {option}" + (prototype.Variant == option && shown.Version == prototype.Version ? ", picked" : ""),
            $"Option {option}", Ui.Text(words ? $"Option {option}" : option, 13, null, option == shown.Variant ? Ui.TextPrimary : Ui.TextSecondary), option == shown.Variant, () =>
            {
                if (Model.OpenPrototype is not { } open) return;
                LoadPrototype(open, shown.Version, option);
                prototypeCodeFile = null;
                RedrawPrototype();
            })));
    }
}
