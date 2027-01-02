using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// Settings as a page of the main window (OB-67), in place of whatever page is open while
/// `AppModel.ShowsSettings`: a bar with the search field, the six groups at the left (a row of tabs
/// above the content where there is less room), and one group's rows. The rows are the entries of
/// <see cref="SettingEntry.All"/>; `Control` has the control of each. A group is built as it is
/// opened, and a setting that changes somewhere else (a menu, a shortcut) is written into its
/// control (`follow`), so nothing is built again under the keyboard.
/// </summary>
public sealed class SettingsPage
{
    private readonly MainWindow shell;
    private readonly TextBox search = new() { PlaceholderText = "Search settings", Width = 240, Height = 28, MinHeight = 0, Padding = new Thickness(30, 4, 8, 4) };
    private readonly SettingsFrame frame;
    /// The rows of the group that shows, by the id of their entry.
    private readonly Dictionary<string, Border> rows = new();
    /// What writes a setting's value into its control, by the setting's key.
    private readonly Dictionary<string, Action> follow = new();
    private readonly DispatcherTimer mark = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private Border? marked;
    private string built = "";
    /// The search the content was made for.
    private string filled = "";

    private AppSettings Settings => shell.Settings;
    private AppModel Model => shell.Model;

    /// The page, laid over the one it was opened from.
    public Grid Element => frame.Element;

