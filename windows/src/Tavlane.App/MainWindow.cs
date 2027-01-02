using System.ComponentModel;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace Tavlane.App;

/// The app's window: an `AppWindow` and not XAML's `Window`, whose own content can't be drawn at another
/// size. A host over a `Window` can, but after a press on the title strip no tooltip opens in it any more.
public sealed class MainWindow
{
    public AppWindow AppWindow { get; } = AppWindow.Create();
    public DispatcherQueue DispatcherQueue { get; } = DispatcherQueue.GetForCurrentThread();

    public AppModel Model { get; }
    public AppSettings Settings => Model.Settings;
    public Launch Launch { get; }

    public Grid Root { get; } = new();
    public Canvas Overlay { get; } = new() { IsHitTestVisible = true };
    public SidebarView Sidebar { get; }
    public ThemeBackdrop Backdrop { get; }

    /// Everything is drawn in this host, at the display's scale times `TextSize`: text, rows, and icons
    /// grow together, and a page gets less room, as in a narrower window.
    private readonly DesktopWindowXamlSource host = new();
    public double TextSize { get; private set; }

    /// The title strip, 44 px: the app menu button, the path, and room to drag the window by.
    private const double TitleHeight = 44;
    private readonly ColumnDefinition systemButtons = new() { Width = new GridLength(140) };
    private readonly Grid titleBar = new() { Height = TitleHeight };
    private readonly Button appMenuButton = new();
    /// The title strip over the page: everything beside the sidebar. It glides as one when the sidebar's column changes.
    private readonly Grid main = new();
    private readonly SolidColorBrush pathInk = new();
    private readonly TextBlock pathProject;
    private readonly TextBlock pathPage = Ui.Text("", 13, FontWeights.SemiBold);
    /// What is open on the page, a task or a prototype: the page's name steps back for it.
    private readonly TextBlock pathItem = Ui.Text("", 13, FontWeights.SemiBold);
    private readonly Microsoft.UI.Xaml.Shapes.Path pathItemChevron;
    private readonly Microsoft.UI.Xaml.Shapes.Path pathChevron;
    /// Alt went down and nothing else since: letting it go opens the app menu.
    private bool altAlone;
    // SemiBold, so the wordmark doesn't read as another menu and still matches the rest of the Windows UI. Same weight in both themes.
    private readonly Grid body = new();
    private double preferredInspectorWidth = TaskPanel.DefaultWidth;
    private readonly ColumnDefinition sidebarColumn = new();
    private readonly Canvas sidebarHost = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RectangleGeometry sidebarClip = new();
    // The sidebar's column is set once when it opens or closes; the sidebar and the page then slide
    // with the compositor (OB-47). True while it is still sliding out and its host is shown for it.
    private bool sidebarLeaving;
    /// The strip still shows, fading, while the sidebar comes in over it.
    private bool railLeaving;
    /// Counts the sidebar's movements: one that ends late ends nothing but itself.
    private int sidebarMove;
    /// The page's own shape in its new place while the page glides there, so its right end is never bare.
    private readonly Border pageGround = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    internal ThemeBackdrop PeekGround { get; }
    private readonly Border pageCard = new();
    private readonly Grid pageGrid = new();
    private readonly ContentControl pageHost = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    /// What had the keyboard as the task panel opened: it gets it back.
    private FrameworkElement? beforeInspector;
    /// The same for a task's full page and the settings pages, which lie over the page.
    private FrameworkElement? beforeOver;
    private bool pageIsUnder;
    private WorkLayout shownLayout;
    /// The task panel lies over the right of the page (OB-50), so the page keeps its size.
    private readonly Grid inspectorHost = new() { HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
    /// Under 1,000 px of window the panel covers most of the page: this dims the rest, and a click on it closes the panel.
    private readonly Border inspectorScrim = new() { Visibility = Visibility.Collapsed };
    /// The task panel is on its way out: it is still shown until it is.
    private bool inspectorLeaving;
    private readonly TaskPanel taskPanel;
    private readonly HomeView home;
    private readonly ProjectView projectView;
    private readonly TaskPage taskPage;
    /// The Hand off popover, the same for a task, a project, and a diagram.
    public HandOff HandOff { get; }
    private readonly Presenter presenter;
    private readonly SearchPalette palette;
    private readonly TaskSheet taskSheet;
    private bool warmed;
    private readonly Border edgePeek = new() { Width = 8, Background = Ui.Solid(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Left };
    private const double ScrollOrigin = 1800;
    private readonly ScrollViewer projectScrollSurface = new()
    {
        Background = Ui.Transparent,
        Opacity = 0,
        IsHitTestVisible = false,
        HorizontalScrollMode = ScrollMode.Enabled,
        VerticalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        IsTabStop = false,
        Content = new Border { Width = 6000, Height = 6000, Background = Ui.Transparent },
    };
    private bool resettingProjectScroll;
    private Windows.Foundation.Point? lastPointerPosition;
    private ButtonBase? pendingShiftButton;
    private string? shortcutsSignature;
    private readonly ResizeGrip sidebarGrip = new();
    private readonly ResizeGrip inspectorGrip = new(onLeftEdge: true) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 0, 0, 0) };
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer backups = new() { Interval = TimeSpan.FromHours(1) };
    private bool renderQueued;
    private bool closed;
    private bool isPeeking;
    private bool hadDraft;
    private readonly NewProjectPage newProject;
    private bool sidebarOpen;
    private double pageInset;
    private string? shownProjectId;
    private string? shownPage;
    private bool shownInspector;
    private readonly SettingsPage settingsPage;
    private readonly ArchivePage archivePage;
    private readonly ProjectSettingsPage projectSettings;
    private ToastHost? toasts;
    private UpdateSchedule updates = null!;

    public MainWindow(AppModel model, Launch launch)
    {
        Model = model;
        Launch = launch;
        AppWindow.Title = "Tavlane";
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        // The system's own buttons, 32 px high, sit at the top of the 44 px strip.
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        AppIcon.Apply(AppWindow);
        RestoreBounds();
        Ui.IsDark = Settings.Choice(SettingKey.Appearance, AppAppearance.System) switch
        {
            AppAppearance.Light => false,
            AppAppearance.Dark => true,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
        };

        TextSize = Core.TextSize.Of(Settings);
        MenuOpen = (menu, open) =>
        {
            if (open) openMenu = menu;
            else if (openMenu == menu) openMenu = null;
            UpdateTitleBarRegions();
        };
        Backdrop = new ThemeBackdrop(this);
        PeekGround = new ThemeBackdrop(this, overPage: true);
        Sidebar = new SidebarView(this);
        model.Pager = Sidebar.Pager;
        taskPanel = new TaskPanel(this);
        home = new HomeView(this);
        projectView = new ProjectView(this);
        HandOff = new HandOff(this);
        taskPage = new TaskPage(this);
        settingsPage = new SettingsPage(this);
        archivePage = new ArchivePage(this);
        projectSettings = new ProjectSettingsPage(this);
        newProject = new NewProjectPage(this);
        presenter = new Presenter(this);
        palette = new SearchPalette(this);
        taskSheet = new TaskSheet(this);

        pathProject = Ui.Text("", 13, null, pathInk);
        pathChevron = Ui.Icon(LineIcon.ChevronRight, 12, pathInk);
        pathItemChevron = Ui.Icon(LineIcon.ChevronRight, 12, pathInk);
        BuildLayout();
        ApplyAppearance();
        host.Initialize(AppWindow.Id);
        host.SiteBridge.ResizePolicy = Microsoft.UI.Content.ContentSizePolicy.None;
        host.Content = Root;
        // Tab past the last control goes on at the first one.
        host.TakeFocusRequested += (_, e) => host.NavigateFocus(new XamlSourceFocusNavigationRequest(e.Request.Reason));
        LayoutHost();
        host.SiteBridge.Show();

        Root.LayoutUpdated += (_, _) => ScaleTips();

        model.PropertyChanged += OnModelChanged;
        model.Reloaded += Invalidate;
        Motion.Allowed = Settings.Bool(SettingKey.Animations);
        Settings.Changed += OnSettingChanged;
        Root.ActualThemeChanged += (_, _) =>
        {
            Ui.IsDark = Root.ActualTheme == ElementTheme.Dark;
            UpdateChromeTheme();
            RenderNow();
        };
        Root.SizeChanged += (_, e) => Ui.WindowWidth = e.NewSize.Width;
        Root.Loaded += (_, _) =>
        {
            Ui.IsDark = Root.ActualTheme == ElementTheme.Dark;
            UpdateChromeTheme();
            if (Launch.IsTest)
            {
                // The UI tests read this line: no command may be lost between the table and the app menu.
                var missing = Commands.MissingFromAppMenu(this);
                Program.Log(missing.Count == 0 ? $"MENU {Commands.All(this).Count()} commands, all in the app menu" : $"MENU missing: {string.Join(", ", missing)}");
                // And this one: every setting of the catalog has a row on the Settings page.
                var unshown = settingsPage.Missing();
                Program.Log(unshown.Count == 0 ? $"SETTINGS {SettingEntry.All.Count} entries, all on the page" : $"SETTINGS missing: {string.Join(", ", unshown)}");
            }
            RenderNow();
        };
        // The day, or on Home the minute, the window was last drawn in: past midnight what is late, and
        // on Home "12 minutes ago", is another.
        var drawnAt = "";
        poll.Tick += (_, _) =>
        {
            Model.FinishDeletes();
            model.FinishStarting();
            model.PollOutsideChanges();
            var now = Day.Now().ToString(model.Destination.IsHome ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (drawnAt.Length > 0 && drawnAt != now) Invalidate();
            drawnAt = now;
        };
        poll.Start();
        if (launch.Copied)
        {
            Model.Toasts.Show(new Toast
            {
                Id = "data-copied", Title = "Your projects are here", Stays = TimeSpan.Zero,
                Text = "They were copied from the other Tavlane on this computer, and both use this copy from now on. Restart your AI tools, and the other Tavlane if it is open: until then they still write to the old one.",
                Buttons = [new ToastButton("OK", "toast-close", () => Model.Toasts.Dismiss("data-copied"))],
            });
        }
        void RunBackup() => _ = Backups.RunIfDueAsync(model.StorePath, Settings,
            message => DispatcherQueue.TryEnqueue(() => model.ErrorMessage = message));
        backups.Tick += (_, _) => RunBackup();
        backups.Start();
        if (!launch.IsTest) RunBackup();
        // A few seconds after the window is up, then every hour while it stays open (`UpdateSchedule`).
        updates = new UpdateSchedule(Settings, launch.IsTest);
        poll.Tick += (_, _) =>
        {
            if (!ProjectStore.IsStoreVersion && updates.IsDue) _ = CheckForUpdates(quiet: true);
        };
        AppWindow.Closing += (_, e) =>
        {
            // Text that waits for a choice, or that could not be saved, keeps the window open: once for
            // a save that fails, so an app whose drive is gone can still be closed.
            FlushText();
            var unsaved = Model.Toasts.Current?.Id == AppModel.SaveFailed;
            if (Model.Conflicts.Count == 0 && (!unsaved || warnedUnsaved)) return;
            warnedUnsaved = unsaved;
            e.Cancel = true;
            Invalidate();
        };
        AppWindow.Destroying += (_, _) =>
        {
            Leave();
            Application.Current.Exit();
        };
        activation = InputActivationListener.GetForWindowId(AppWindow.Id);
        activation.InputActivationChanged += (_, _) =>
        {
            var active = activation.State == InputActivationState.Activated;
            UpdateProjectScrollSurface(active && ShiftIsDown());
            if (active) FocusHost();
        };
        AppWindow.Changed += (_, e) =>
        {
            // Nothing repeats while the window is minimised.
            Motion.Pause(AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized });
            if (e.DidSizeChange) KeepMinimumSize();
            if (e.DidSizeChange || e.DidPositionChange) LayoutHost();
            if (e.DidSizeChange || e.DidPositionChange) SaveBoundsSoon();
            if (e.DidPresenterChange) Invalidate();
            // Windows takes the keyboard once more at the end of a restore.
            if (e.DidSizeChange && activation.State == InputActivationState.Activated) FocusHost();
        };
    }

