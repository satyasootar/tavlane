using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// Give your AI access: the card on a new project's Overview (OB-69) until it is closed. When an
/// agent first changes something in the project it says so and closes by itself after 4 seconds.
/// </summary>
public sealed partial class ProjectView
{
    private readonly Grid accessBox = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer accessCloses = new() { Interval = TimeSpan.FromSeconds(4) };
    private string accessShown = "";

    private void FillAccess(Project project)
    {
        if (shell.Settings.String(SettingKey.AccessCard) != project.Id)
        {
            accessBox.Visibility = Visibility.Collapsed;
            accessShown = "";
            return;
        }
        var agent = Model.ConnectedAgent(project.Id);
        var installed = CommandPath.IsInstalled();
        var inWsl = Model.RepositoryOf(project.Id) is { } folder && folder.Replace('/', '\\').StartsWith(@"\\wsl", StringComparison.OrdinalIgnoreCase);
        var stamp = $"{project.Id}|{agent}|{installed}|{inWsl}|{Look}";
        if (stamp == accessShown) return;
        accessShown = stamp;
        accessBox.Visibility = Visibility.Visible;
        Rebuild(accessBox, () =>
        {
            FrameworkElement says;
            if (agent is not null)
            {
                var text = Ui.BodyStrong($"{agent} is connected").Id("overview-access-connected");
                AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
                says = Ui.Row(8, Ui.Icon(LineIcon.Check, 16, Ui.Done), text);
                accessCloses.Stop();
                accessCloses.Start();
            }
            else
            {
                var command = Ui.Columns("auto,*,auto",
                    Ui.Icon(installed ? LineIcon.Check : LineIcon.Warning, 16, installed ? Ui.Done : Ui.Today),
                    Ui.Text(installed ? "The tavlane command is installed. New terminals can use it." : "The tavlane command is not installed yet.", 13, null, Ui.TextSecondary, wrap: true)
                        .Id("overview-access-command"),
                    installed ? null : Ui.Button("Install", InstallCommand, kind: ButtonKind.Second).Id("overview-access-install", "Install the tavlane command"));
                command.ColumnSpacing = 8;
                var tools = new FlowPanel { Spacing = 6 };
                void Tool(string name, string id, Func<string, string> build) => tools.Children.Add(
                    SettingsPage.Copy(name, $"overview-access-{id}", $"Copy the set-up for {name}", () => build(CommandPath.Executable)));
                Tool("Claude Code", "claude", McpCommand.Windows);
                if (inWsl) Tool("Claude Code in WSL", "wsl", _ => McpCommand.Wsl(CommandPath.ForWsl));
                Tool("Codex", "codex", McpCommand.Codex);
                Tool("Gemini", "gemini", McpCommand.Gemini);
                Tool("Cursor and others", "json", McpCommand.Json);
                Tool("VS Code", "vscode", McpCommand.VsCode);
                Tool("Copilot CLI", "copilot", McpCommand.Copilot);
                says = Ui.Column(12, Ui.BodyStrong("Give your AI access"), command,
                    Ui.Column(6, Ui.Text("Copy the set-up for your tool, and run it once in a terminal. Cursor, VS Code and others take it in their mcp.json.", 12, null, Ui.TextSecondary, wrap: true), tools));
            }
            var close = Ui.IconButton(LineIcon.Close, "Close", CloseAccess).Id("overview-access-close", "Close Give your AI access");
            close.VerticalAlignment = VerticalAlignment.Top;
            var card = Ui.Card(Ui.Columns("*,auto", says, close), 16, 8).Id("overview-access", "Give your AI access");
            card.MaxWidth = TextWidth;
            card.HorizontalAlignment = HorizontalAlignment.Left;
            accessBox.Children.Add(card);
        });
    }

    private void InstallCommand()
    {
        if (!CommandPath.Install()) shell.ShowError("Your PATH could not be changed.");
        shell.Invalidate();
    }

    private void CloseAccess()
    {
        accessCloses.Stop();
        shell.Settings.Set(SettingKey.AccessCard, "");
        shell.Invalidate();
    }
}