    public SettingsPage(MainWindow shell)
    {
        this.shell = shell;
        frame = new SettingsFrame("Settings", Ui.WithSearchIcon(search),
            () => Enum.GetValues<SettingsTab>().Select(tab =>
                new SettingsFrame.Group($"settings-tab-{AppSettings.RawValue(tab)}", tab.ToString(), SettingEntry.PaneIcon(tab), tab == Tab, () => Reveal(tab, null))).ToList(),
            escape =>
            {
                if (escape && search.Text.Length > 0) search.Text = "";
                else Model.CloseSettings();
            });
        Element.Id("settings-window", "Settings");

        search.Id("settings-search", "Search settings");
        // The field says so later, also when a result was picked and its group is on the page already.
        search.TextChanged += (_, _) => { if (search.Text.Trim() != filled) Fill(); };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || SettingEntry.Matching(search.Text).FirstOrDefault() is not { } first) return;
            e.Handled = true;
            Reveal(first.Pane, first.Id);
        };
        var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        find.Invoked += (_, e) =>
        {
            e.Handled = true;
            search.Focus(FocusState.Programmatic);
            search.SelectAll();
        };
        Element.KeyboardAccelerators.Add(find);
        Element.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        mark.Tick += (_, _) => Unmark();
        Settings.Changed += key => shell.DispatcherQueue.TryEnqueue(() => Follow(key));
    }

    private SettingsTab Tab => SettingEntry.SavedPane(Settings.String(SettingKey.SettingsTab));

    private static string Look => $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{Ui.UsesTintedOverlays}";

    /// Called with every render of the window: builds the page only as it opens and for other colours.
    public void Render()
    {
        if (!Model.ShowsSettings)
        {
            if (built.Length == 0) return;
            // Closed: the next opening starts without a search, and nothing measures memory meanwhile.
            built = "";
            Unmark();
            frame.Clear();
            rows.Clear();
            follow.Clear();
            search.Text = "";
            return;
        }
        if (built == Look) return;
        if (built.Length > 0)
        {
            // Other colours, often picked right here: the same rows, with the keyboard and the place kept.
            built = Look;
            frame.Draw();
            frame.Refresh(Content());
            return;
        }
        Build();
        shell.DispatcherQueue.TryEnqueue(frame.FocusGroup);
    }

    /// Opens a group, and shows one of its settings: scrolled to and marked for a moment.
    public void Reveal(SettingsTab tab, string? id)
    {
        Settings.Set(SettingKey.SettingsTab, tab);
        if (search.Text.Length > 0) search.Text = "";
        Build();
        Unmark();
        if (id is null || !rows.TryGetValue(id, out var row))
        {
            shell.DispatcherQueue.TryEnqueue(frame.FocusGroup);
            return;
        }
        marked = row;
        row.Background = Ui.AccentWash;
        mark.Start();
        shell.DispatcherQueue.TryEnqueue(() =>
        {
            row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = Motion.Enabled });
            // The keyboard goes to the setting; one without a control leaves it on the group.
            if (FocusManager.FindFirstFocusableElement(row) is Control control) control.Focus(FocusState.Programmatic);
            else frame.FocusGroup();
        });
    }

    private void Unmark()
    {
        mark.Stop();
        if (marked is not null) marked.Background = Ui.Transparent;
        marked = null;
    }

    private void Build()
    {
        built = Look;
        frame.Draw();
        Fill();
    }

    /// The content: the rows of the group, or what the search finds in all of them.
    private void Fill()
    {
        // The text field reports a change later, also the one made as the page closed.
        if (built.Length > 0) frame.Show(Content());
    }

    private StackPanel Content()
    {
        rows.Clear();
        follow.Clear();
        var query = filled = search.Text.Trim();
        var column = new StackPanel();
        if (query.Length > 0) FillResults(column, query);
        else
        {
            column.Children.Add(Ui.Subtitle(Tab.ToString()).Margin(0, 0, 0, 8));
            FillGroup(column, Tab);
        }
        return column;
    }

    private void FillGroup(StackPanel column, SettingsTab tab)
    {
        if (tab == SettingsTab.Agents) column.Children.Add(AgentState());
        if (tab == SettingsTab.Tasks && Model.SpaceProject is { } project)
            column.Children.Add(Under($"What the board shows is kept for each project. These are {project.Name}'s."));
        string? section = null;
        foreach (var entry in SettingEntry.All.Where(entry => entry.Pane == tab && !entry.IsPane))
        {
            // The frame's three values share one row under its switch.
            if (entry.Id is SettingKey.PageCornerRadius or SettingKey.PageFrameInFullScreen) continue;
            if (entry.Section != section && entry.Section is { } heading && heading != SettingEntry.PageFrameSection)
                column.Children.Add(SettingsFrame.Heading(heading));
            section = entry.Section;
            column.Children.Add(entry.Id == SettingKey.PageFrameWidth ? FrameRow() : Row(entry));
        }
        // Whose logos the app shows; the licence files say the rest.
        if (tab == SettingsTab.About)
            column.Children.Add(Ui.Text("The Claude, OpenAI, Gemini, Antigravity, Cursor, OpenCode and Mistral AI logos belong to their owners. They only name the agent that did the work.", 12, null, Ui.TextTertiary, wrap: true).Margin(0, 16, 0, 0));
    }

    /// A sentence under a group's title.
    private static TextBlock Under(string text)
    {
        var line = Ui.Text(text, 13, null, Ui.TextSecondary, wrap: true);
        line.Margin = new Thickness(0, -4, 0, 12);
        return line;
    }

    private void FillResults(StackPanel column, string query)
    {
        var matches = SettingEntry.Matching(query);
        column.Children.Add(Ui.Small(matches.Count == 0 ? "No setting has that name" : Day.Counted(matches.Count, "setting"), Ui.TextSecondary).Margin(0, 0, 0, 8).Id("settings-found"));
        foreach (var entry in matches)
        {
            var button = Ui.Subtle(Ui.Columns("*,auto,auto",
                Ui.Text(entry.Title, 13, FontWeights.Medium),
                entry.IsPane ? null : Ui.Small(entry.Pane.ToString(), Ui.TextTertiary).Align(vertical: VerticalAlignment.Center).Margin(12, 0, 8, 0),
                Ui.Icon(LineIcon.ChevronRight, 14, Ui.TextTertiary)), () => Reveal(entry.Pane, entry.Id)).Id($"settings-result-{entry.Id}", $"{entry.Title}, {entry.Pane}");
            button.Height = 40;
            button.Padding = new Thickness(8, 0, 8, 0);
            button.Margin = new Thickness(-8, 0, -8, 2);
            column.Children.Add(button);
        }
    }

    /// One setting: its name and a line of help, and its control at the right, over a line.
    private Border Row(SettingEntry entry)
    {
        var row = entry.Id switch
        {
            SettingKey.Appearance => new Border { Child = Pictures(entry), Margin = new Thickness(0, 8, 0, 12), CornerRadius = new CornerRadius(8) },
            "version" => VersionRow(Control(entry)),
            "commandPath" => SettingsFrame.Row(entry.Title, PathLine(CommandPath.Executable), CommandControl()),
            "dataFile" => SettingsFrame.Row(entry.Title, PathLine(Model.StorePath, $", {ResourceUsageView.Size(StoreBytes())}"), Control(entry)),
            "prototypeData" => PrototypeRow(entry),
            "diskUse" => DiskRow(entry),
            SettingKey.LastBackupAt => BackupRow(entry),
            _ => entry.Section == SettingEntry.ConnectSection ? ToolRow(entry) : SettingsFrame.Row(entry.Title, entry.Help, Control(entry)),
        };
        rows[entry.Id] = row;
        return row;
    }

    /// A path in the code font, as short as Windows takes it in an address bar.
    private static TextBlock PathLine(string path, string after = "")
    {
        foreach (var name in new[] { "LOCALAPPDATA", "APPDATA", "USERPROFILE" })
        {
            if (Environment.GetEnvironmentVariable(name) is not { Length: > 0 } folder || !path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            path = $"%{name}%{path[folder.Length..]}";
            break;
        }
        var line = Ui.Text("", 12, null, Ui.TextSecondary, wrap: true);
        line.IsTextSelectionEnabled = true;
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = path, FontFamily = Ui.Mono });
        if (after.Length > 0) line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = after });
        return line;
    }

    /// The store with the changes that wait beside it.
    private long StoreBytes() => new[] { "", "-wal" }.Select(end => new FileInfo(Model.StorePath + end)).Where(file => file.Exists).Sum(file => file.Length);

    private Border BackupRow(SettingEntry entry)
    {
        var when = Ui.Text(LastBackup(), 12, null, Ui.TextSecondary);
        Also(entry.Id, () => when.Text = LastBackup());
        return SettingsFrame.Row(entry.Title, when, Control(entry));
    }

    private string LastBackup()
    {
        if (Backups.LastBackup(Settings) is not { } when) return "None so far";
        var time = when.ToString("t", CultureInfo.CurrentCulture);
        var days = (Day.Now().Date - when.Date).Days;
        return days switch { 0 => $"Today, {time}", 1 => $"Yesterday, {time}", _ => when.ToString("g", CultureInfo.CurrentCulture) };
    }

    private static string VersionText
    {
        get
        {
            var version = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return version.ToString(version.Build > 0 ? 3 : 2);
        }
    }

    /// About's first row: the icon, the name with the version, and one sentence.
    private Border VersionRow(FrameworkElement? control)
    {
        var icon = new Image { Source = AppIcon.Source(96), Width = 48, Height = 48 };
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return new Border
        {
            Child = Ui.Columns("auto,*,auto", icon.Margin(0, 0, 14, 0),
                Ui.Column(2, Ui.Text($"Tavlane {VersionText}", 15, FontWeights.SemiBold).Id("about-version"),
                    Ui.Text("Free and open source. Your data never leaves this computer.", 13, null, Ui.TextSecondary, wrap: true)).Align(vertical: VerticalAlignment.Center),
                control?.Align(vertical: VerticalAlignment.Center).Margin(24, 0, 0, 0)),
            Padding = new Thickness(0, 8, 0, 20),
            Background = Ui.Transparent,
        };
    }

    /// Width, corners, and full screen, under the frame's switch while it is on.
    private Border FrameRow()
    {
        var line = new FlowPanel { Spacing = 28 };
        line.Children.Add(Slider(SettingEntry.PageFrameWidth, "Width", PageFrame.MinWidth, PageFrame.MaxWidth, "setting-frame-width"));
        line.Children.Add(Slider(SettingEntry.PageCornerRadius, "Corners", PageFrame.MinCorner, PageFrame.MaxCorner, "setting-page-corners"));
        line.Children.Add(Choice(SettingEntry.PageFrameInFullScreen, FullScreenFrame.Keep, value => value.Title(), "setting-frame-full-screen"));
        var row = new Border
        {
            Child = line,
            MinHeight = 52,
            Padding = new Thickness(0, 10, 0, 10),
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        void Show()
        {
            var on = Settings.Bool(SettingKey.PageFrame);
            row.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            // A search for one of them leads to the switch while the frame is off.
            foreach (var id in new[] { SettingKey.PageFrameWidth, SettingKey.PageCornerRadius, SettingKey.PageFrameInFullScreen })
                rows[id] = on || !rows.TryGetValue(SettingKey.PageFrame, out var switchRow) ? row : switchRow;
        }
        Show();
        Also(SettingKey.PageFrame, Show);
        return row;
    }

    private void Also(string key, Action act) => follow[key] = follow.TryGetValue(key, out var first) ? first + act : act;

    private void Follow(string key)
    {
        if (built.Length == 0) return;
        if (key == SettingKey.BoardPrefs)
        {
            foreach (var act in follow.Values.ToList()) act();
        }
        else if (follow.TryGetValue(key, out var act)) act();
    }

    // The controls

    private ToggleSwitch Switch(SettingEntry entry, string id)
    {
        var toggle = Plain(entry, id, Settings.Bool(entry.Id));
        toggle.Toggled += (_, _) => Settings.Set(entry.Id, toggle.IsOn);
        Also(entry.Id, () => toggle.IsOn = Settings.Bool(entry.Id));
        return toggle;
    }

    private static ToggleSwitch Plain(SettingEntry entry, string id, bool isOn) =>
        new ToggleSwitch { IsOn = isOn, OnContent = null, OffContent = null, MinWidth = 0, Margin = new Thickness(0, 0, -8, 0) }.Id(id, entry.Title);

    /// One of several choices: a button with the chosen one that opens the others under it.
    private Button Choice<T>(SettingEntry entry, T fallback, Func<T, string> title, string id, Func<T, Windows.UI.Color>? color = null, params T[] order) where T : struct, Enum
    {
        T Chosen() => Settings.Choice(entry.Id, fallback);
        PathIcon? Dot(T value) => color is null ? null : Icons.ForMenu(LineIcons.Parse("M4,8 A4,4 0 1 1 12,8 A4,4 0 1 1 4,8 Z"), Ui.Solid(color(value)));
        var button = Ui.Button("", () => { }).Id(id);
        button.Flyout = Ui.LazyMenu(() => Ui.Menu([.. (order.Length > 0 ? order : Enum.GetValues<T>()).Select(value => (MenuFlyoutItemBase)
            Ui.Radio(title(value), id, EqualityComparer<T>.Default.Equals(value, Chosen()), () => Settings.Set(entry.Id, value), Dot(value))
                .Id($"{id}-{AppSettings.RawValue(value)}"))]));
        // A colour draws the page again while its menu is closing: the keyboard goes to the button that is there now.
        button.Flyout.Closed += (_, _) => shell.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (frame.Named(id) is { } now && !ReferenceEquals(now, button)) now.Focus(FocusState.Programmatic);
        });
        void Read()
        {
            var chosen = Chosen();
            var dot = color is null ? null : new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.Solid(color(chosen)), VerticalAlignment = VerticalAlignment.Center };
            Opens(button, title(chosen), entry.Title, dot);
        }
        Read();
        Also(entry.Id, Read);
        return button;
    }

    /// What a button that opens a list shows, and what a screen reader says of it.
    private static void Opens(Button button, string text, string name, UIElement? mark = null)
    {
        button.Content = Ui.Row(6, mark, Ui.Text(text, 13), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary));
        AutomationProperties.SetName(button, $"{name}: {text}");
    }

    private Border Segments<T>(SettingEntry entry, T fallback, Func<T, string> title, string id, params T[] order) where T : struct, Enum
    {
        var values = order.Length > 0 ? order : Enum.GetValues<T>();
        var (row, show) = ThemeEditor.Segments(entry.Title, equal: false,
            values.Select(value => (title(value), $"{id}-{AppSettings.RawValue(value)}")).ToArray(), index => Settings.Set(entry.Id, values[index]));
        void Read() => show(Array.IndexOf(values, Settings.Choice(entry.Id, fallback)));
        Read();
        Also(entry.Id, Read);
        return row.Id(id, entry.Title);
    }

    private FrameworkElement TextSizes(SettingEntry entry)
    {
        var button = Ui.Button("", () => { }).Id("setting-text-size");
        button.Flyout = Ui.LazyMenu(() => Ui.Menu([.. TextSize.Steps.Select(size => (MenuFlyoutItemBase)
            Ui.Radio(TextSize.Title(size), "setting-text-size", size == shell.TextSize, () => shell.SetTextSize(size)).Id($"setting-text-size-{size * 100:0}"))]));
        void Read() => Opens(button, TextSize.Title(shell.TextSize), entry.Title);
        Read();
        Also(entry.Id, Read);
        return button;
    }

    private FrameworkElement Slider(SettingEntry entry, string label, double min, double max, string id)
    {
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = 1, Width = 120, Value = Settings.Double(entry.Id) }.Id(id, entry.Title);
        var value = Ui.Small(Pixels(slider.Value), Ui.TextSecondary).Width(36);
        slider.ValueChanged += (_, _) =>
        {
            value.Text = Pixels(slider.Value);
            Settings.Set(entry.Id, Math.Round(slider.Value));
        };
        return Ui.Row(8, Ui.Text(label), slider, value);
    }

    private static string Pixels(double value) => string.Create(CultureInfo.CurrentCulture, $"{Math.Round(value)} px");

    /// The control of an entry. An entry without a case here is a mistake: `Missing` names it at a test run's start.
    private FrameworkElement? Control(SettingEntry entry) => entry.Id switch
    {
        SettingKey.LaunchPage => Choice(entry, LaunchPage.LastProject, value => value.Title(), "setting-launch-page"),
        SettingKey.ConfirmDeletes => Switch(entry, "setting-confirm-deletes"),
        SettingKey.CheckForUpdates => Ui.Row(12, Ui.Button("Check now", () => _ = shell.CheckForUpdates(quiet: false)).Id("setting-check-updates-now", "Check for updates now"),
            Switch(entry, "setting-check-updates")),
        SettingKey.SidebarAutoHides => Switch(entry, "setting-sidebar-auto-hides"),
        SettingKey.SwipeBetweenProjects => Switch(entry, "setting-swipe"),
        SettingKey.SidebarShowsPlanning => Switch(entry, "setting-sidebar-planning"),
        SettingKey.SidebarShowsUpNext => Switch(entry, "setting-sidebar-up-next"),
        SettingKey.Accent => Choice(entry, AccentChoice.Project, value => value.Title(), "setting-accent",
            value => Accent.Chosen(value, Model.SpaceProject?.Color) ?? Theme.Rgb(Theme.DefaultAccentLight),
            [AccentChoice.Project, AccentChoice.System, .. Enum.GetValues<AccentChoice>().Except([AccentChoice.Project, AccentChoice.System])]),
        SettingKey.Density => Segments(entry, CardDensity.Comfortable, value => value.Title(), "setting-density", CardDensity.Compact, CardDensity.Comfortable),
        SettingKey.TextSize => TextSizes(entry),
        SettingKey.ThemeTint => ThemeControl(entry),
        SettingKey.PageFrame => Switch(entry, "setting-page-frame"),
        SettingKey.TintedOverlays => Switch(entry, "setting-tinted-overlays"),
        SettingKey.Animations => Switch(entry, "setting-animations"),
        SettingKey.NewTaskPosition => Segments(entry, NewTaskPosition.Bottom, value => value.Title(), "setting-new-task-position"),
        SettingKey.CardStyle => Segments(entry, CardStyle.Glass, value => value.Title(), "setting-card-style"),
        SettingKey.ShowBacklogColumn => Switch(entry, "setting-show-backlog"),
        SettingKey.DoneDisplay => Segments(entry, DoneDisplay.Collapsed, value => value.Title(), "setting-done-display"),
        SettingKey.DoneWindow => Choice(entry, DoneWindow.Month, value => value.Title(), "setting-done-window"),
        SettingKey.AutomaticBackups => Switch(entry, "setting-backups"),
        _ => Special(entry),
    };

    /// The rows that do something in place of holding a value.
    private FrameworkElement? Special(SettingEntry entry)
    {
        if (entry == SettingEntry.CardsShow) return CardsShow(entry);
        if (entry == SettingEntry.AgentAccess) return null;
        if (entry == SettingEntry.AgentInstructions)
            return Ui.Button("Copy", () => shell.Copy(McpCommand.Guide(ProjectStore.AgentGuide(), CommandPath.Executable), "Instructions copied"), icon: LineIcon.Copy).Id("setting-copy-instructions", "Copy the instructions");
        if (entry == SettingEntry.DataFile) return Ui.Button("Open folder", () => Explorer.Select(Model.StorePath), icon: LineIcon.Folder).Id("setting-show-data", "Open the folder of your data");
        if (entry == SettingEntry.LastBackup)
            return Ui.Row(8,
                Ui.Button("Back up now", () =>
                {
                    if (Backups.BackUp(Model)) Model.Toasts.Show(new Toast { Id = "backed-up", Title = "Backed up just now" });
                }, kind: ButtonKind.Quiet).Id("setting-back-up-now"),
                Ui.Button("Show backups", () =>
                {
                    var folder = Backups.Folder(Model.StorePath);
                    Directory.CreateDirectory(folder);
                    Explorer.Open(folder);
                }, icon: LineIcon.Folder).Id("setting-show-backups"));
        if (entry == SettingEntry.Export) return Ui.Button("Export", () => _ = DataTransfer.Export(shell)).Id("setting-export", "Export all projects");
        if (entry == SettingEntry.Import) return Ui.Button("Import", () => _ = DataTransfer.Import(shell)).Id("setting-import", "Import a file");
        if (entry == SettingEntry.ResourceUse) return ResourceUsageView.Memory();
        if (entry == SettingEntry.Version) return Ui.Button(ProjectStore.IsStoreVersion ? "Open Microsoft Store" : "Check for updates", () => _ = shell.CheckForUpdates(quiet: false)).Id("setting-check-now");
        if (entry == SettingEntry.WhatsNew) return Web("Read", "setting-whats-new", "What is new", Updater.ReleasesPage);
        if (entry == SettingEntry.Privacy) return Web("Read", "setting-privacy", "Privacy", $"https://github.com/{Updater.Repository}/blob/main/PRIVACY.md");
        if (entry == SettingEntry.SourceCode) return Web("Open", "setting-source", "Source code", $"https://github.com/{Updater.Repository}");
        if (entry == SettingEntry.Report)
            return Web("Report", "setting-report", "Report a problem",
                $"https://github.com/{Updater.Repository}/issues/new?body={Uri.EscapeDataString($"\n\nTavlane {VersionText}, Windows {Environment.OSVersion.Version}")}");
        if (entry == SettingEntry.Licences)
            return Ui.Button("Show", () => Explorer.Open(Path.Combine(AppContext.BaseDirectory, "licenses"))).Id("setting-licences", "Show the licence files");
        throw new InvalidOperationException($"No control for the setting {entry.Id}");
    }

    /// The entries no group shows, for the UI tests: every one of the catalog has to have a row.
    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        foreach (var tab in Enum.GetValues<SettingsTab>())
        {
            try { FillGroup(new StackPanel(), tab); }
            catch (InvalidOperationException error) { missing.Add(error.Message); }
        }
        missing.AddRange(SettingEntry.All.Where(entry => !entry.IsPane && !rows.ContainsKey(entry.Id)).Select(entry => entry.Id));
        rows.Clear();
        follow.Clear();
        return missing;
    }

    // Appearance

    /// Light, dark, and the system's as three cards with a small picture of the window, across the page.
    private FrameworkElement Pictures(SettingEntry entry)
    {
        var line = new Grid { ColumnSpacing = 12, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        var cards = new List<(AppAppearance Value, Border Ring, Button Button)>();
        foreach (var value in new[] { AppAppearance.Light, AppAppearance.Dark, AppAppearance.System })
        {
            var ring = new Border { Child = Ui.Rows("auto,auto", Picture(value), Ui.Text(value.Title(), 13).Margin(10, 8, 10, 8)), CornerRadius = new CornerRadius(8), Background = Ui.Raised };
            var button = new Button
            {
                Content = ring,
                Padding = new Thickness(0),
                MinWidth = 0,
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            }.Id($"setting-appearance-{AppSettings.RawValue(value)}", $"{value.Title()} theme");
            button.Click += (_, _) => Settings.Set(entry.Id, value);
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(button, cards.Count);
            line.Children.Add(button);
            cards.Add((value, ring, button));
        }
        void Read()
        {
            var chosen = Settings.Choice(entry.Id, AppAppearance.System);
            foreach (var (value, ring, button) in cards)
            {
                // The same size with a thin edge as with the thick one.
                ring.BorderBrush = value == chosen ? Ui.Accent : Ui.StrongLine;
                ring.BorderThickness = new Thickness(value == chosen ? 2 : 1);
                ring.Margin = new Thickness(value == chosen ? 0 : 1);
                AutomationProperties.SetItemStatus(button, value == chosen ? "Chosen" : "");
            }
        }
        Read();
        Also(entry.Id, Read);
        return line.Id("setting-appearance", entry.Title);
    }

    /// The window in a theme's own colours: the sidebar's column, and the page with its round corner, both halves of it for the system's.
    private static Grid Picture(AppAppearance value)
    {
        var dark = value == AppAppearance.Dark;
        Brush page = Theme.Page.Of(dark);
        if (value == AppAppearance.System)
        {
            var halves = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) };
            halves.GradientStops.Add(new GradientStop { Color = Theme.Page.Of(false).Color, Offset = 0.4 });
            halves.GradientStops.Add(new GradientStop { Color = Theme.Page.Of(true).Color, Offset = 0.4 });
            page = halves;
        }
        var picture = Ui.Columns("32*,68*", null, new Border
        {
            Background = page,
            BorderBrush = value == AppAppearance.System ? Ui.StrongLine : Theme.Line.Of(dark),
            BorderThickness = new Thickness(1, 1, 0, 0),
            CornerRadius = new CornerRadius(6, 0, 0, 0),
            Margin = new Thickness(0, 10, 0, 0),
        });
        picture.Background = Theme.Window.Of(dark);
        picture.Height = 74;
        picture.CornerRadius = new CornerRadius(6, 6, 0, 0);
        return picture;
    }

    private FrameworkElement ThemeControl(SettingEntry entry)
    {
        var project = Model.SpaceProject;
        var edit = Ui.Button("Edit theme", () =>
        {
            // Set by itself, without going to the project: Settings stay open under the panel.
            if (Model.SpaceProject is { } open) Model.ThemeEditorProjectId = open.Id;
        }).Id("setting-edit-theme", project is null ? "Edit theme" : $"Edit the theme of {project.Name}");
        edit.IsEnabled = project is not null;
        // A button that is off shows no tooltip of its own, so what it lies in has it.
        var holder = new Border { Child = edit, Background = Ui.Transparent, VerticalAlignment = VerticalAlignment.Center };
        if (project is null) ToolTipService.SetToolTip(holder, "Open a project first");
        return Ui.Row(8, Segments(entry, ThemeTint.Window, value => value.Title(), "setting-theme-tint"), holder);
    }

    // Tasks

    /// What a card shows, in one list that stays open while several are turned on or off.
    private Button CardsShow(SettingEntry entry)
    {
        Button button = null!;
        button = Ui.Button("", () => PickList.Show(button, entry.Title, () => new[]
        {
            ("Type and id", SettingKey.ShowTaskId, "id"), ("Priority", SettingKey.ShowPriority, "priority"), ("Labels", SettingKey.ShowLabels, "labels"),
            ("Due date", SettingKey.ShowDueDate, "due"), ("Module", SettingKey.ShowModule, "module"), ("Agents", SettingKey.ShowAgents, "agents"),
        }.Select(item => new PickList.Row(item.Item1, () => Settings.Set(item.Item2, !Settings.Bool(item.Item2)), Current: Settings.Bool(item.Item2)) { Id = $"setting-show-{item.Item3}" }).ToList(),
            stays: true, quiet: true, placement: FlyoutPlacementMode.BottomEdgeAlignedRight)).Id("setting-cards-show");
        Opens(button, "Choose", entry.Title);
        return button;
    }

    // Agents

    /// One sentence: whether the command is there, and who used it last.
    private FrameworkElement AgentState()
    {
        var text = Under("").Id("setting-agent-state");
        var installed = CommandPath.IsInstalled()
            ? "The tavlane command is installed."
            : "The tavlane command is not installed. The set-ups below work without it.";
        text.Text = installed;
        async void Read(object sender, RoutedEventArgs e)
        {
            try
            {
                var store = Model.Store;
                var last = await Task.Run(store.LastAgent);
                text.Text = last is null ? $"{installed} No agent has used it so far."
                    : $"{installed} {Model.ActorTitle(last.Actor)} last used it {(Day.Relative(last.At) is "now" ? "just now" : Day.Relative(last.At))}.";
            }
            catch (CoreException error) { Program.Log($"last agent not read: {error.Message}"); }
        }
        text.Loaded += Read;
        return text;
    }

    /// Whether the command is on the PATH, with what changes that.
    private FrameworkElement CommandControl()
    {
        var host = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Change(Func<bool> change, string says)
        {
            if (change()) Model.Toasts.Show(new Toast { Id = "command-path", Title = says, Text = "Terminals opened from now on see it." });
            else shell.ShowError("Your PATH could not be changed.");
            Fill();
            (host.Children.OfType<Button>().LastOrDefault())?.Focus(FocusState.Programmatic);
        }
        void Fill()
        {
            host.Children.Clear();
            void Add(FrameworkElement element) => host.Children.Add(element.Align(vertical: VerticalAlignment.Center));
            if (!CommandPath.IsInstalled())
            {
                Add(Ui.Button("Install", () => Change(CommandPath.Install, "The command is installed")).Id("setting-command-path", "Install the tavlane command"));
                return;
            }
            Add(Ui.Row(7, Ui.Icon(LineIcon.TaskDone, 16, Ui.Done), Ui.Text(ProjectStore.IsStoreVersion ? "Ready to use" : "Installed", 13, null, Ui.TextSecondary)));
            // Windows registers and removes the Store version's command with the app.
            if (ProjectStore.IsStoreVersion) return;
            Add(Ui.Button("Remove", () => Change(CommandPath.Uninstall, "The command is removed"), kind: ButtonKind.Quiet).Id("setting-command-remove", "Remove the tavlane command"));
            Add(Ui.Button("Install again", () => Change(CommandPath.Install, "The command is installed"), kind: ButtonKind.Quiet).Id("setting-command-path", "Install the tavlane command again"));
        }
        Fill();
        return host;
    }

    /// <summary>
    /// A tool agents run in: its mark, its name over how it stands, Test, and its set-up to copy. The
    /// line under the name says from the start whether the tool has the server, and what a test found.
    /// </summary>
    private Border ToolRow(SettingEntry entry)
    {
        var (tool, id, mark, build) = entry.Id switch
        {
            "copyMcpCommand" => ("claude", "windows", "claude", (Func<string, string>)McpCommand.Windows),
            // Windows can't look into the files of a Linux tool, so there is nothing to test here.
            "mcpWsl" => ("", "wsl", "claude", _ => McpCommand.Wsl(CommandPath.ForWsl)),
            "mcpCodex" => ("codex", "codex", "codex", McpCommand.Codex),
            "mcpGemini" => ("gemini", "gemini", "gemini", McpCommand.Gemini),
            "mcpAntigravity" => ("antigravity", "antigravity", "antigravity", McpCommand.Json),
            "mcpJson" => ("cursor", "json", "cursor", McpCommand.Json),
            "mcpVsCode" => ("vscode", "vscode", "vscode", McpCommand.VsCode),
            "mcpCopilot" => ("copilot", "copilot", "copilot", McpCommand.Copilot),
            "mcpClaudeDesktop" => ("claude-desktop", "claude-desktop", "claude", McpCommand.Json),
            "mcpWindsurf" => ("windsurf", "windsurf", "windsurf", McpCommand.Json),
            "mcpOpenCode" => ("opencode", "opencode", "opencode", McpCommand.OpenCode),
            "mcpKiro" => ("kiro", "kiro", "kiro", McpCommand.Json),
            "mcpQwen" => ("qwen", "qwen", "qwen", McpCommand.Qwen),
            _ => throw new InvalidOperationException($"No control for the setting {entry.Id}"),
        };
        var name = tool == "cursor" ? "Cursor" : entry.Title;
        var state = new Border();
        void Says(string text, LineIcon? icon = null, Brush? ink = null, bool result = false)
        {
            var line = Ui.Text(text, 12, null, ink ?? Ui.TextSecondary, wrap: true);
            if (result)
            {
                // Only the last test's line has the name the UI tests ask for.
                if (testResult is { } last) AutomationProperties.SetAutomationId(last, "");
                testResult = line.Id("setting-test-result", text);
                AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            }
            if (icon is not { } sign) { state.Child = line; return; }
            var row = Ui.Columns("auto,*", Ui.Icon(sign, 13, ink ?? Ui.TextSecondary).Align(vertical: VerticalAlignment.Top).Margin(0, 2, 5, 0), line);
            state.Child = row;
        }
        Says(entry.Help);
        if (tool.Length > 0) state.Loaded += async (_, _) =>
        {
            if (await Task.Run(() => IsSetUp(tool)) && state.Child is TextBlock) Says("Set up", LineIcon.Check, Ui.Done);
        };
        Button? test = null;
        if (tool.Length > 0) test = Ui.Button("Test", async () =>
        {
            var ((worked, text), known) = await States.Busy(test!, Both());
            if (!worked) Says(text, LineIcon.Warning, Ui.Late, result: true);
            else if (known) Says($"Works: {name} can see {text}", LineIcon.Check, Ui.Done, result: true);
            else Says($"The command works, but {name} is not set up yet. Copy the set-up. {entry.Help}", LineIcon.Warning, Ui.Today, result: true);

            async Task<((bool, string), bool)> Both() => (await RunCommand(), await Task.Run(() => IsSetUp(tool)));
        }, kind: ButtonKind.Quiet, icon: LineIcon.Play).Id($"setting-test-{tool}", $"Test {name}");
        var copy = Ui.Button("Copy set-up", () => shell.Copy(build(CommandPath.Executable), $"Set-up for {name} copied", entry.Help), icon: LineIcon.Copy).Tip(entry.Help)
            .Id($"setting-copy-mcp-{id}", $"Copy the set-up for {entry.Title}");
        return new Border
        {
            Child = Ui.Columns("auto,*,auto,auto",
                new Border
                {
                    Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Background = Ui.Raised, BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
                    Child = AgentMarks.Mark(Model, mark).Align(HorizontalAlignment.Center, VerticalAlignment.Center),
                }.Align(vertical: VerticalAlignment.Center).Margin(0, 0, 12, 0),
                Ui.Column(1, Ui.Text(entry.Title, 13, FontWeights.Medium), state).Align(vertical: VerticalAlignment.Center),
                test?.Align(vertical: VerticalAlignment.Center).Margin(12, 0, 0, 0),
                copy.Align(vertical: VerticalAlignment.Center).Margin(8, 0, 0, 0)),
            MinHeight = 56,
            Padding = new Thickness(0, 8, 0, 8),
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Ui.Transparent,
        };
    }

    private TextBlock? testResult;

    private static bool IsSetUp(string tool) =>
        AgentSetUp.IsSetUp(tool, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable);

    /// `tavlane projects` on this app's data: how many it answers with, or what went wrong.
    private async Task<(bool Worked, string Text)> RunCommand()
    {
        try
        {
            var start = new ProcessStartInfo(CommandPath.File)
            {
                ArgumentList = { "projects" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            start.Environment["TAVLANE_STORE"] = Model.StorePath;
            using var process = Process.Start(start) ?? throw new IOException("It did not start.");
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                process.Kill();
                return (false, "tavlane projects gave no answer in 10 seconds.");
            }
            if (process.ExitCode != 0) return (false, (await errors).Trim());
            using var answer = JsonDocument.Parse(await output);
            return (true, Day.Counted(answer.RootElement.GetArrayLength(), "project"));
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return (false, $"tavlane projects did not run. {error.Message}");
        }
    }

    internal static Button Copy(string label, string id, string name, Func<string> text)
    {
        Button button = null!;
        button = Ui.Button(label, async () =>
        {
            Ui.PutOnClipboard(text());
            var before = button.Content;
            if (before is string or TextBlock) button.MinWidth = button.ActualWidth;
            button.Content = "Copied";
            button.IsHitTestVisible = false;
            await Task.Delay(1500);
            button.Content = before;
            button.IsHitTestVisible = true;
        }).Id(id, name);
        return button;
    }

    private static Button Web(string label, string id, string name, string address) =>
        Ui.Button(label, () => _ = Launcher.LaunchUriAsync(new Uri(address))).Tip(address).Id(id, name);

    // Data

    private Border PrototypeRow(SettingEntry entry)
    {
        var help = Ui.Text(entry.Help, 12, null, Ui.TextSecondary, wrap: true);
        async void Measure()
        {
            try { help.Text = $"{entry.Help.TrimEnd('.')}, {ResourceUsageView.Size(await ResourceUsageView.PrototypePages())}."; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { help.Text = entry.Help; }
        }
        help.Loaded += (_, _) => Measure();
        Button clear = null!;
        clear = Ui.Button("Clear", async () =>
        {
            if (!await shell.Confirm("Clear prototype data?", "What the pages of prototypes stored while they ran is deleted, and the pictures on their cards. The prototypes, their versions, and their comments stay.", "Clear")) return;
            var problem = await States.Busy(clear, shell.ClearPrototypeData());
            if (problem is null) Model.Toasts.Show(new Toast { Id = "prototype-data-cleared", Title = "Prototype data cleared" });
            else shell.ShowError(problem);
            Measure();
        }).Id("setting-clear-prototype-data", "Clear prototype data");
        return SettingsFrame.Row(entry.Title, help, clear);
    }

    private Border DiskRow(SettingEntry entry)
    {
        var lines = new StackPanel { Spacing = 4, Margin = new Thickness(0, 10, 0, 0) };
        var row = SettingsFrame.Row(entry.Title, entry.Help, ResourceUsageView.Disk(Model, lines));
        var line = row.Child;
        row.Child = null;
        row.Child = Ui.Rows("auto,auto", (FrameworkElement)line, lines);
        return row;
    }
}

public static class Explorer
{
    public static void Open(string folder) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false });

    public static void Select(string file) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{file}\"", UseShellExecute = false });
}

