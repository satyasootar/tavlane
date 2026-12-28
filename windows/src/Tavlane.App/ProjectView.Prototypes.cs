using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;

namespace Tavlane.App;

/// The viewer of a prototype (OB-63): it runs in a web view, over the design page it was opened from.
/// The canvas never makes a web view; the viewer is built the first time a prototype is opened and
/// kept, so the web view in it is never moved from panel to panel.
///
/// From the top: the bar (back, name, version, state, Approve, Hand off), a line when there is
/// something to say, then the stage under its own bar (Preview or Code, width, option, Comment,
/// Reload) with the side column (Comments, Adjust) at its right.
public sealed partial class ProjectView
{
    private enum PrototypeMode { Page, Code }

    /// Narrower than this the side column starts folded, and the bars say less.
    private const double PrototypeWide = 900;

    private PrototypeWeb? prototypeWeb;
    private Grid? prototypePage;
    private readonly Grid prototypeBar = new() { Height = 48, Padding = new Thickness(12, 0, 16, 0) };
    private readonly Grid prototypeTools = new() { Height = 44, Padding = new Thickness(16, 0, 16, 0) };
    private readonly Border prototypeNotice = new();
    private readonly Grid prototypeBody = new();
    /// The page, the ground under it, and its picture while it loads, each placed by <see cref="LayoutPrototype"/>.
    private readonly Canvas prototypeStage = new();
    private readonly Border prototypeFrame = new() { CornerRadius = new CornerRadius(8), Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 16) };
    private readonly Border prototypeCodeHost = new() { Margin = new Thickness(16, 4, 16, 16) };
    private readonly Border prototypeLoading = new() { CornerRadius = new CornerRadius(8) };
    private TextBlock? prototypeSize;
    private int prototypeLoadedOpen = -1;
    private string? prototypeCodeKey;
    private string? prototypeBarStamp;
    private string? prototypeToolsStamp;
    private Button? prototypeCommentButton;
    private Button? prototypeMore;
    private int prototypeOpenSeen = -1;
    private string? prototypeLastId;
    private PrototypeMode prototypeMode;
    private PrototypeWidth prototypeWidth;
    private string? prototypeCodeFile;
    /// Compare in the notice: the version that was on screen when a newer one came, and the newer one.
    private (string Id, long Old, long New)? prototypeCompare;
    /// The newest version when the user chose the one on screen: an older one is then looked at on purpose.
    private long prototypeNewest;

    private MenuFlyout PrototypeMenu(Prototype prototype)
    {
        var menu = Ui.Menu();
        if (Model.OpenPrototypeId != prototype.Id) menu.Items.Add(Ui.Item("Open", () => Model.ShowPrototype(prototype), LineIcon.Expand, "prototype-menu-open"));
        else if (prototypeWeb is { } web)
        {
            menu.Items.Add(Ui.Item("Link to a task", () => LinkPrototype(prototype), LineIcon.Link, "prototype-menu-link"));
            if (prototype.TaskId is { } linked && Model.FindTaskById(linked) is { } task)
            {
                menu.Items.Add(Ui.Item($"Unlink {Model.Identifier(task)}", () => SetPrototypeTask(prototype, null), LineIcon.Close, "prototype-menu-unlink"));
            }
            menu.Items.Add(Ui.Item("New task from this", () => Model.BeginTaskFromPrototype(prototype), LineIcon.Plus, "prototype-menu-task"));
            menu.Items.Add(Ui.Separator());
            menu.Items.Add(Ui.Item("Save as zip", () => WithPrototypeFolder(prototype, folder => _ = DataTransfer.SaveZip(shell, $"{Model.Identifier(prototype)} {prototype.Name}", folder)), LineIcon.ArrowDown, "prototype-menu-zip"));
            menu.Items.Add(Ui.Item("Show folder", () => WithPrototypeFolder(prototype, folder => Explorer.Select(Path.Combine(folder, "index.html"))), LineIcon.Folder, "prototype-menu-folder"));
            // Outside the app nothing holds the page in: the browser lets it reach the network.
            menu.Items.Add(Ui.Item("Open in browser", () => WithPrototypeFolder(prototype, folder =>
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(folder, "index.html")) { UseShellExecute = true })), LineIcon.Globe, "prototype-menu-browser"));
            menu.Items.Add(Ui.Item("Clear the page's stored data", () => _ = web.ClearStoredData(prototype), LineIcon.Refresh, "prototype-menu-clear-data"));
        }
        var pin = AppModel.DesignKey(prototype);
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item(Model.IsDesignPinned(pin) ? "Unpin from sidebar" : "Pin to sidebar", () => Parts.TogglePin(Model, pin), LineIcon.Pin, "prototype-menu-pin"));
        menu.Items.Add(Ui.Item("Archive", () => ArchivePrototype(prototype), LineIcon.Archive, "prototype-menu-archive"));
        return menu;
    }

    /// The folder of the version on screen, for the actions that leave the app with it.
    private void WithPrototypeFolder(Prototype prototype, Action<string> action)
    {
        var shown = ShownOf(prototype);
        if (Model.Attempt(() => Model.Store.PrototypeFolder(prototype.Id, shown.Version, shown.Variant)) is not { } folder) return;
        try
        {
            action(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            shell.ShowError(error.Message);
        }
    }

    /// Settings › Clear prototype data: what the pages stored, the web view's cache, and the cards' pictures.
    /// Null when all of it is gone, else why not.
    public async Task<string?> ClearPrototypeData()
    {
        var launch = shell.Launch;
        try
        {
            if (prototypeWeb is null || !await prototypeWeb.ClearAllData())
            {
                PrototypeSite.Clear(PrototypeSite.DataFolder(launch.StorePath, launch.IsTest, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
            }
            PrototypeSite.Clear(PrototypePictures.Folder(launch));
            Model.PrototypesChanged();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return "Some of it is in use right now. Try again in a moment.";
        }
    }

    /// Archiving hides it and keeps everything; the toast takes it back, and so does `tavlane prototype-restore`.
    private void ArchivePrototype(Prototype prototype)
    {
        if (!Model.Attempt(() => { Model.Store.SetPrototypeArchived(prototype.Id, true); })) return;
        Model.Reload();
        Model.Happened("prototype-archived", $"{prototype.Name} is archived", () =>
        {
            if (Model.Attempt(() => { Model.Store.SetPrototypeArchived(prototype.Id, false); })) Model.Reload();
        });
    }

    /// Shows a prototype's page. The page and its web view owner are made here, the first time.
    private void RenderPrototype(Prototype prototype)
    {
        if (prototypeWeb is null) BuildPrototypeViewer();
        var web = prototypeWeb!;
        if (!ReferenceEquals(content.Content, prototypePage)) content.Content = prototypePage;
        // The newest version, in the variant that was picked of it.
        var variant = prototype.Variant.Length > 0 ? prototype.Variant : "A";
        // Each open loads the newest version from its first screen; a redraw of the open page loads nothing.
        if (prototypeOpenSeen != Model.PrototypeOpens || web.Shown?.Id != prototype.Id)
        {
            // What Adjust was moving belongs to the prototype before this one.
            if (tweakOf is not null && tweakOf.Id != prototype.Id) SavePrototypeTweaks();
            prototypeOpenSeen = Model.PrototypeOpens;
            prototypeMode = PrototypeMode.Page;
            prototypeCodeFile = null;
            prototypeCompare = null;
            prototypeNewest = prototype.Version;
            // A comment being written stays through a reopen of the same prototype.
            if (prototypeLastId != prototype.Id)
            {
                prototypeLastId = prototype.Id;
                commentPick = null;
                commentBox.Text = "";
            }
            web.Commenting = false;
            LoadPrototype(prototype, prototype.Version, variant);
        }
        // The version on screen was taken back.
        else if (web.Shown is { } on && on.Version > prototype.Version) ShowNewestPrototype(prototype);
        DrawPrototype(prototype);
    }

    private void BuildPrototypeViewer()
    {
        var web = prototypeWeb = new PrototypeWeb(shell);
        web.Changed += () =>
        {
            if (Model.OpenPrototype is not { } open || !ReferenceEquals(content.Content, prototypePage)) return;
            RenderPrototypeNotice(open);
            RenderPrototypeLoading(open);
        };
        // Esc in the page stops commenting and gives the keyboard back to the toolbar.
        web.Escaped += () =>
        {
            if (web.Commenting) SetCommenting(false);
            prototypeCommentButton?.Focus(FocusState.Keyboard);
        };
        web.CommentKey += () => SetCommenting(true);
        web.Picked += pick =>
        {
            // One pin a press: the next click is the page's own again.
            web.Commenting = false;
            commentPick = pick;
            prototypeSide = true;
            prototypeAdjusting = false;
            RedrawPrototype();
            commentBox.Focus(FocusState.Programmatic);
        };
        web.Hovered += HoverComment;
        web.Gone += numbers =>
        {
            goneComments = numbers.ToHashSet();
            RedrawPrototype();
        };
        web.ErrorsSettled += SavePrototypeErrors;

        prototypeNotice.Id("prototype-notice", "About this page");
        // Under everything else on the stage, in this order: the ground, the page on it, its picture while it loads.
        prototypeStage.Children.Add(prototypeFrame);
        prototypeStage.Children.Add(web.Element);
        prototypeStage.Children.Add(prototypeLoading);
        prototypeStage.SizeChanged += (_, _) => LayoutPrototype();
        var stage = Ui.Rows("auto,*", prototypeTools, new Grid { Children = { prototypeStage, prototypeCodeHost } });
        prototypeBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        prototypeBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        prototypeBody.Children.Add(stage);
        prototypeBody.Children.Add(PrototypeSide());
        prototypeBody.Id("prototype-body", "Prototype");
        // What the bars have room for changes with these two widths.
        prototypeTools.SizeChanged += (_, _) => RedrawPrototype();
        prototypeBar.SizeChanged += (_, _) => RedrawPrototype();
        prototypePage = Ui.Rows("auto,auto,*", prototypeBar, prototypeNotice, prototypeBody).Id("prototype-viewer", "Prototype");
        prototypePage.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.C || e.OriginalSource is TextBox || CtrlIsDown() || AltIsDown() || MainWindow.ShiftIsDown()) return;
            e.Handled = true;
            SetCommenting(!web.Commenting);
        };
    }

    /// The page's bars, notice, and body from the prototype as it is now. Each part is built again
    /// only when it would show something else, so a menu that is open and the keyboard stay.
    private void DrawPrototype(Prototype prototype)
    {
        var web = prototypeWeb!;
        // The page is at the saved values, unless Adjust is moving them right now.
        if (tweakValues is null) web.SetVariables(PrototypeTweaks.Variables(KnobsOf(prototype), PrototypeTweaks.Saved(prototype.Tweaks)));
        RenderPrototypeBar(prototype);
        RenderPrototypeTools(prototype);
        RenderPrototypeNotice(prototype);
        RenderPrototypeBody(prototype);
    }

    private void RedrawPrototype()
    {
        if (Model.OpenPrototype is { } open && prototypeWeb is not null) DrawPrototype(open);
    }

    private static string Look => $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";

    /// Builds a bar again; the button in it that had the keyboard gets it back.
    private void Rebuild(Grid bar, Action build)
    {
        var focused = root.XamlRoot is { } window && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(window) is FrameworkElement element
            && IsIn(element, bar) ? AutomationProperties.GetAutomationId(element) : null;
        bar.Children.Clear();
        build();
        if (focused is not { Length: > 0 }) return;
        // Once it is laid out: an element that isn't yet can't take the keyboard.
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Find(bar, focused) is Control again) again.Focus(FocusState.Keyboard);
        });
    }

    private void RenderPrototypeBar(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var task = prototype.TaskId is { } linked ? Model.FindTaskById(linked) : null;
        var narrow = prototypeBar.ActualWidth is > 0 and < 700;
        var stamp = $"{Look}|{prototype.Id}|{prototype.Name}|{prototype.State}|{prototype.Version}|{string.Join(',', prototype.Variants)}|{shown}|{task?.Id}|{prototype.ErrorMessages.Count}|{narrow}";
        if (stamp == prototypeBarStamp) return;
        prototypeWeb?.FollowTheme();
        prototypeBarStamp = stamp;
        Rebuild(prototypeBar, () =>
        {
            prototypeBar.BorderBrush = Ui.Line;
            prototypeBar.BorderThickness = new Thickness(0, 0, 0, 1);
            var crumbs = new CrumbPanel { Flexible = 1, VerticalAlignment = VerticalAlignment.Center };
            crumbs.Children.Add(Ui.Button("Design", () => Model.OpenPrototypeId = null, kind: ButtonKind.Quiet, icon: LineIcon.ChevronLeft)
                .Tip("Back to the page").Id("prototype-back", "Back to the design page"));
            var name = Ui.BodyStrong(prototype.Name).Tip($"{Model.Identifier(prototype)} {prototype.Name}").Id("prototype-name");
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            crumbs.Children.Add(name.Margin(6, 0, 4, 0));
            crumbs.Children.Add(VersionButton(prototype, shown));
            crumbs.Children.Add(StateButton(prototype, shown));
            if (ErrorsButton(prototype) is { } problems) crumbs.Children.Add(problems);
            if (task is not null && !narrow)
            {
                crumbs.Children.Add(Ui.Button(Model.Identifier(task), () => Model.Open(task), kind: ButtonKind.Quiet).Tip(task.Title)
                    .Id("prototype-task", $"Linked task {Model.Identifier(task)} {task.Title}"));
            }
            prototypeMore = Ui.IconButton(LineIcon.More, "More", () => { }).Id("prototype-more", "More");
            prototypeMore.Flyout = Ui.LazyMenu(() => PrototypeMenu(Model.OpenPrototype ?? prototype));
            var actions = Ui.Row(6, prototypeMore, ApproveButton(prototype, shown),
                shell.HandOff.Button(() => Model.OpenPrototype is { } open ? Model.Identifier(open) : null));
            actions.VerticalAlignment = VerticalAlignment.Center;
            prototypeBar.Children.Add(Ui.Columns("*,auto", crumbs, actions));
        });
    }

    /// The stage's own bar: Preview or Code, the width, the options, Comment, and Reload.
    private void RenderPrototypeTools(Prototype prototype)
    {
        var web = prototypeWeb!;
        var shown = ShownOf(prototype);
        var page = prototypeMode == PrototypeMode.Page;
        var options = OptionsOf(prototype, shown.Version);
        // Words go first, then the widths: a stage this narrow shows every width the same.
        var tier = prototypeTools.ActualWidth switch { 0 or >= 640 => 0, >= 420 => 1, _ => 2 };
        var stamp = $"{Look}|{shown}|{prototypeMode}|{prototypeWidth}|{string.Join(',', options)}|{prototype.Variant}|{web.Commenting}|{SideShown}|{prototype.OpenComments}|{tier}";
        if (stamp == prototypeToolsStamp) return;
        prototypeToolsStamp = stamp;
        prototypeSize = null;
        Rebuild(prototypeTools, () =>
        {
            var modes = Segments("prototype-mode", "Show", new[] { PrototypeMode.Page, PrototypeMode.Code }.Select(mode =>
            {
                var words = mode == PrototypeMode.Page ? "Preview" : "Code";
                return new Segment($"prototype-mode-{AppSettings.RawValue(mode)}", words, mode == PrototypeMode.Page ? "The running page" : "Its files",
                    Ui.Text(words, 13, null, mode == prototypeMode ? Ui.TextPrimary : Ui.TextSecondary), mode == prototypeMode, () => ShowPrototypeMode(mode));
            }));
            FrameworkElement? widths = null;
            if (page && tier < 2)
            {
                widths = Segments("prototype-width", "Width", PrototypeWidths.All.Select(width => new Segment(
                    $"prototype-width-{AppSettings.RawValue(width)}", width.Title(), width.Title(),
                    Ui.Icon(width switch { PrototypeWidth.Tablet => LineIcon.Tablet, PrototypeWidth.Mobile => LineIcon.Phone, _ => LineIcon.Desktop }, 16,
                        width == prototypeWidth ? Ui.TextPrimary : Ui.TextSecondary),
                    width == prototypeWidth, () =>
                    {
                        prototypeWidth = width;
                        LayoutPrototype(glide: true);
                        RedrawPrototype();
                    })));
            }
            if (page && tier == 0)
            {
                prototypeSize = Ui.Small(prototypeFit.Says).Id("prototype-size");
                prototypeSize.MinWidth = 44;
                prototypeSize.VerticalAlignment = VerticalAlignment.Center;
            }
            prototypeCommentButton = page
                ? BarToggle(Ui.Row(6, Ui.Icon(LineIcon.Comment, 16, web.Commenting ? Ui.TextPrimary : Ui.TextSecondary),
                        tier == 0 ? Ui.Text("Comment", 13, null, web.Commenting ? Ui.TextPrimary : Ui.TextSecondary) : null),
                        web.Commenting, () => SetCommenting(!web.Commenting))
                    .Tip("Comment on something in the page (C)").Id("prototype-comment-mode", "Comment")
                : null;
            var reload = page ? Ui.IconButton(LineIcon.Refresh, "Reload: start the page again from its first screen", ReloadPrototype, "F5").Id("prototype-reload", "Reload") : null;
            var open = SideShown ? null
                : BarToggle(Ui.Row(6, Ui.Icon(LineIcon.Sidebar, 16, Ui.TextSecondary), prototype.OpenComments > 0 ? Ui.Small(prototype.OpenComments.ToString(), Ui.TextSecondary) : null), false, TogglePrototypeSide)
                    .Tip("Comments and Adjust (Ctrl Shift C)").Id("prototype-side-open", "Show comments and Adjust");
            var tools = Ui.Row(tier == 0 ? 14 : 8, widths, prototypeSize, OptionButtons(prototype, shown, options, words: tier == 0),
                Ui.Row(2, prototypeCommentButton, reload, open));
            prototypeTools.Children.Add(Ui.Columns("*,auto", modes.Align(HorizontalAlignment.Left, VerticalAlignment.Center), tools.Align(vertical: VerticalAlignment.Center)));
        });
    }

    /// A 28 px button with no edge that is on or off: a tab of the side column, Comment.
    private static Button BarToggle(UIElement content, bool on, Action click)
    {
        var button = new Button
        {
            Content = content,
            Height = 28,
            MinWidth = 28,
            Padding = new Thickness(9, 0, 9, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = on ? Ui.Selected : Ui.Transparent,
        };
        if (on) AutomationProperties.SetItemStatus(button, "On");
        button.Click += (_, _) => click();
        return button;
    }

    private void ShowPrototypeMode(PrototypeMode mode)
    {
        if (mode == prototypeMode) return;
        prototypeMode = mode;
        // Code has nothing to point at.
        if (mode == PrototypeMode.Code && prototypeWeb is { } web) web.Commenting = false;
        RedrawPrototype();
    }

    private PrototypeFit prototypeFit = new(PrototypeFit.Desktop, 800, 1);

    /// Puts the page on the stage: in the middle, 16 px from the edges, as wide as the chosen width.
    /// The web view gets its new size at once and lays its page out once; `glide` lets the ground
    /// under it go there in 240 ms while the page comes in on it.
    private void LayoutPrototype(bool glide = false)
    {
        var (room, height) = (prototypeStage.ActualWidth - 32, prototypeStage.ActualHeight - 20);
        if (prototypeWeb is not { } web || room < 40 || height < 40) return;
        prototypeFit = PrototypeFit.Of(prototypeWidth, room, height);
        var before = prototypeFrame.Width;
        foreach (var part in new FrameworkElement[] { prototypeFrame, prototypeLoading })
        {
            part.Width = prototypeFit.ShownWidth;
            part.Height = height;
        }
        web.Place(prototypeFit);
        foreach (var part in new[] { prototypeFrame, prototypeLoading, web.Element })
        {
            Canvas.SetLeft(part, 16 + (room - prototypeFit.ShownWidth) / 2);
            Canvas.SetTop(part, 4);
        }
        if (prototypeSize is not null) prototypeSize.Text = prototypeFit.Says;
        if (!glide || !(before > 0)) return;
        Motion.Stretch(prototypeFrame, before / prototypeFrame.Width);
        Motion.Reveal(web.Element, y: 0, milliseconds: 240);
    }

    /// The version and variant on screen: what the web view loaded, or before that what it is about to.
    private (string Id, long Version, string Variant) ShownOf(Prototype prototype) =>
        prototypeWeb?.Shown is { } loaded && loaded.Id == prototype.Id
            ? loaded
            : (prototype.Id, prototype.Version, prototype.Variant.Length > 0 ? prototype.Variant : "A");

    /// View › Reload Prototype (F5).
    public void ReloadPrototype()
    {
        if (Model.OpenPrototype is { } open && prototypeWeb is not null) ReloadPrototype(open);
    }

    /// Sends the web view to a version. A frame's picture is of what the newest version opens with, so only that takes a new one.
    private void LoadPrototype(Prototype prototype, long version, string variant)
    {
        var picture = version == prototype.Version && variant == (prototype.Variant.Length > 0 ? prototype.Variant : "A");
        string? File(bool large) => picture ? PrototypePictures.File(shell.Launch, prototype.Id, large) : null;
        _ = prototypeWeb!.Show(prototype, version, variant, File(false), File(true));
    }

    /// The version and variant on screen again, from the first screen.
    private void ReloadPrototype(Prototype prototype)
    {
        var current = Model.OpenPrototype ?? prototype;
        var shown = ShownOf(current);
        LoadPrototype(current, shown.Version, shown.Variant);
        RedrawPrototype();
    }

    /// The newest version there is now, in the variant picked of it: what a new open shows.
    private void ShowNewestPrototype(Prototype prototype)
    {
        var current = Model.OpenPrototype ?? prototype;
        prototypeNewest = current.Version;
        LoadPrototype(current, current.Version, current.Variant.Length > 0 ? current.Variant : "A");
        prototypeCodeFile = null;
        RedrawPrototype();
    }

    /// Any version there is, in a variant it has: the versions menu and Compare.
    private void ShowPrototypeVersion(long version)
    {
        if (Model.OpenPrototype is not { } open) return;
        var options = OptionsOf(open, version);
        var now = ShownOf(open).Variant;
        prototypeNewest = open.Version;
        LoadPrototype(open, version, options.Contains(now) ? now : "A");
        prototypeCodeFile = null;
        RedrawPrototype();
    }

    /// One line under the bar when there is something to say: the page didn't load, a newer version
    /// was saved, or the page asked for something that was refused.
    private void RenderPrototypeNotice(Prototype prototype)
    {
        var web = prototypeWeb!;
        string? text = null;
        var ink = Ui.TextPrimary;
        FrameworkElement? action = null;
        var shown = web.Shown is { } loaded && loaded.Id == prototype.Id ? loaded.Version : prototype.Version;
        if (prototypeCompare is { } old && (old.Id != prototype.Id || old.New != prototype.Version)) prototypeCompare = null;
        if (web.Problem is { } problem)
        {
            (text, ink) = (problem, Ui.Late);
            action = Ui.Button("Reload", () => ReloadPrototype(prototype)).Id("prototype-notice-reload");
        }
        else if (prototypeCompare is { } two)
        {
            text = "Compare";
            action = Ui.Row(8,
                Segments("prototype-compare", "Version", new[] { two.Old, two.New }.Select(version => new Segment($"prototype-compare-{version}", $"Version {version}", $"Show version {version}",
                    Ui.Text($"Version {version}", 13, null, version == shown ? Ui.TextPrimary : Ui.TextSecondary), version == shown, () => ShowPrototypeVersion(version)))),
                Ui.Button("Done", () =>
                {
                    prototypeCompare = null;
                    if (ShownOf(prototype).Version != prototype.Version) ShowNewestPrototype(prototype);
                    else RedrawPrototype();
                }).Id("prototype-compare-done"));
        }
        else if (shown < prototype.Version && prototype.Version == prototypeNewest)
        {
            text = $"You look at Version {shown}. Agents work on version {prototype.Version}.";
            action = Ui.Row(8,
                Ui.Button($"Back to version {prototype.Version}", () => ShowNewestPrototype(prototype), kind: ButtonKind.Quiet).Id("prototype-notice-newer", $"Back to version {prototype.Version}"),
                Ui.Button("Use this one", () =>
                {
                    var now = ShownOf(prototype);
                    if (Model.UsePrototypeVersion(Model.OpenPrototype ?? prototype, now.Version, now.Variant) is not null) ShowNewestPrototype(prototype);
                }).Tip($"Makes version {shown} the newest one, for you and your agents").Id("prototype-notice-use"));
        }
        else if (shown < prototype.Version)
        {
            text = $"Version {prototype.Version} is here";
            action = Ui.Row(8,
                Ui.Button("Compare", () =>
                {
                    prototypeCompare = (prototype.Id, shown, prototype.Version);
                    ShowPrototypeVersion(prototype.Version);
                }, kind: ButtonKind.Quiet).Tip($"Go back and forth between version {shown} and version {prototype.Version}").Id("prototype-notice-compare"),
                Ui.Button("Show", () => ShowNewestPrototype(prototype)).Id("prototype-notice-newer", $"Show version {prototype.Version}"));
        }
        else if (web.Refused > 0)
        {
            text = (web.Refused == 1 ? "The page asked for something outside its own files, which was refused: "
                : $"The page asked {web.Refused} times for something outside its own files, which was refused. The first: ") + web.FirstRefused;
            ink = Ui.TextSecondary;
        }
        if (text is null)
        {
            prototypeNotice.Child = null;
            prototypeNotice.Tag = null;
            prototypeNotice.Visibility = Visibility.Collapsed;
            return;
        }
        var stamp = $"{Look}|{text}|{shown}|{prototype.Version}|{prototypeCompare}";
        if (prototypeNotice.Tag as string == stamp) return;
        prototypeNotice.Tag = stamp;
        var line = Ui.Text(text, 13, null, ink, wrap: true).Id("prototype-notice-text");
        line.VerticalAlignment = VerticalAlignment.Center;
        prototypeNotice.Child = Ui.Columns("*,auto", line, action?.Margin(12, 0, 0, 0));
        prototypeNotice.Padding = new Thickness(18, 6, 16, 6);
        prototypeNotice.MinHeight = 40;
        prototypeNotice.Background = Ui.AccentWash;
        prototypeNotice.Visibility = Visibility.Visible;
        // Said once by a screen reader when it appears, without taking the keyboard.
        AutomationProperties.SetLiveSetting(prototypeNotice, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetName(prototypeNotice, text);
    }

    private void RenderPrototypeBody(Prototype prototype)
    {
        var web = prototypeWeb!;
        prototypeBody.Background = Ui.Sunk;
        prototypeFrame.Background = Ui.Raised;
        var code = prototypeMode == PrototypeMode.Code;
        // Hidden behind Code the page keeps its place; it is suspended until it shows again.
        web.Element.Visibility = prototypeFrame.Visibility = code ? Visibility.Collapsed : Visibility.Visible;
        prototypeCodeHost.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        if (!code)
        {
            prototypeCodeHost.Child = null;
            prototypeCodeKey = null;
        }
        else
        {
            // Made again only when it would show something else, so its scroll place and selection stay.
            var shown = ShownOf(prototype);
            var key = $"{shown}|{prototypeCodeFile}|{Look}";
            if (key != prototypeCodeKey || prototypeCodeHost.Child is null) prototypeCodeHost.Child = PrototypeCode(prototype);
            prototypeCodeKey = key;
        }
        RenderPrototypeLoading(prototype);
        RenderPrototypeSide(prototype);
    }

    /// Until the page is there (the first open also starts the web view), its place shows the
    /// card's picture under a moving bar, so a click on a card is answered at once.
    private void RenderPrototypeLoading(Prototype prototype)
    {
        var web = prototypeWeb!;
        // Only until an open's first screen is there: Reload and another version or variant swap
        // the page in a moment, and a picture between them would only flicker.
        if (web.IsLoaded) prototypeLoadedOpen = prototypeOpenSeen;
        var loading = prototypeMode == PrototypeMode.Page && !web.IsLoaded && web.Problem is null && prototypeLoadedOpen != prototypeOpenSeen;
        if (!loading)
        {
            prototypeLoading.Visibility = Visibility.Collapsed;
            prototypeLoading.Child = null;
            return;
        }
        prototypeLoading.Background = Ui.Raised;
        prototypeLoading.Visibility = Visibility.Visible;
        if (prototypeLoading.Child is not null && prototypeLoading.Tag as string == prototype.Id) return;
        prototypeLoading.Tag = prototype.Id;
        // The large picture has the first screen at the page's own width: the live page takes its place unseen.
        Image? picture = null;
        if (PrototypePictures.Kept(shell.Launch, prototype.Id, large: true) is { } large)
        {
            picture = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            _ = PrototypePictures.Load(picture, large, 1280);
        }
        picture ??= PrototypePictures.Of(shell.Launch, prototype.Id);
        var bar = new ProgressBar { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(bar, "Loading the page");
        var layers = new Grid();
        if (picture is not null) layers.Children.Add(picture);
        layers.Children.Add(bar);
        prototypeLoading.Child = layers;
    }

    /// The files of the version shown: their names on the left, the text of one on the right.
    private FrameworkElement PrototypeCode(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var files = (Model.Attempt(() => Model.Store.PrototypeVersions(prototype.Id)) ?? new List<PrototypeVersion>())
            .FirstOrDefault(version => version.Number == shown.Version && version.Variant == shown.Variant)?.Files ?? new List<PrototypeFile>();
        var current = files.FirstOrDefault(file => file.Path == prototypeCodeFile) ?? files.FirstOrDefault(file => file.Path == "index.html") ?? files.FirstOrDefault();
        var list = new StackPanel { Spacing = 1, Padding = new Thickness(6) };
        foreach (var file in files)
        {
            var path = Ui.Text(file.Path, 13, null, file == current ? Ui.TextPrimary : Ui.TextSecondary);
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = Ui.Subtle(path, () =>
            {
                prototypeCodeFile = file.Path;
                RedrawPrototype();
            }).Tip($"{file.Path}, {PrototypeSite.Size(file.Size)}").Id($"prototype-file-{file.Path}", file.Path);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            if (file == current)
            {
                row.Background = Ui.Selected;
                AutomationProperties.SetItemStatus(row, "Current");
            }
            list.Children.Add(row);
        }
        string? copies = null;
        FrameworkElement text;
        if (current is null) text = Ui.Caption("This version has no files.").Center();
        else if (!PrototypeSite.IsText(current.Path)) text = Ui.Caption($"{current.Path} is not text ({PrototypeSite.Size(current.Size)}).").Center();
        else
        {
            string read;
            try
            {
                var folder = Model.Store.PrototypeFolder(prototype.Id, shown.Version, shown.Variant);
                read = PrototypeSite.FileIn(folder, current.Path) is { } path ? File.ReadAllText(path) : "";
            }
            catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException)
            {
                read = error.Message;
            }
            copies = read;
            text = CodeText(read, current.Path);
        }
        var right = new Grid { Children = { text } };
        if (copies is not null)
        {
            var copy = Ui.Button("Copy", () => CopyText(copies, $"{current!.Path} copied", next: ""), icon: LineIcon.Copy).Id("prototype-code-copy", "Copy this file");
            right.Children.Add(copy.Align(HorizontalAlignment.Right, VerticalAlignment.Top).Margin(0, 10, 18, 0));
        }
        var page = files.Count > 1
            ? Ui.Columns("180,auto,*", Ui.Scroll(list).Id("prototype-files", "Files"), new Border { Background = Ui.Line, Width = 1 }, right)
            : right;
        return new Border
        {
            Child = page,
            Background = Ui.Raised,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        }.Id("prototype-code", "Files of this version");
    }

    /// A file's text in the description fields' syntax colors: read-only, it can be selected and
    /// copied, and it scrolls both ways without wrapping.
    private static FrameworkElement CodeText(string text, string path)
    {
        var language = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var brushes = new Dictionary<MdColor, Brush>();
        var paragraph = new Microsoft.UI.Xaml.Documents.Paragraph();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        // ponytail: every line is laid out and colors stop after 2,000 lines; only the rows in view
        // (as the Spreadsheet does) if files this long are ever read here.
        for (var index = 0; index < lines.Length; index++)
        {
            // A control character is not text a run takes.
            var line = string.Create(lines[index].Length, lines[index], (span, from) =>
            {
                for (var at = 0; at < span.Length; at++) span[at] = char.IsControl(from[at]) && from[at] != '\t' ? ' ' : from[at];
            });
            if (index > 0) paragraph.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
            if (line.Length == 0) continue;
            if (index >= 2000 || line.Length > 2000)
            {
                paragraph.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = line });
                continue;
            }
            // A later color lies over an earlier one, as in the description fields.
            var colors = new MdColor?[line.Length];
            foreach (var (offset, length, color) in SyntaxHighlighter.Colors(line, language))
            {
                for (var at = Math.Max(0, offset); at < Math.Min(line.Length, offset + length); at++) colors[at] = color;
            }
            for (var start = 0; start < line.Length;)
            {
                var end = start + 1;
                while (end < line.Length && colors[end] == colors[start]) end++;
                var run = new Microsoft.UI.Xaml.Documents.Run { Text = line[start..end] };
                if (colors[start] is { } tint)
                {
                    if (!brushes.TryGetValue(tint, out var brush)) brushes[tint] = brush = MarkdownEditor.BrushOf(tint);
                    run.Foreground = brush;
                }
                paragraph.Inlines.Add(run);
                start = end;
            }
        }
        var block = new RichTextBlock
        {
            FontFamily = Ui.Mono,
            FontSize = 12,
            LineHeight = 21,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = Ui.TextPrimary,
            TextWrapping = TextWrapping.NoWrap,
            IsTextSelectionEnabled = true,
            Padding = new Thickness(20, 18, 20, 18),
        };
        block.Blocks.Add(paragraph);
        return new ScrollViewer
        {
            Content = block,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            // The keyboard scrolls it: Tab stops here, then the arrows and Page Up and Down.
            IsTabStop = true,
        }.Id("prototype-code-text", path);
    }

    internal static bool IsIn(DependencyObject element, DependencyObject ancestor)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, ancestor)) return true;
        }
        return false;
    }

    private static FrameworkElement? Find(DependencyObject under, string automationId)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(under); index++)
        {
            var child = VisualTreeHelper.GetChild(under, index);
            if (child is FrameworkElement element && AutomationProperties.GetAutomationId(element) == automationId) return element;
            if (Find(child, automationId) is { } found) return found;
        }
        return null;
    }
}
