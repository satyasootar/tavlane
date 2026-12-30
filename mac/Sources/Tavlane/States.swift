import AppKit
import SwiftUI
import TavlaneCore

/// Nothing here yet: a tile with an icon, one line, a line or two of help, and what to do about it. Reads are local
/// and quick, so there are no grey bars for waiting.
struct EmptyState<Actions: View>: View {
    let symbol: String
    let line: String
    let help: String
    @ViewBuilder let actions: Actions

    var body: some View {
        VStack(spacing: 6) {
            Image(systemName: symbol).font(.system(size: 19)).foregroundStyle(Tone.text2).accessibilityHidden(true)
                .frame(width: 44, height: 44).surface(Tone.hover, corner: 10).padding(.bottom, 6)
            Text(line).font(Typo.strong)
            Text(help).foregroundStyle(Tone.text2)
            HStack(spacing: 8) { actions }.padding(.top, 10)
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .multilineTextAlignment(.center)
        .fixedSize(horizontal: false, vertical: true)
        .frame(maxWidth: 360)
        .frame(maxWidth: .infinity)
    }
}

/// A project without tasks, over the empty view.
struct NoTasks: View {
    let model: AppModel
    let project: Project

    var body: some View {
        EmptyState(symbol: "checklist", line: "No tasks yet", help: "Write the first one yourself, or ask your AI to plan the project and add them.") {
            Button("New task", systemImage: "plus") { model.beginNewTask() }.control(.primary)
            Button("Copy prompt for AI", systemImage: "doc.on.doc") {
                let folder = (try? model.store.projectRepository(projectId: project.id)) ?? nil
                model.copy(Self.planRequest(project, folder: folder), says: "Prompt copied. Paste it into any AI.")
            }
            .control()
        }
    }

    /// `ProjectOverview.PlanRequest` of the Windows app.
    static func planRequest(_ project: Project, folder: String?) -> String {
        let look = folder.map { "Then look at the repository: \($0)" } ?? "Ask me about the project where you can't tell."
        return """
            Plan the project "\(project.name)" (\(project.key)) in Tavlane and add its tasks.
            Read the project first: tavlane handoff \(project.key)
            \(look)
            Show me the plan as a short list and wait for my yes. Then add each task: tavlane add \(project.key) "<title>" --notes "<what to do, and when it is done>" --status todo
            Keep a task small enough to finish in one sitting, and put the first ones to do at the top.
            """
    }
}

/// The one question before something that can't be undone. Cancel has the keyboard.
struct Question: Identifiable {
    let id = UUID()
    let title: String
    let text: String
    let button: String
    /// A milder way, offered at the left.
    var instead: (title: String, run: () -> Void)?
    let run: () -> Void
}

struct QuestionSheet: View {
    let question: Question
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(question.title).font(Typo.strong)
            Text(question.text).foregroundStyle(Tone.text2).fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 8) {
                if let instead = question.instead {
                    Button(instead.title) {
                        dismiss()
                        instead.run()
                    }
                    .control(.quiet)
                }
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.defaultAction).control()
                Button(question.button) {
                    dismiss()
                    question.run()
                }
                .control(.danger)
            }
            .padding(.top, 10)
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .padding(20)
        .frame(width: 380)
        .background(Tone.raised)
        .onExitCommand { dismiss() }
    }
}

/// The window in place of the app's when the store can't be opened: where the data is, what went wrong, and the
/// ways out. Nothing here deletes anything.
struct FailedPage: View {
    let path: String
    let retry: () -> Void
    @ViewState private var says: String
    @ViewState private var backups: [URL]

    init(path: String, message: String, retry: @escaping () -> Void) {
        self.path = path
        self.retry = retry
        _says = State(initialValue: message)
        _backups = State(initialValue: Backups.files(for: path))
    }

    var body: some View {
        VStack(spacing: 10) {
            EmptyState(
                symbol: "exclamationmark.triangle", line: "Your data could not be opened",
                help: "Nothing was changed. If it is on a drive that is not connected, connect it and try again."
            ) {
                Button("Try again", action: retry).control(.primary)
                Button("Open the folder") { NSWorkspace.shared.open(URL(filePath: path).deletingLastPathComponent()) }.control()
                if !backups.isEmpty {
                    Menu("Restore a backup") {
                        ForEach(backups, id: \.self) { file in Button(file.deletingPathExtension().lastPathComponent) { restore(file) } }
                    }
                    .menuControl(.second)
                }
            }
            Text(path).font(Typo.code).foregroundStyle(Tone.text2).textSelection(.enabled).padding(.top, 12)
            Text(says).foregroundStyle(Tone.text2).textSelection(.enabled)
            Text(backups.isEmpty ? "There is no backup beside it." : "Restoring a backup starts a new data file. The one that can't be opened is kept beside it.")
                .foregroundStyle(Tone.text3)
        }
        .font(Typo.small)
        .multilineTextAlignment(.center)
        .padding(40)
        .frame(minWidth: 640, maxWidth: .infinity, minHeight: 420, maxHeight: .infinity)
        .background(Tone.page)
    }

    private func restore(_ file: URL) {
        do {
            try Backups.restore(file, to: path)
            retry()
        } catch {
            says = error.userMessage
        }
    }
}
