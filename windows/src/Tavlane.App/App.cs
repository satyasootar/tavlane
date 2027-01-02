using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using Tavlane.Core;

namespace Tavlane.App;

public sealed class App : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider provider = new();
    private MainWindow? window;

    public App()
    {
        // The app's window is none of XAML's (`MainWindow`): it ends the app itself.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            Program.Log($"unhandled: {e.Exception}");
            if (window is not null)
            {
                e.Handled = true;
                window.ShowError(e.Exception.Message);
            }
        };
    }

    public IXamlType GetXamlType(Type type) => provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => provider.GetXmlnsDefinitions();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Theme.Install(Resources);
        var launch = Program.Launch;
        var settings = launch.LoadSettings();
        Accent.Apply(Resources, settings);
        if (Open(launch, settings) is { } problem) ShowFailed(launch, settings, problem);
    }

    /// Opens the store and the window over it; what went wrong when the store can't be opened.
    private string? Open(Launch launch, AppSettings settings)
    {
        ProjectStore store;
        // The data of the other version could not be copied at the start: once more, or an empty store would be made.
        if (launch.Problem is not null && ProjectStore.ReadyDefault().Problem is { } still) return still;
        try
        {
            store = ProjectStore.Open(launch.StorePath);
            if (launch.Seed) SeedData.FillIfEmpty(store);
        }
        catch (Exception error) when (error is CoreException or DllNotFoundException or InvalidOperationException)
        {
            Program.Log($"store failed: {error}");
            return error.Message;
        }
        var model = new AppModel(store, launch.StorePath, settings);
        window = new MainWindow(model, launch);
        window.BringUp();
        var (at, size) = (window.AppWindow.Position, window.AppWindow.Size);
        Program.Log($"window shown at {at.X},{at.Y} {size.Width}x{size.Height}{(launch.Window is null ? "" : ", not activated")}");
        return null;
    }

    /// The store can't be opened: a window with the path and the ways out. Nothing here deletes anything.
    private void ShowFailed(Launch launch, AppSettings settings, string problem)
    {
        // As the app would look, with room for the window's buttons and nothing else.
        Ui.IsDark = settings.Choice(SettingKey.Appearance, AppAppearance.System) switch
        {
            AppAppearance.Light => false,
            AppAppearance.Dark => true,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
        };
        var failed = new Window { Title = "Tavlane", ExtendsContentIntoTitleBar = true };
        AppIcon.Apply(failed.AppWindow);
        MainWindow.ColorButtons(failed.AppWindow.TitleBar);
        var page = new Grid { Background = Ui.PageBackground, RequestedTheme = Ui.IsDark ? ElementTheme.Dark : ElementTheme.Light };
        var folder = Path.GetDirectoryName(Path.GetFullPath(launch.StorePath)) ?? ".";
        var said = Ui.Text(problem, 12, null, Ui.TextSecondary, wrap: true).Id("store-problem");
        said.IsTextSelectionEnabled = true;

        void Try()
        {
            if (Open(launch, settings) is { } again) said.Text = again;
            else failed.Close();
        }

        var restore = new DropDownButton { Content = "Restore a backup", Height = 28, Padding = new Thickness(10, 0, 8, 0) }.Id("store-restore");
        var backups = Backups.Files(launch.StorePath);
        // Without a backup there is nothing to restore, and so no button.
        restore.Visibility = backups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        restore.Flyout = Ui.LazyMenu(() => Ui.Menu(backups.Select(file => (MenuFlyoutItemBase)Ui.Item(Backups.Title(file), () =>
        {
            try
            {
                Backups.Restore(launch.StorePath, file);
                Try();
            }
            catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException) { said.Text = error.Message; }
        })).ToArray()));
        var column = States.Empty(LineIcon.Warning, "Your data could not be opened", "Nothing was changed. If it is on a drive that is not connected, connect it and try again.",
            Ui.Button("Try again", Try, kind: ButtonKind.Primary).Id("store-again"),
            Ui.Button("Open the folder", () => Explorer.Open(folder)).Id("store-folder"),
            restore);
        var path = Ui.Text(launch.StorePath, 12, null, Ui.TextSecondary, wrap: true).Id("store-path");
        path.FontFamily = said.FontFamily = Ui.Mono;
        path.IsTextSelectionEnabled = true;
        var help = Ui.Small(backups.Count > 0 ? "Restoring a backup starts a new data file. The one that can't be opened is kept beside it." : "There is no backup beside it.");
        help.TextWrapping = TextWrapping.Wrap;
        help.TextAlignment = TextAlignment.Center;
        var whole = Ui.Column(16, column, new Border { Child = Ui.Column(8, path, said), Background = Ui.Sunk, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10) }, help);
        whole.Width = 440;
        page.Children.Add(whole.Center());
        failed.Content = page;
        Cursors.Watch(page);
        failed.Closed += (_, _) => { if (window is null) Exit(); };
        failed.Activate();
    }
}
