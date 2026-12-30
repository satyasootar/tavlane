import TavlaneCore
import SwiftUI

// MARK: Labels

/// Every label of the project with how many of its work items are done, like the modules.
struct LabelsView: View {
    let model: AppModel

    var body: some View {
        VStack(spacing: 0) {
            if model.labels.isEmpty {
                ContentUnavailableView {
                    Label("No Labels Yet", systemImage: "tag")
                } description: {
                    Text("Labels sort work across modules, like Bug, Design, or Docs.")
                } actions: {
                    Button("Add Labels") { model.projectBeingEdited = model.selectedProject }
                        .glassButton(prominent: true)
                }
            } else {
                ScrollView {
                    // No widest column: the cards share the page's whole width.
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 260), spacing: 16)], spacing: 16) {
                        ForEach(model.labels, id: \.id) { label in
                            LabelCard(model: model, label: label)
                        }
                    }
                    .padding(24)
                }
            }
        }
    }
}

private struct LabelCard: View {
    let model: AppModel
    let label: TaskLabel

    var body: some View {
        let tasks = model.tasks(withLabel: label)
        let progress = TaskProgress(tasks)
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Circle().fill(Palette.color(label.color)).frame(width: 10, height: 10)
                Text(label.name).font(.headline).lineLimit(1)
                Spacer()
                Text("\(tasks.count) \(tasks.count == 1 ? "item" : "items")")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            ProgressBar(fraction: progress.fraction)
            HStack {
                Text("\(progress.done) of \(progress.total) done")
                Spacer()
                Text(progress.percent).fontWeight(.semibold)
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            Button("View on Board") { model.showWorkItems(label: label) }
                .glassButton()
                .controlSize(.small)
                .frame(maxWidth: .infinity, alignment: .trailing)
        }
        .padding(16)
        .liquidGlass(in: RoundedRectangle(cornerRadius: 14, style: .continuous))
    }
}

// MARK: Modules

struct ModuleEditor: View {
    let model: AppModel
    @ViewState var module: Module
    let isNew: Bool
    @Environment(\.dismiss) private var dismiss

    init(model: AppModel, module: Module, isNew: Bool) {
        self.model = model
        _module = State(initialValue: module)
        self.isNew = isNew
    }

    static func blank(for project: Project) -> Module {
        Module(id: "", projectId: project.id, name: "", description: "", sortOrder: 0, archived: false)
    }

    var body: some View {
        VStack(spacing: 0) {
            Form {
                TextField("Name", text: $module.name, prompt: Text("Onboarding"))
                TextField("Description", text: $module.description, prompt: Text("What this module delivers"),
                          axis: .vertical)
                    .lineLimit(3...6)
            }
            .formStyle(.grouped)
            SheetButtons(isNew: isNew, canSave: !module.name.trimmingCharacters(in: .whitespaces).isEmpty) {
                if model.saveModule(module, isNew: isNew) { dismiss() }
            }
        }
        .frame(width: 420)
        .fixedSize(horizontal: false, vertical: true)
    }
}

struct SheetButtons: View {
    let isNew: Bool
    let canSave: Bool
    let save: () -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        HStack {
            Spacer()
            Button("Cancel", role: .cancel) { dismiss() }
                .keyboardShortcut(.cancelAction)
                .glassButton()
            Button(isNew ? "Create" : "Save", action: save)
                .keyboardShortcut(.defaultAction)
                .glassButton(prominent: true)
                .disabled(!canSave)
        }
        .padding(16)
    }
}