    private readonly InputActivationListener activation;

    /// The keyboard goes from the window back to where it was in the host.
    private void FocusHost() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (!closed && GetFocus() == Handle) SetFocus(Win32Interop.GetWindowFromWindowId(host.SiteBridge.WindowId));
    });

    public void Close()
    {
        Leave();
        AppWindow.Destroy();
    }

    /// Saves what is open, once, before the window goes.
    private void Leave()
    {
        if (closed) return;
        // What is saved below asks for a render, and there is no window left to draw in.
        closed = true;
        FlushText();
        Model.FinishDeletes(all: true);
        taskPanel.Leave();
        taskPage.Leave();
        DraftPictures.Clear();
        Model.SaveHome();
        Model.SaveRecent();
        SaveBounds();
        poll.Stop();
        backups.Stop();
    }

    private void BuildLayout()
    {
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleHeight) });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(Backdrop.Element);
        Grid.SetRowSpan(Backdrop.Element, 2);

        // The strip: the app menu, the path, then empty room that drags the window, and 140 px for
        // the system's buttons. Its left end is where the sidebar's column ends.
        appMenuButton.Content = Ui.Icon(LineIcon.Menu, 16, Ui.TextSecondary);
        appMenuButton.Width = 28;
        appMenuButton.Height = 28;
        appMenuButton.MinWidth = 0;
        appMenuButton.MinHeight = 0;
        appMenuButton.Padding = new Thickness(0);
        appMenuButton.Background = Ui.Transparent;
        appMenuButton.BorderThickness = new Thickness(0);
        appMenuButton.CornerRadius = new CornerRadius(6);
        appMenuButton.Margin = new Thickness(6, 0, 6, 0);
        appMenuButton.VerticalAlignment = VerticalAlignment.Center;
        appMenuButton.Id("app-menu", "App menu").Tip("App menu (Alt)");
        appMenuButton.Click += (_, _) => OpenAppMenu();
        pathChevron.Margin = pathItemChevron.Margin = new Thickness(6, 1, 6, 0);
        pathChevron.VerticalAlignment = pathItemChevron.VerticalAlignment = pathItem.VerticalAlignment = VerticalAlignment.Center;
        pathProject.VerticalAlignment = VerticalAlignment.Center;
        pathPage.VerticalAlignment = VerticalAlignment.Center;
        var path = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false, Children = { pathProject, pathChevron, pathPage, pathItemChevron, pathItem } }.Id("titlebar-path");
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(systemButtons);
        titleBar.Background = Ui.Transparent;
        titleBar.Children.Add(appMenuButton);
        Grid.SetColumn(path, 1);
        titleBar.Children.Add(path);
        titleBar.SizeChanged += (_, _) => UpdateTitleBarRegions();
        appMenuButton.SizeChanged += (_, _) => UpdateTitleBarRegions();

        sidebarOpen = HasSidebar && Model.IsSidebarVisible;
        sidebarColumn.Width = new GridLength(sidebarOpen ? SidebarWidth : HasSidebar ? RailWidth : 0);
        body.ColumnDefinitions.Add(sidebarColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Canvas.SetZIndex(Sidebar.Rail, 1);
        body.Children.Add(Sidebar.Rail);
        sidebarHost.Clip = sidebarClip;
        sidebarHost.SizeChanged += (_, e) =>
            sidebarClip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        body.SizeChanged += (_, e) =>
        {
            Sidebar.Element.Height = e.NewSize.Height;
            if (sidebarOpen != SidebarShown) UpdateSidebarLayout();
        };
        Sidebar.Element.Width = SidebarWidth;
        sidebarHost.Children.Add(Sidebar.Element);
        Grid.SetColumnSpan(sidebarHost, 2);
        Canvas.SetZIndex(sidebarHost, 4);
        body.Children.Add(sidebarHost);
        sidebarGrip.HorizontalAlignment = HorizontalAlignment.Right;
        sidebarGrip.Margin = new Thickness(0, 0, -4, 0);
        sidebarGrip.Resized += width =>
        {
            var clamped = Math.Clamp(width, Tavlane.Core.Sidebar.MinWidth, Tavlane.Core.Sidebar.MaxWidth);
            sidebarColumn.Width = new GridLength(clamped);
            LayoutSidebar(clamped, clamped);
            if (Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window) == ThemeTint.Sidebar) Backdrop.Render();
        };
        sidebarGrip.Finished += () => Settings.Set(SettingKey.SidebarWidth, sidebarColumn.Width.Value);
        sidebarGrip.CurrentWidth = () => sidebarColumn.Width.Value;
        body.Children.Add(sidebarGrip);
        Canvas.SetZIndex(sidebarGrip, 5);

        pageGrid.Children.Add(pageHost);
        // A task's full page lies in the page's place while it shows; the page under it keeps its scroll place.
        taskPage.Element.Visibility = Visibility.Collapsed;
        pageGrid.Children.Add(taskPage.Element);
        settingsPage.Element.Visibility = Visibility.Collapsed;
        pageGrid.Children.Add(settingsPage.Element);
        archivePage.Element.Visibility = Visibility.Collapsed;
        pageGrid.Children.Add(archivePage.Element);
        projectSettings.Element.Visibility = Visibility.Collapsed;
        pageGrid.Children.Add(projectSettings.Element);
        newProject.Element.Visibility = Visibility.Collapsed;
        pageGrid.Children.Add(newProject.Element);
        pageGrid.SizeChanged += (_, _) =>
        {
            if (shownInspector) LayoutInspector();
        };
        inspectorScrim.Tapped += (_, _) => Model.SelectedTaskId = null;
        // Escape closes the task panel also from the page beside it, where a click on a row leaves the keyboard,
        // once what is on the page had it: a drag, chosen rows, a field.
        pageHost.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != VirtualKey.Escape || !Model.ShowsInspector) return;
            e.Handled = true;
            Model.SelectedTaskId = null;
        };
        pageGrid.Children.Add(inspectorScrim);
        preferredInspectorWidth = Settings.Double(SettingKey.PanelWidth);
        inspectorHost.Children.Add(taskPanel.Element);
        inspectorHost.Children.Add(inspectorGrip);
        pageGrid.Children.Add(inspectorHost);
        inspectorGrip.CurrentWidth = () => inspectorHost.ActualWidth;
        inspectorGrip.Resized += width =>
        {
            preferredInspectorWidth = Math.Clamp(width, TaskPanel.MinWidth, TaskPanel.MaxWidth);
            LayoutInspector();
        };
        inspectorGrip.Finished += () => Settings.Set(SettingKey.PanelWidth, preferredInspectorWidth);
        pageCard.Child = pageGrid;
        pageCard.BorderThickness = new Thickness(1);
        // Beside the sidebar: the title strip over the page. The sidebar runs the window's whole height.
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleHeight) });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        main.Children.Add(titleBar);
        Grid.SetRow(pageCard, 1);
        main.Children.Add(pageCard);
        Grid.SetColumn(main, 1);
        Grid.SetColumn(pageGround, 1);
        body.Children.Add(pageGround);
        body.Children.Add(main);

        edgePeek.PointerEntered += (_, _) => Peek(true);
        Grid.SetColumnSpan(edgePeek, 2);
        body.Children.Add(edgePeek);
        Canvas.SetZIndex(edgePeek, 6);
        Grid.SetColumnSpan(projectScrollSurface, 2);
        Canvas.SetZIndex(projectScrollSurface, 7);
        body.Children.Add(projectScrollSurface);
        projectScrollSurface.Loaded += (_, _) => ResetProjectScroll();
        projectScrollSurface.SizeChanged += (_, _) =>
        {
            if (!projectScrollSurface.IsHitTestVisible) ResetProjectScroll();
        };
        projectScrollSurface.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (CanScrollProjects() && (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) || ShiftIsDown()))
            {
                Sidebar.Pager.OnWheel(e, Root);
                e.Handled = true;
            }
        }), true);
        projectScrollSurface.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(Root);
            lastPointerPosition = point.Position;
            if (!point.Properties.IsLeftButtonPressed) return;
            pendingShiftButton = HitButtonInPage(point.Position);
        }), true);
        projectScrollSurface.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(Root).Position;
            lastPointerPosition = point;
            var pressed = pendingShiftButton;
            pendingShiftButton = null;
            if (pressed is not null && ReferenceEquals(pressed, HitButtonInPage(point)) &&
                FrameworkElementAutomationPeer.CreatePeerForElement(pressed)?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            {
                invoke.Invoke();
                e.Handled = true;
            }
            UpdateProjectScrollSurface(ShiftIsDown());
        }), true);
        projectScrollSurface.PointerCaptureLost += (_, _) => pendingShiftButton = null;
        projectScrollSurface.PointerCanceled += (_, _) => pendingShiftButton = null;
        projectScrollSurface.ViewChanged += (_, e) =>
        {
            if (!projectScrollSurface.IsHitTestVisible) return;
            var x = projectScrollSurface.HorizontalOffset - ScrollOrigin;
            var y = projectScrollSurface.VerticalOffset - ScrollOrigin;
            if (resettingProjectScroll)
            {
                if (!e.IsIntermediate && Math.Abs(x) < 1 && Math.Abs(y) < 1) resettingProjectScroll = false;
                return;
            }
            var delta = Math.Abs(x) >= Math.Abs(y) ? x : y;
            if (Math.Abs(delta) >= 24) Sidebar.Pager.CommitShiftScroll(Math.Sign(delta));
            if (!e.IsIntermediate)
            {
                Sidebar.Pager.EndShiftScroll();
                ResetProjectScroll();
            }
        };

        Grid.SetRowSpan(body, 2);
        Root.Children.Add(body);
        Grid.SetRowSpan(Overlay, 2);
        Root.Children.Add(Overlay);
        Cursors.Overlay = Overlay;
        Cursors.Watch(Root);
        toasts = new ToastHost(this, pageGrid);
        Grid.SetRowSpan(toasts.Element, 2);
        Root.Children.Add(toasts.Element);
        SyncShortcuts();
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            // Alt by itself, pressed and let go, opens the app menu; Alt with another key is that key's.
            altAlone = e.Key == VirtualKey.Menu && !e.KeyStatus.WasKeyDown ? true : e.Key == VirtualKey.Menu && altAlone;
            UpdateProjectScrollSurface(ShiftIsDown());
        }), true);
        Root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Menu && altAlone && Model.OpenPresentation is null && !Model.IsSearching)
            {
                e.Handled = true;
                OpenAppMenu();
            }
            altAlone = false;
            UpdateProjectScrollSurface(ShiftIsDown());
        }), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => altAlone = false), true);
        Root.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, e) => TrackPointer(e.GetCurrentPoint(Root).Position)), true);
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => TrackPointer(e.GetCurrentPoint(Root).Position)), true);
        Root.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) =>
        {
            lastPointerPosition = null;
            if (projectScrollSurface.IsHitTestVisible) UpdateProjectScrollSurface(ShiftIsDown());
        }), true);
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            // Ctrl with the wheel is the text size, except where it already has a meaning: the Timeline's scale and Design's zoom.
            if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) && !projectView.HasCtrlWheel(e.OriginalSource))
            {
                e.Handled = true;
                textWheel += e.GetCurrentPoint(Root).Properties.MouseWheelDelta;
                // A touchpad sends many small steps: one size a notch.
                if (Math.Abs(textWheel) < 120) return;
                StepTextSize(textWheel > 0 ? 1 : -1);
                textWheel = 0;
                return;
            }
            if (!e.Handled && CanScrollProjects() && (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) || ShiftIsDown()))
                Sidebar.Pager.OnWheel(e, Root);
        }), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (Model.OpenPresentation is not null || Model.IsDragging || presenter.IsOpen) return;
            var properties = e.GetCurrentPoint(Root).Properties;
            if (properties.IsXButton1Pressed)
            {
                // Back: out of Settings or a task's full page first.
                if (Model.ShowsArchive) archivePage.Back(steps: false);
                else if (Model.ShowsSettings || Model.ShowsProjectSettings) Model.CloseSettings();
                else if (Model.ShowsNewProject) Model.CancelNewProject();
                else if (Model.ShowsTaskPage) Model.CloseTaskPage();
                else if (Model.ShowsInsights) Model.CloseInsights();
                else Sidebar.ShowAdjacent(-1);
                e.Handled = true;
            }
            else if (properties.IsXButton2Pressed)
            {
                Sidebar.ShowAdjacent(1);
                e.Handled = true;
            }
        }), true);
    }

    private int textWheel;

    internal static bool ShiftIsDown() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down) ||
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftShift).HasFlag(CoreVirtualKeyStates.Down) ||
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.RightShift).HasFlag(CoreVirtualKeyStates.Down);

    private void TrackPointer(Windows.Foundation.Point position)
    {
        lastPointerPosition = position;
        if (projectScrollSurface.IsHitTestVisible || ShiftIsDown()) UpdateProjectScrollSurface(ShiftIsDown());
    }

    private ButtonBase? HitButtonInPage(Windows.Foundation.Point position)
    {
        if (pageCard.XamlRoot is null) return null;
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, pageCard))
        {
            if (element is ButtonBase button) return button;
        }
        return null;
    }

    private bool CanScrollProjects() => Settings.Bool(SettingKey.SwipeBetweenProjects) &&
        Model.OpenPresentation is null && !Model.IsDragging && !presenter.IsOpen &&
        (Root.XamlRoot is not { } xamlRoot || FocusManager.GetFocusedElement(xamlRoot) is not (TextBox or RichEditBox));

    private void UpdateProjectScrollSurface(bool shifted)
    {
        var active = shifted && CanScrollProjects() &&
            !(lastPointerPosition is { } position && HitButtonInPage(position) is not null);
        if (projectScrollSurface.IsHitTestVisible == active) return;
        projectScrollSurface.IsHitTestVisible = active;
        if (active)
        {
            ResetProjectScroll();
        }
        else
        {
            pendingShiftButton = null;
            Sidebar.Pager.EndShiftScroll();
            ResetProjectScroll();
        }
    }

    private void ResetProjectScroll()
    {
        if (projectScrollSurface.ScrollableWidth <= 0 && projectScrollSurface.ScrollableHeight <= 0)
        {
            resettingProjectScroll = false;
            return;
        }
        var needsReset = Math.Abs(projectScrollSurface.HorizontalOffset - ScrollOrigin) >= 1 ||
            Math.Abs(projectScrollSurface.VerticalOffset - ScrollOrigin) >= 1;
        if (!needsReset)
        {
            resettingProjectScroll = false;
            return;
        }
        resettingProjectScroll = projectScrollSurface.ChangeView(ScrollOrigin, ScrollOrigin, null, true);
    }

    internal double SidebarWidth => Math.Clamp(Settings.Double(SettingKey.SidebarWidth), Tavlane.Core.Sidebar.MinWidth, Tavlane.Core.Sidebar.MaxWidth);

    /// A popup that lies over the title strip while it is open: without its place among the regions a
    /// press on it there would drag the window.
    internal void LieOverTitleBar(FrameworkElement? popup)
    {
        overTitleBar = popup;
        UpdateTitleBarRegions();
    }
    private FrameworkElement? overTitleBar;

    /// A menu or popover opened (true) or closed (`Motion.Opens`).
    internal static Action<FlyoutBase, bool>? MenuOpen;
    private FlyoutBase? openMenu;

    private void UpdateTitleBarRegions()
    {
        if (Root.XamlRoot is not { } xamlRoot) return;
        var scale = xamlRoot.RasterizationScale;
        // The system's buttons keep their size, whatever the text's is.
        systemButtons.Width = new GridLength(140 / TextSize);
        RectInt32 Rect(FrameworkElement element)
        {
            var bounds = element.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return new RectInt32((int)(bounds.X * scale), (int)(bounds.Y * scale), (int)(bounds.Width * scale), (int)(bounds.Height * scale));
        }
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        source.SetRegionRects(NonClientRegionKind.Caption, [Rect(titleBar)]);
        // While a menu is open a press on the strip is the menu's: it may lie over the strip, and else it closes.
        if (openMenu is not null) source.SetRegionRects(NonClientRegionKind.Passthrough, [Rect(titleBar)]);
        else source.SetRegionRects(NonClientRegionKind.Passthrough, overTitleBar is { } popup ? [Rect(appMenuButton), Rect(popup)] : [Rect(appMenuButton)]);
    }

    public void UpdateChromeTheme()
    {
        var titleDark = Backdrop.TitleBarIsDark();
        titleBar.RequestedTheme = titleDark ? ElementTheme.Dark : ElementTheme.Light;
        var saved = Ui.IsDark;
        Ui.IsDark = titleDark;
        try
        {
            appMenuButton.Content = Ui.Icon(LineIcon.Menu, 16, Ui.TextSecondary);
            // Over a project theme the path has the sidebar's ink, at the opacity that reads on it.
            var themed = Backdrop.IsOn && Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window) == ThemeTint.Window;
            pathInk.Color = themed ? Theme.Ink(titleDark, Backdrop.SidebarInkOpacity(titleDark, 0.56)) : Theme.Text3.Color;
            pathPage.Foreground = pathItem.Text.Length > 0 ? pathInk : Ui.TextPrimary;
            pathItem.Foreground = Ui.TextPrimary;
            ColorButtons(AppWindow.TitleBar);
        }
        finally
        {
            Ui.IsDark = saved;
        }
    }

    /// The system's window buttons in the app's colors, over the app's own ground.
    internal static void ColorButtons(AppWindowTitleBar bar)
    {
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Ui.TextPrimaryColor;
        bar.ButtonHoverBackgroundColor = Theme.Hover.Color;
        bar.ButtonHoverForegroundColor = Ui.TextPrimaryColor;
        bar.ButtonPressedBackgroundColor = Theme.Selected.Color;
        bar.ButtonInactiveForegroundColor = Theme.Text3.Color;
    }


    public void Invalidate()
    {
        if (renderQueued || closed) return;
        renderQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, RenderQueued);
    }

    /// The render the queue runs. An exception that left this callback closed the app without
    /// `App.UnhandledException` hearing of it (exit code 0xC000027B, nothing in `app.log`, no error
    /// bar; OB-43): that event is XAML's, for what its own events call, and the dispatcher queue is
    /// not XAML. It is handed the error and ends the process. So a render that throws is caught
    /// here, logged, and shown in the error bar.
    private void RenderQueued()
    {
        if (closed) return;
        var started = Environment.TickCount64;
        try
        {
            RenderNow();
            if (Environment.TickCount64 - started is > 50 and var took) Program.Log($"render took {took} ms");
        }
        catch (Exception error)
        {
            Program.Log($"render failed: {error}");
            ShowError(error.Message);
        }
    }

    private void SyncShortcuts()
    {
        var sig = string.Join('|', Model.Projects.Take(9).Select(p => p.Key));
        if (sig == shortcutsSignature) return;
        shortcutsSignature = sig;
        Commands.RegisterShortcuts(Root, this);
    }

    /// The app menu, under its button (or opened by Alt alone): built as it opens, from `Commands`,
    /// so it always shows the commands as they are now.
    public void OpenAppMenu()
    {
        var menu = Commands.AppMenu(this);
        menu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft;
        menu.ShowAt(appMenuButton);
    }

    /// The path in the title strip: the project, then the page that shows.
    private void SyncPath()
    {
        var project = Model.Destination.IsHome || Model.ShowsSettings || Model.ShowsArchive || Model.ShowsNewProject ? null : Model.SelectedProject;
        pathProject.Text = project is null ? "" : project.Name.Length == 0 ? "Untitled" : project.Name;
        pathProject.Visibility = pathChevron.Visibility = project is null ? Visibility.Collapsed : Visibility.Visible;
        pathPage.Text = Model.ShowsSettings ? "Settings"
            : Model.ShowsArchive ? "Archive"
            : Model.ShowsNewProject ? "New project"
            : project is null ? "Home"
            : Model.ShowsProjectSettings ? ProjectTab.Overview.Title()
            : Model.ProjectTab.Title();
        pathItem.Text = project is null ? ""
            : Model.ShowsProjectSettings ? "Project settings"
            : Model.ShowsTaskPage && Model.SelectedTask is { } task ? Model.Identifier(task)
            : Model.ShowsInsights ? "Insights"
            : Model.ShowsPrototype && Model.OpenPrototype is { } prototype ? prototype.Name : "";
        var item = pathItem.Text.Length > 0;
        pathItemChevron.Visibility = item ? Visibility.Visible : Visibility.Collapsed;
        pathPage.FontWeight = item ? FontWeights.Normal : FontWeights.SemiBold;
        pathPage.Foreground = item ? pathInk : Ui.TextPrimary;
    }

    internal bool KeyboardInPage => KeyboardIsIn(pageCard);
    /// In the title strip or on the window's first button, where it lands when the element that had it is gone.
    private bool KeyboardFell => KeyboardIsIn(titleBar)
        || Root.XamlRoot is { } window && FocusManager.GetFocusedElement(window) is var now && (now is null || ReferenceEquals(now, FocusManager.FindFirstFocusableElement(Root)));

    /// As a window over the page closes: the keyboard goes back to what had it, or into the page when that is gone.
    internal void GiveKeyboardBack(FrameworkElement? before)
    {
        if (Model.OpenPresentation is null && before is { IsLoaded: true }) before.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Model.OpenPresentation is null && KeyboardFell) FocusPage();
        });
    }

    /// The first thing in the page, for a keyboard whose place has gone.
    internal void FocusPage()
    {
        if ((projectView.ChosenTab ?? FocusManager.FindFirstFocusableElement(pageCard)) is Control first) first.Focus(FocusState.Programmatic);
    }

    private bool KeyboardIsIn(DependencyObject part) =>
        Root.XamlRoot is { } window && FocusManager.GetFocusedElement(window) is DependencyObject focused && ProjectView.IsIn(focused, part);

    public void RenderNow()
    {
        renderQueued = false;
        // The first start, or the last project is gone: New project is the only page there is.
        if (Model.Projects.Count == 0 && Model.ProjectDraft is null) Model.BeginNewProject();
        Ui.OverlayTint = Settings.Bool(SettingKey.TintedOverlays) ? Backdrop.CurrentTheme().Base : null;
        // With the Project choice the accent is the open project's colour: it follows the project.
        Accent.Apply(Application.Current.Resources, Settings, Model.SpaceProject?.Color);
        SyncShortcuts();
        SyncPath();
        var showsFrame = Settings.Bool(SettingKey.PageFrame)
            && !(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
                 && Settings.Choice(SettingKey.PageFrameInFullScreen, FullScreenFrame.Keep) == FullScreenFrame.Hide);
        var frame = showsFrame ? Settings.Double(SettingKey.PageFrameWidth) : 0;
        var corner = showsFrame ? Settings.Double(SettingKey.PageCornerRadius) : 0;
        pageInset = frame;
        UpdateSidebarLayout();
        // The page: a line on top and at the left and one round corner, running to the window's right
        // and bottom edges. With the frame on it keeps its distance there too, and every corner is round.
        pageCard.CornerRadius = showsFrame ? new CornerRadius(corner) : new CornerRadius(HasSidebar ? 10 : 0, 0, 0, 0);
        pageCard.Margin = new Thickness(0, 0, pageInset, pageInset);
        // The window is the Window colour, opaque; the project theme draws over it and the page is solid on top.
        Root.Background = Ui.WindowBackground;
        pageCard.Background = Ui.PageBackground;
        pageCard.BorderBrush = Ui.Line;
        pageCard.BorderThickness = showsFrame ? new Thickness(1) : new Thickness(HasSidebar ? 1 : 0, 1, 0, 0);
        pageGround.CornerRadius = pageCard.CornerRadius;
        pageGround.Margin = new Thickness(0, TitleHeight, pageInset, pageInset);
        pageGround.Background = pageCard.Background;
        pageGround.BorderBrush = pageCard.BorderBrush;
        pageGround.BorderThickness = pageCard.BorderThickness;

        Backdrop.Render();
        // Also when a key opened the page and nothing the user chose has the keyboard, as after the start.
        var keyboardInPage = KeyboardIsIn(pageCard) || Motion.ByKeys && KeyboardFell;
        var keyboardAt = KeyboardIsIn(inspectorHost) ? beforeInspector : KeyboardIsIn(pageHost) ? FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement : null;
        Sidebar.Render();
        // Settings lie over the page they were opened from, which is not drawn again meanwhile.
        settingsPage.Element.Visibility = Model.ShowsSettings ? Visibility.Visible : Visibility.Collapsed;
        settingsPage.Render();
        archivePage.Element.Visibility = Model.ShowsArchive ? Visibility.Visible : Visibility.Collapsed;
        archivePage.Render();
        projectSettings.Element.Visibility = Model.ShowsProjectSettings ? Visibility.Visible : Visibility.Collapsed;
        projectSettings.Render();
        newProject.Element.Visibility = Model.ShowsNewProject ? Visibility.Visible : Visibility.Collapsed;
        newProject.Render();
        var onSettings = Model.ShowsSettings || Model.ShowsArchive || Model.ShowsProjectSettings || Model.ShowsNewProject;
        if (onSettings)
        {
        }
        else if (Model.Destination.IsHome || Model.SelectedProject is null)
        {
            if (!ReferenceEquals(pageHost.Content, home.Element)) pageHost.Content = home.Element;
            home.Render();
        }
        else if (!Model.ShowsTaskPage)
        {
            if (!ReferenceEquals(pageHost.Content, projectView.Element)) pageHost.Content = projectView.Element;
            projectView.Render();
        }
        // The task's full page, over the Tasks page it was opened from (which is not drawn again meanwhile).
        var onTaskPage = Model.ShowsTaskPage && !onSettings;
        taskPage.Render();
        taskPage.Element.Visibility = onTaskPage ? Visibility.Visible : Visibility.Collapsed;
        pageHost.Visibility = onTaskPage || onSettings ? Visibility.Collapsed : Visibility.Visible;
        var projectId = Model.SelectedProject?.Id;
        var page = Model.ShowsNewProject ? "new-project"
            : Model.ShowsArchive ? "archive"
            : onSettings ? $"settings|{Model.ProjectInSettings?.Id}"
            : Model.Destination.IsHome || projectId is null ? "home"
            : onTaskPage ? $"task|{Model.SelectedTaskId}"
            : $"{projectId}|{Model.ProjectTab}|{Model.ShowsInsights}";
        if (page != shownPage && (onTaskPage || onSettings))
        {
            if (!pageIsUnder) beforeOver = keyboardAt;
            pageIsUnder = true;
            shownProjectId = projectId;
            shownPage = page;
            Motion.Enter(Model.ShowsSettings ? settingsPage.Element : Model.ShowsArchive ? archivePage.Element : Model.ShowsNewProject ? newProject.Element : onSettings ? projectSettings.Element : taskPage.Element);
        }
        else if (page != shownPage)
        {
            // Another project: the page comes 8 px from the side moved to. Another page or tab rises.
            var sideways = projectId != shownProjectId && Sidebar.Pager.Direction != 0;
            shownProjectId = projectId;
            shownPage = page;
            if (sideways) Motion.Nudge(pageHost, x: Sidebar.Pager.Direction * 8);
            else Motion.Enter(pageHost);
            var back = pageIsUnder ? beforeOver : null;
            (pageIsUnder, beforeOver) = (false, null);
            // What had the keyboard went with the page before: it goes to this one, not to the top of the
            // sidebar. Under a task's full page or the settings it is where it was.
            if (keyboardInPage) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (KeyboardIsIn(pageCard) || Model.OpenPresentation is not null) return;
                if (back is { IsLoaded: true } && ProjectView.IsIn(back, pageHost) && back.Focus(FocusState.Programmatic)) return;
                FocusPage();
            });
        }
        // Another view of Tasks by its keys: what had the keyboard went with the view before, or is that view's tab.
        var layout = Model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        if (layout != shownLayout && Motion.ByKeys) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Model.OpenPresentation is null && (KeyboardFell || projectView.KeyboardOnTabs)) FocusPage();
        });
        shownLayout = layout;
        SyncInspector();
        presenter.Sync();
        palette.Sync();
        taskSheet.Sync();
        UpdateProjectScrollSurface(ShiftIsDown());
        if (warmed) return;
        // New task and the search window are made once the first page is on screen, so Ctrl+N and Ctrl+K only have to show them.
        warmed = true;
        CompositionTarget.Rendered += FirstFrame;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                taskSheet.Warm();
                palette.Warm();
            }
            catch (Exception error) { Program.Log($"New task or search not made ahead: {error}"); }
        });
    }

    /// The first page is on screen: how long that took, and Home drawn from the last answer reads the store now.
    private void FirstFrame(object? sender, RenderedEventArgs e)
    {
        CompositionTarget.Rendered -= FirstFrame;
        var took = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        Program.Log($"FIRST {(Model.Destination.IsHome ? "Home" : "page")} drawn {took:0} ms after launch{(Model.IsStarting ? ", from the last answer" : "")}");
        Model.FinishStarting();
    }

    private void SyncInspector()
    {
        var shows = Model.ShowsInspector && Model.SelectedTask is not null;
        if (sidebarOpen != SidebarShown) UpdateSidebarLayout();
        if (shows)
        {
            taskPanel.Render();
            if (!shownInspector)
            {
                // Its size is final before the first frame; then it comes in on the compositor.
                shownInspector = true;
                beforeInspector = Root.XamlRoot is { } window ? FocusManager.GetFocusedElement(window) as FrameworkElement : null;
                inspectorHost.Visibility = Visibility.Visible;
                Motion.PanelIn(inspectorHost, resume: inspectorLeaving);
                inspectorLeaving = false;
            }
            LayoutInspector();
            return;
        }

        if (shownInspector)
        {
            shownInspector = false;
            // Now, not when it has left: a control that goes with the keyboard sends it to the window's first button.
            if (KeyboardIsIn(inspectorHost) && !(beforeInspector is { IsLoaded: true } before && before.Focus(FocusState.Programmatic))) FocusPage();
            beforeInspector = null;
            taskPanel.FlushPending();
            inspectorLeaving = true;
            LayoutInspector();
            Motion.PanelOut(inspectorHost, () =>
            {
                // Opened again meanwhile: the state last asked for wins.
                if (shownInspector || !inspectorLeaving) return;
                inspectorLeaving = false;
                inspectorHost.Visibility = Visibility.Collapsed;
                taskPanel.Render();
            });
            return;
        }

        if (!inspectorLeaving)
        {
            inspectorHost.Visibility = Visibility.Collapsed;
            taskPanel.Render();
        }
    }

    /// The panel's width: what it was last dragged to, 340 to 640, and never wider than the page.
    /// The board is told how much of it is covered, so the open card can scroll out from under.
    private void LayoutInspector()
    {
        var width = Math.Min(Math.Clamp(preferredInspectorWidth, TaskPanel.MinWidth, TaskPanel.MaxWidth), Math.Max(pageGrid.ActualWidth, 0));
        if (pageGrid.ActualWidth > 0) inspectorHost.Width = width;
        var scrim = shownInspector && body.ActualWidth > 0 && body.ActualWidth < 1000;
        inspectorScrim.Background = Ui.Smoke;
        inspectorScrim.Visibility = scrim ? Visibility.Visible : Visibility.Collapsed;
        projectView.Covered(shownInspector ? width : 0);
    }

    /// The sidebar is the 52 px strip when it is hidden (Ctrl+S) and when the window is narrow. It
    /// still peeks in from the left edge. An open task panel lies over the page and takes no room.
    /// While the theme panel is open the sidebar shows, hidden or not: it is what the panel previews in.
    private bool SidebarShown => HasSidebar && (Model.ThemeEditorProjectId is not null
        || Model.IsSidebarVisible && !(body.ActualWidth > 0 && body.ActualWidth < Tavlane.Core.Sidebar.RailBelow));

    /// Without a project there is neither the sidebar nor its strip: New project has the window.
    private bool HasSidebar => Model.Projects.Count > 0;

    private bool SidebarTintOnly => Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window) == ThemeTint.Sidebar;

    private const double RailWidth = Tavlane.Core.Sidebar.RailWidth;
    /// The sidebar lies over the page (it peeked in from the edge), with a ground of its own.
    private bool sidebarOverPage;

    private void UpdateSidebarLayout()
    {
        var open = SidebarShown;
        var width = SidebarWidth;
        if (sidebarOpen == open)
        {
            if (!sidebarLeaving) LayoutSidebar(open ? width : 0, width);
            return;
        }

        sidebarOpen = open;
        if (isPeeking) Sidebar.Element.PointerExited -= EndPeek;
        var wasShowing = isPeeking || sidebarLeaving;
        isPeeking = false;
        var move = ++sidebarMove;
        var keyboardInSidebar = KeyboardIsIn(open ? Sidebar.Rail : Sidebar.Element);
        // The column changes once (OB-47): then the sidebar slides as far as the page glides, so their
        // edges stay together, and it and the strip fade one after the other: never both to be read.
        var by = width - RailWidth;
        if (open)
        {
            sidebarLeaving = false;
            railLeaving = Motion.Moves && !wasShowing;
            SidebarOver(false);
            LayoutSidebar(width, width);
            pageGround.Visibility = Motion.Moves ? Visibility.Visible : Visibility.Collapsed;
            Motion.FadeTo(Sidebar.Rail, 0, 80);
            Motion.FadeTo(Sidebar.Element, 1, 120, from: wasShowing ? null : 0, delay: wasShowing ? 0 : 40);
            SlideSidebar(0, width, from: wasShowing ? null : -by, completed: () =>
            {
                if (move != sidebarMove) return;
                railLeaving = false;
                pageGround.Visibility = Visibility.Collapsed;
                LayoutSidebar(SidebarWidth, SidebarWidth);
            });
        }
        else
        {
            railLeaving = false;
            pageGround.Visibility = Visibility.Collapsed;
            // By a key, or with animations off, it is gone in this very step.
            sidebarLeaving = Motion.Moves;
            if (!sidebarLeaving) SidebarOver(false);
            LayoutSidebar(0, width);
            Motion.FadeTo(Sidebar.Element, 0, 80);
            Motion.FadeTo(Sidebar.Rail, 1, 120, from: 0, delay: 60);
            SlideSidebar(-by, width, completed: () => SidebarGone(move));
        }
        if (keyboardInSidebar) Sidebar.FocusToggle(open);
        Motion.Settle(main, (float)(open ? RailWidth - width : width - RailWidth), milliseconds: 200);
        if (SidebarTintOnly) Backdrop.Render();
    }

    /// The sidebar has slid out: its host goes, and the strip is what is left.
    private void SidebarGone(int move)
    {
        if (move != sidebarMove) return;
        sidebarLeaving = false;
        SidebarOver(false);
        LayoutSidebar(0, SidebarWidth);
        if (!SidebarTintOnly) return;
        Backdrop.Element.Translation = default;
        Backdrop.Render();
    }

    private void SidebarOver(bool page)
    {
        sidebarOverPage = page;
        Sidebar.Over(page);
        RenderPeekGround();
    }

    /// The theme under a sidebar that lies over the page follows the one behind the window.
    internal void RenderPeekGround()
    {
        if (sidebarOverPage) PeekGround.Render();
    }

    /// The sidebar slides to `x` (0 is in place). When only the sidebar is tinted, the theme behind
    /// it moves along and stops behind the strip.
    private void SlideSidebar(double x, double width, double? from = null, Action? completed = null)
    {
        var behind = (float)-(width - RailWidth);
        if (from is { } start && Motion.Moves)
        {
            Sidebar.Element.Translation = new System.Numerics.Vector3((float)start, 0, 0);
            if (SidebarTintOnly) Backdrop.Element.Translation = new System.Numerics.Vector3(behind, 0, 0);
        }
        Motion.Slide(Backdrop.Element, SidebarTintOnly && sidebarLeaving ? behind : 0, 200);
        Motion.Slide(Sidebar.Element, (float)x, 200, completed);
    }

    private void LayoutSidebar(double pinnedWidth, double width)
    {
        var shown = pinnedWidth > 0 || isPeeking || sidebarLeaving;
        sidebarColumn.Width = new GridLength(pinnedWidth > 0 ? pinnedWidth : HasSidebar ? RailWidth : 0);
        Sidebar.Rail.Visibility = pinnedWidth > 0 && !railLeaving || !HasSidebar ? Visibility.Collapsed : Visibility.Visible;
        // What is on its way out takes no more clicks.
        Sidebar.Rail.IsHitTestVisible = !railLeaving;
        Sidebar.Element.IsHitTestVisible = !sidebarLeaving;
        sidebarHost.Width = shown ? width : 0;
        sidebarHost.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        Sidebar.Element.Width = width;
        sidebarGrip.Visibility = sidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        edgePeek.Visibility = HasSidebar && !sidebarOpen && !sidebarLeaving && !isPeeking &&
            Settings.Bool(SettingKey.SidebarAutoHides) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// How wide the sidebar shows, pinned, peeking, or still sliding out: what the sidebar-only theme lies behind.
    internal double SidebarVisibleWidth => sidebarLeaving && !sidebarOverPage ? sidebarHost.Width : sidebarColumn.Width.Value;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.ErrorMessage):
                if (Model.ErrorMessage is { } message)
                {
                    Model.ErrorMessage = null;
                    LastError = message;
                    ShowError(message);
                }
                return;
            case nameof(AppModel.SearchQuery):
                palette.TakeText();
                return;
            case nameof(AppModel.IsSearching):
                // At once, not with the next render: keys typed right after Ctrl+K belong in the field.
                palette.Sync();
                Invalidate();
                return;
            case nameof(AppModel.TaskDraft):
                // At once, not with the next render: keys typed right after Ctrl+N belong in the title.
                taskSheet.Sync();
                Invalidate();
                return;
            case nameof(AppModel.IsSidebarVisible):
                UpdateSidebarLayout();
                return;
            case nameof(AppModel.SelectedTaskId):
                if (Model.ShowsTaskPage)
                {
                    // Another task on the full page (Ctrl+Up, Ctrl+Down, a linked task): the page is written again.
                    Invalidate();
                    return;
                }
                if (!renderQueued && projectView.TryUpdateSelection(Model.SelectedTaskId))
                {
                    SyncInspector();
                    if (Model.SelectedProject is { } current && Model.PinsFor(current.Id).Any(pin => pin.Kind == PinKind.Task))
                        Sidebar.RenderPagesOnly();
                    return;
                }
                Invalidate();
                return;
            case nameof(AppModel.SelectedTask):
            case nameof(AppModel.ShowsInspector):
                return;
            case nameof(AppModel.PreviewTheme):
                Backdrop.Render();
                Sidebar.PreviewTheme();
                return;
            case nameof(AppModel.ProjectDraft):
                var hasDraft = Model.ProjectDraft is not null;
                if (hasDraft == hadDraft)
                {
                    Backdrop.Render();
                    Sidebar.PreviewTheme();
                    newProject.Update();
                    return;
                }
                hadDraft = hasDraft;
                Invalidate();
                return;
            case nameof(AppModel.RenamingTaskId):
            case nameof(AppModel.RenamingProjectId):
                Invalidate();
                return;
            default:
                Invalidate();
                return;
        }
    }

    private void OnSettingChanged(string key)
    {
        if (key == SettingKey.Appearance)
        {
            FadeFromTheme();
            ApplyAppearance();
            return;
        }
        if (key == SettingKey.Animations)
        {
            Motion.Allowed = Settings.Bool(SettingKey.Animations);
            return;
        }
        if (key == SettingKey.ThemeTint && !SidebarTintOnly) Backdrop.Element.Translation = default;
        if (key == SettingKey.Accent)
        {
            Accent.Apply(Application.Current.Resources, Settings, Model.SpaceProject?.Color);
            RebuildForTheme();
            return;
        }
        if (key is SettingKey.LastProjectId or SettingKey.LastBackupAt or SettingKey.LastUpdateCheckAt or SettingKey.WindowBounds
            or SettingKey.SidebarWidth or SettingKey.PanelWidth) return;
        Invalidate();
    }

    /// Light to dark, or back: the old window colour lies over everything and fades away, 120 ms.
    private void FadeFromTheme()
    {
        if (!Motion.Enabled) return;
        var cover = new Border { Background = Ui.Solid(Theme.Window.Color), IsHitTestVisible = false, Width = Root.ActualWidth, Height = Root.ActualHeight };
        Overlay.Children.Add(cover);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            Motion.FadeOut(cover);
            await Task.Delay(140);
            Overlay.Children.Remove(cover);
        });
    }

    private void ApplyAppearance()
    {
        Root.RequestedTheme = Settings.Choice(SettingKey.Appearance, AppAppearance.System) switch
        {
            AppAppearance.Light => ElementTheme.Light,
            AppAppearance.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    private void RebuildForTheme()
    {
        var theme = Root.RequestedTheme;
        Root.RequestedTheme = theme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = theme;
        RenderNow();
        toasts?.Restyle();
    }


    /// Ctrl+S and the strip's button. A window too narrow for the sidebar beside the page shows it over the page, until the pointer leaves it or the next Ctrl+S.
    public void ToggleSidebar()
    {
        if (!Model.IsSidebarVisible || SidebarShown) Model.ToggleSidebar();
        else Peek(!isPeeking);
    }

    private void Peek(bool show)
    {
        if (SidebarShown || isPeeking == show) return;
        var wasShowing = isPeeking || sidebarLeaving;
        isPeeking = show;
        var move = ++sidebarMove;
        var width = SidebarWidth;
        if (show)
        {
            Sidebar.Element.PointerExited += EndPeek;
            sidebarLeaving = false;
            SidebarOver(true);
            LayoutSidebar(0, width);
            Motion.FadeTo(Sidebar.Element, 1, wasShowing ? 80 : 1);
            if (!wasShowing && Motion.Enabled) Sidebar.Element.Translation = new System.Numerics.Vector3((float)-width, 0, 0);
            Motion.Slide(Sidebar.Element, 0, 200);
        }
        else
        {
            sidebarLeaving = true;
            LayoutSidebar(0, width);
            Motion.Slide(Sidebar.Element, (float)-width, 200, () => SidebarGone(move));
        }
    }

    private void EndPeek(object sender, PointerRoutedEventArgs e)
    {
        Sidebar.Element.PointerExited -= EndPeek;
        Peek(false);
    }


    public string? LastError { get; set; }

    public void ShowError(string message) => presenter.ShowError(message);

    public void OpenSettings()
    {
        if (Model.ShowsSettings) return;
        FlushText();
        Model.OpenSettings();
    }

    public void OpenArchive(ArchiveFilter filter = ArchiveFilter.Everything)
    {
        FlushText();
        Model.OpenArchive(filter);
    }

    /// Shows the window, in front. A test run that said where its main window goes
    /// (APP_WINDOW) only shows it, and doesn't activate it: the run
    /// takes neither the front nor the keyboard from what the person at the PC is working in.
    public void BringUp() => AppWindow.Show(Launch.Window is null);

    public void OpenSettings(SettingsTab tab, string? settingId = null)
    {
        OpenSettings();
        // Drawn now, so the row is there to show.
        RenderNow();
        settingsPage.Reveal(tab, settingId);
    }

    public void ShowAbout() => OpenSettings(SettingsTab.About);

    private static readonly HttpClient UpdateHttp = new();
    private bool isCheckingForUpdates;

    /// Looks for a newer release and offers it on the card in the sidebar. Quiet (the launch and hourly checks) says
    /// nothing unless there is one; a check from Help also says "up to date" or why it failed.
    public async Task CheckForUpdates(bool quiet)
    {
        if (ProjectStore.IsStoreVersion)
        {
            // The Microsoft Store updates this version: its page of updates is where to look.
            if (!quiet) _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-windows-store://downloadsandupdates"));
            return;
        }
        if (isCheckingForUpdates) return;
        isCheckingForUpdates = true;
        try
        {
            var current = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);
            // Whatever comes of it, the next look by itself is an hour away: a failed one is tried again then.
            updates.Wait();
            AppUpdate? update;
            try
            {
                update = await Updater.Check(current, UpdateHttp, Launch.IsTest ? Environment.GetEnvironmentVariable("APP_UPDATE_FEED") : null);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
            {
                if (!quiet) Model.Toasts.Show(new Toast { Id = "update-check-failed", Look = ToastLook.Error, Title = "Could not check for updates.", Details = error.Message, Stays = TimeSpan.Zero });
                return;
            }
            Updater.MarkChecked(Settings);
            if (update is null)
            {
                if (!quiet) Model.Toasts.Show(new Toast { Id = "update-current", Title = $"Tavlane is up to date ({current.ToString(3)})" });
                return;
            }
            if (updates.Shows(asked: !quiet)) OfferUpdate(update, current);
        }
        finally
        {
            isCheckingForUpdates = false;
        }
    }

    private bool warnedUnsaved;

    /// What the update card over the sidebar's bottom icons says; null when there is nothing to say.
    internal UpdateNews? Update { get; private set; }

    private void Say(UpdateNews? news)
    {
        Update = news;
        Sidebar.ShowUpdate();
    }

    private void OfferUpdate(AppUpdate update, Version current)
    {
        // Downloading or ready already: a check in between changes nothing.
        if (Update is { IsUnderWay: true }) return;
        var canInstall = Updater.CanWrite(AppContext.BaseDirectory);
        Say(new UpdateNews($"Version {update.Version.ToString(3)} is available",
            canInstall ? $"You have {current.ToString(3)}." : $"You have {current.ToString(3)}. Tavlane can't write to its own folder: download it and replace the app.",
            canInstall ? "Download" : "Open page", "update-install",
            () =>
            {
                if (canInstall) _ = DownloadUpdate(update, current);
                else
                {
                    _ = Launcher.LaunchUriAsync(new Uri(update.PageUrl));
                    UpdateLater();
                }
            }));
    }

    /// Later: the card is gone for an hour, counted from now.
    internal void UpdateLater()
    {
        updates.Wait();
        Say(null);
    }

    /// Nothing more until the app is opened the next time.
    internal void HideUpdates()
    {
        updates.HideUntilRestart();
        Say(null);
    }

    /// Saves text typed in the task panel or on the task's page that still waits for its pause.
    public void FlushText()
    {
        taskPanel.FlushPending();
        taskPage.FlushPending();
        projectView.SavePrototypeTweaks();
        projectView.SaveDescription();
        projectSettings.Flush();
        if (Model.ThemeEditorProjectId is { } themed) Model.SaveTheme(themed);
    }

    /// The download is a thin line on the card; when it is there the card offers to restart, whenever
    /// the person is ready. A failure stays on the card with Try again.
    private async Task DownloadUpdate(AppUpdate update, Version current)
    {
        using var cancel = new CancellationTokenSource();
        var version = update.Version.ToString(3);
        Say(new UpdateNews($"Downloading {version}", "", "Cancel", "update-cancel", cancel.Cancel, Progress: 0));
        var folder = Path.Combine(Path.GetTempPath(), "Tavlane-update");
        try
        {
            var unpacked = await Task.Run(async () =>
            {
                // What the last update left behind.
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                var zip = await Updater.Download(update, folder, UpdateHttp, new Progress<double>(value =>
                    DispatcherQueue.TryEnqueue(() => Sidebar.ShowUpdateProgress(value))), cancel.Token);
                return Updater.Unpack(zip);
            });
            if (cancel.IsCancellationRequested) throw new OperationCanceledException();
            Say(new UpdateNews($"Version {version} is ready", "Restart when you are ready.", "Restart", "update-restart", () => InstallUpdate(unpacked, update, current), IsReady: true));
        }
        catch (OperationCanceledException)
        {
            // Cancel: back to the offer.
            Say(null);
            OfferUpdate(update, current);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            UpdateFailed(error, update, current);
        }
    }

    private void UpdateFailed(Exception error, AppUpdate update, Version current) =>
        Say(new UpdateNews("Could not update", $"{error.Message} Your version still works.", "Try again", "update-retry", () => _ = DownloadUpdate(update, current)));

    private void InstallUpdate(string unpacked, AppUpdate update, Version current)
    {
        // Text still being typed is saved before anything else.
        FlushText();
        if (Model.Conflicts.Count > 0 || Model.Toasts.Current?.Id == AppModel.SaveFailed) return;
        try
        {
            Updater.StartInstall(unpacked, AppContext.BaseDirectory);
            Close();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            UpdateFailed(error, update, current);
        }
    }

    public void ShowAgentGuide() => OpenSettings(SettingsTab.Agents);

    public void ReloadPrototype() => projectView.ReloadPrototype();
    public void TogglePrototypeSide() => projectView.TogglePrototypeSide();

    /// Ctrl+6: Design with the Add prototype window over it.
    public void AddPrototype()
    {
        Model.ProjectTab = ProjectTab.Canvas;
        // Once the page it goes on is drawn.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = projectView.AddPrototypeWindow());
    }

    /// Ctrl+Page Up and Ctrl+Page Down: the design page before or after the open one.
    public void StepDesignPage(int by) => projectView.StepPage(by);

    public void ShowFilters() => projectView.ShowFilters();

    public void CopyId(TaskItem task)
    {
        var id = Model.Identifier(task);
        Copy(id, "Id copied");
    }

    /// Add link: the list opens in the panel, or on the task's full page where a page has no panel.
    public void AddLink(TaskItem task)
    {
        if (Model.SelectedTaskId != task.Id) Model.SelectedTaskId = task.Id;
        if (!Model.ShowsTaskPage && !Model.ShowsInspector) Model.OpenTaskPage(task);
        // After the render that shows the task.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Model.ShowsTaskPage) taskPage.AddLink();
            else taskPanel.AddLink();
        });
    }

    internal void PutOnClipboard(string text)
    {
        Ui.PutOnClipboard(text);
    }

    /// Copies a text, and says so in a message.
    internal void Copy(string text, string says, string then = "")
    {
        PutOnClipboard(text);
        Model.Toasts.Show(new Toast { Id = "copied", Title = says, Text = then });
    }

    public Task<string?> ClearPrototypeData() => projectView.ClearPrototypeData();

    /// Ctrl+Z outside a text: a step on the design page, else the way back the message on screen offers.
    public void Undo()
    {
        if (projectView.CanvasUndo()) return;
        if (Model.Toasts.Current?.Buttons.FirstOrDefault(button => button.Title == "Undo") is { } back)
        {
            Model.Toasts.Dismiss(Model.Toasts.Current.Id);
            back.Run();
        }
        else Model.Toasts.Show(new Toast { Id = "nothing-to-undo", Title = "Nothing to undo" });
    }

    public void Redo()
    {
        if (!projectView.CanvasRedo()) Model.Toasts.Show(new Toast { Id = "nothing-to-undo", Title = "Nothing to redo" });
    }

    public void ShowShortcuts()
    {
        var groups = new List<(StackPanel Group, int Length)>();
        foreach (var (heading, items) in Commands.Menus(this))
        {
            var rows = new List<(string Label, string Keys)>();
            var addedGoTo = false;
            foreach (var command in items.OfType<AppCommand>().Where(c => c.HasShortcut))
            {
                if (command.Id.StartsWith("go-", StringComparison.Ordinal))
                {
                    if (!addedGoTo)
                    {
                        addedGoTo = true;
                        rows.Add(("Go to project 1 to 9", "Alt 1 to Alt 9"));
                    }
                    continue;
                }
                rows.Add((command.Title.TrimEnd('…'), command.AllShortcutsText));
            }
            if (rows.Count == 0) continue;

            var group = Ui.Column(0, Ui.BodyStrong(heading).Margin(0, 0, 0, 2));
            foreach (var (label, keys) in rows)
            {
                group.Children.Add(new Border
                {
                    BorderBrush = Ui.Line,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 6, 0, 6),
                    Child = Ui.Columns("*,auto", Ui.Text(label, 13), Ui.KeyCap(keys)),
                });
            }
            groups.Add((group, rows.Count + 2));
        }
        // Two columns of about the same length, or one in a narrow window.
        var wide = Root.ActualWidth >= 640;
        var (left, right, filled) = (Ui.Column(18), Ui.Column(18), 0);
        foreach (var (group, length) in groups)
        {
            (!wide || filled * 2 < groups.Sum(one => one.Length) ? left : right).Children.Add(group);
            filled += length;
        }

        var dialog = Dialogs.Popover("Keyboard shortcuts", "shortcuts-dialog", 660);
        var done = Ui.Button("Done", dialog.Hide, kind: ButtonKind.Primary).Id("shortcuts-done");
        done.Loaded += (_, _) => done.Focus(FocusState.Programmatic);
        dialog.Content = Ui.Column(16,
            new ScrollViewer { Content = (wide ? (FrameworkElement)Ui.Columns("*,32,*", left, new Border(), right) : left).Margin(0, 6, 14, 0), MaxHeight = Math.Clamp(Root.ActualHeight - 150, 120, 460), Margin = new Thickness(0, 0, -14, 0) },
            Ui.Columns("*,auto", Ui.Small("You can also type the name of any command in search.", Ui.TextSecondary).Align(vertical: VerticalAlignment.Center), done));
        _ = ShowDialog(dialog);
    }

    public Task<bool> Confirm(string title, string message, string confirm, bool destructive = true) =>
        presenter.Confirm(title, message, confirm, destructive);

    public Task<ContentDialogResult> ShowDialog(ContentDialog dialog) => presenter.ShowDialog(dialog);

    public nint Handle => Win32Interop.GetWindowFromWindowId(AppWindow.Id);

    /// What the display the window is on draws everything at: 1.25 where Windows is set to 125%.
    private double DisplayScale => GetDpiForWindow(Handle) / 96.0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SetFocus(nint window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetFocus();

    /// The host fills the window, at the display's scale times the text size.
    private void LayoutHost()
    {
        var bridge = host.SiteBridge;
        var size = AppWindow.ClientSize;
        if (closed || size.Width <= 1 || size.Height <= 1) return;
        // Windows draws the window's upper edge in the first line, except where the window fills the screen.
        var top = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored } ? 1 : 0;
        var scale = (float)(DisplayScale * TextSize);
        if (bridge.OverrideScale != scale)
        {
            bridge.OverrideScale = scale;
            // The content is measured for the new scale only as its size changes.
            bridge.MoveAndResize(new RectInt32(0, top, size.Width - 1, size.Height - top));
        }
        bridge.MoveAndResize(new RectInt32(0, top, size.Width, size.Height - top));
    }

    /// A tooltip opens in a window of its own. Windows makes that as large as the text size asks for, but draws
    /// what is in it at the display's scale. So the drawing is made larger, inside the tooltip: a scale on the
    /// tooltip itself counts twice.
    private void ScaleTips()
    {
        if (Root.XamlRoot is not { } root) return;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (popup.IsConstrainedToRootBounds || popup.Child is not ToolTip tip || VisualTreeHelper.GetChildrenCount(tip) == 0) continue;
            var visual = ElementCompositionPreview.GetElementVisual((UIElement)VisualTreeHelper.GetChild(tip, 0));
            if (visual.Scale.X != (float)TextSize) visual.Scale = new System.Numerics.Vector3((float)TextSize, (float)TextSize, 1);
        }
    }

    public void StepTextSize(int by) => SetTextSize(Core.TextSize.Next(TextSize, by));

    /// Kept for the next start, and said for a moment, with the way back to 100%.
    public void SetTextSize(double size)
    {
        if (size != TextSize)
        {
            TextSize = size;
            LayoutHost();
            Settings.Set(SettingKey.TextSize, size);
        }
        Model.Toasts.Show(new Toast
        {
            Id = "text-size", Title = $"Text size {Core.TextSize.Title(size)}", Stays = TimeSpan.FromSeconds(2.5),
            Buttons = size == 1 ? [] : [new ToastButton("Back to 100%", "text-size-reset", () => SetTextSize(1))],
        });
    }

    private void KeepMinimumSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        var scale = DisplayScale;
        var size = AppWindow.Size;
        var width = Math.Max(size.Width, (int)(800 * scale));
        var height = Math.Max(size.Height, (int)(560 * scale));
        if (width != size.Width || height != size.Height) AppWindow.Resize(new SizeInt32(width, height));
    }

    private DispatcherTimer? boundsTimer;

    private void SaveBoundsSoon()
    {
        boundsTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        boundsTimer.Stop();
        boundsTimer.Tick -= OnBoundsTimer;
        boundsTimer.Tick += OnBoundsTimer;
        boundsTimer.Start();
    }

    private void OnBoundsTimer(object? sender, object e)
    {
        boundsTimer?.Stop();
        SaveBounds();
    }

    private void SaveBounds()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        Settings.Set(SettingKey.WindowBounds, string.Create(CultureInfo.InvariantCulture, $"{position.X},{position.Y},{size.Width},{size.Height},{(maximized ? 1 : 0)}"));
    }

    private void RestoreBounds()
    {
        // A test run that says where its window goes (APP_WINDOW): there, as given. Asked for twice,
        // because a move onto a display with another scale resizes the window by that scale; the
        // second time it is on that display already and takes the size as it is given.
        if (Launch.Window is { } asked)
        {
            AppWindow.MoveAndResize(asked);
            AppWindow.MoveAndResize(asked);
            return;
        }
        var parts = Settings.String(SettingKey.WindowBounds).Split(',');
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        if (parts.Length >= 4 && parts.Take(4).All(part => int.TryParse(part, out _)))
        {
            var values = parts.Take(4).Select(int.Parse).ToArray();
            var width = Math.Clamp(values[2], 800, Math.Max(800, display.Width));
            var height = Math.Clamp(values[3], 560, Math.Max(560, display.Height));
            var x = Math.Clamp(values[0], display.X - width + 100, display.X + display.Width - 100);
            var y = Math.Clamp(values[1], display.Y, display.Y + display.Height - 100);
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            if (parts.Length >= 5 && parts[4] == "1" && AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.Maximize();
        }
        else
        {
            var scale = (double)display.Height / 1000;
            var width = Math.Min(display.Width - 80, (int)(1320 * Math.Max(1, scale)));
            var height = Math.Min(display.Height - 80, (int)(840 * Math.Max(1, scale)));
            AppWindow.MoveAndResize(new RectInt32(display.X + (display.Width - width) / 2, display.Y + (display.Height - height) / 2, width, height));
        }
    }
}

