import SwiftUI

/// Settings › Agents: whether the command is there and who used it last, then each tool with its set-up to copy.
struct AgentsSettings: View {
    let model: AppModel?
    @ViewState private var isInstalled = AgentCommand.isInstalled
    @ViewState private var problem: String?
    @ViewState private var copied: String?

    private struct LastAgent: Decodable {
        let actor: String
        let at: Int64
    }

    private var state: String {
        let says = isInstalled ? "The tavlane command is installed." : "The tavlane command is not installed. The set-ups below work without it."
        let last: LastAgent? = model.flatMap { try? $0.store.call("last_agent") }
        return says + (last.map { " \($0.actor) last used it \(TaskHistory.ago($0.at))." } ?? " No agent has used it so far.")
    }

    var body: some View {
        Form {
            Section {
                LabeledContent {
                    if isInstalled, AgentCommand.isLink { Button("Remove") { change(AgentCommand.remove) } }
                    Button(isInstalled ? "Install Again" : "Install") { change(AgentCommand.install) }
                } label: {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(SettingEntry.agentCommand.title)
                        Text(ProjectOverview.shortPath(AgentCommand.path)).font(Typo.code).foregroundStyle(.secondary).textSelection(.enabled)
                        if let problem { Text(problem).font(.caption).foregroundStyle(Tone.late) }
                    }
                }
                .settingAnchor(.agentCommand)
            } footer: {
                SettingNote("\(state) A terminal finds it when ~/.local/bin is on its PATH.")
            }
            Section(SettingEntry.connectSection) {
                ForEach(AgentTool.all) { tool in
                    ToolRow(tool: tool, store: model?.storePath ?? "", isCopied: copied == tool.id) { copy(tool.setUp(command: AgentCommand.path), tool.id) }
                        .settingAnchor(id: SettingEntry.toolID(tool.id))
                }
                LabeledContent {
                    Button(copied == "guide" ? "Copied" : "Copy") { copyGuide() }
                } label: { SettingLabel(.agentGuide) }
                    .settingAnchor(.agentGuide)
                SettingLabel(.agentAccess).settingAnchor(.agentAccess)
            }
        }
        .formStyle(.grouped)
    }

    private func change(_ work: () throws -> Void) {
        do {
            try work()
            problem = nil
        } catch {
            problem = error.localizedDescription
        }
        isInstalled = AgentCommand.isInstalled
    }

    private func copy(_ text: String, _ id: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        copied = id
        Task {
            try? await Task.sleep(for: .seconds(2.4))
            if copied == id { copied = nil }
        }
    }

    private func copyGuide() {
        let store = model?.storePath ?? ""
        Task {
            switch await Task.detached(operation: { Result { try AgentCommand.guide(store: store) } }).value {
            case .success(let text): copy(text, "guide")
            case .failure(let error): problem = error.localizedDescription
            }
        }
    }
}

private struct ToolRow: View {
    let tool: AgentTool
    let store: String
    let isCopied: Bool
    let copy: () -> Void
    @ViewState private var isSetUp = false
    @ViewState private var isTesting = false
    @ViewState private var answer: (text: String, isGood: Bool)?

    var body: some View {
        LabeledContent {
            Button("Test", action: test).disabled(isTesting)
            Button(isCopied ? "Copied" : "Copy Set-up", action: copy)
        } label: {
            HStack(spacing: 10) {
                Text(tool.name.prefix(1)).font(Typo.textStrong).frame(width: 26, height: 26).surface(Tone.sunk, edge: Tone.line, corner: 6)
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(tool.name)
                    if let answer {
                        Label(answer.text, systemImage: answer.isGood ? "checkmark" : "exclamationmark.triangle").foregroundStyle(answer.isGood ? Tone.done : Tone.late)
                    } else if isSetUp {
                        Label("Set up", systemImage: "checkmark").foregroundStyle(Tone.done)
                    } else {
                        Text(tool.help).foregroundStyle(.secondary)
                    }
                }
                .font(.caption)
            }
        }
        .task { isSetUp = await Task.detached { [tool] in tool.isSetUp() }.value }
    }

    /// Runs the command as the tool would, then looks in the tool's own settings.
    private func test() {
        isTesting = true
        Task {
            let ran = await Task.detached { [store] in Result { try AgentCommand.test(store: store) } }.value
            isSetUp = await Task.detached { [tool] in tool.isSetUp() }.value
            isTesting = false
            switch ran {
            case .failure(let error): answer = (error.localizedDescription, false)
            case .success(let count) where isSetUp: answer = ("Works: \(counted(count, "project")), and \(tool.name) has the server.", true)
            case .success(let count): answer = ("The command works (\(counted(count, "project"))). \(tool.name) doesn't have the server yet.", false)
            }
        }
    }
}