public static partial class CommandPath
{
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "bin");
    public static string File => Path.Combine(Folder, "tavlane.exe");

    /// How a set-up names the command: this copy's own path, or in the Microsoft Store version the plain
    /// name, which Windows registers. The path in the package has the version in it and changes with each update.
    public static string Executable => ProjectStore.IsStoreVersion ? "tavlane" : File;

    /// WSL has no such names of its own: the fixed file Windows registers the name with.
    public static string ForWsl => ProjectStore.IsStoreVersion
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "tavlane.exe") : File;

    private static List<string> Entries()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        var value = key?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        return value.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static bool Same(string entry) =>
        string.Equals(Environment.ExpandEnvironmentVariables(entry).TrimEnd('\\'), Folder, StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalled() => ProjectStore.IsStoreVersion || Entries().Any(Same);

    public static bool Install() => System.IO.File.Exists(File) &&
        (IsInstalled() || Write(Entries().Append(Folder)));

    public static bool Uninstall() => Write(Entries().Where(entry => !Same(entry)));

    private static bool Write(IEnumerable<string> entries)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey("Environment");
            key.SetValue("Path", string.Join(';', entries), RegistryValueKind.ExpandString);
            SendMessageTimeout(0xFFFF, 0x001A, 0, "Environment", 2, 1000, out _);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}