public sealed class ResizeGrip : Grid
{
    public event Action<double>? Resized;
    public event Action? Finished;
    public Func<double> CurrentWidth { get; set; } = () => 0;
    private double startX;
    private double startWidth;
    private uint? pointerId;

    public ResizeGrip(bool onLeftEdge = false)
    {
        Width = 8;
        Background = new SolidColorBrush(Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        this.Id(onLeftEdge ? "panel-resize" : "sidebar-resize", onLeftEdge ? "Resize task panel" : null);
        if (onLeftEdge)
        {
            var marker = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center };
            Children.Add(marker);
            PointerEntered += (_, _) => marker.Background = Ui.TextTertiary;
            PointerExited += (_, _) => marker.Background = null;
        }
        PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(null);
            if (pointerId is not null || !point.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
            pointerId = e.Pointer.PointerId;
            startX = point.Position.X;
            startWidth = CurrentWidth();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (pointerId != e.Pointer.PointerId) return;
            var delta = e.GetCurrentPoint(null).Position.X - startX;
            Resized?.Invoke(startWidth + (onLeftEdge ? -delta : delta));
        };
        PointerReleased += (_, e) =>
        {
            if (pointerId == e.Pointer.PointerId) ReleasePointerCapture(e.Pointer);
        };
        PointerCaptureLost += (_, e) =>
        {
            if (pointerId != e.Pointer.PointerId) return;
            pointerId = null;
            Finished?.Invoke();
        };
    }
}
