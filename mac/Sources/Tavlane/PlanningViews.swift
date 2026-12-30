import TavlaneCore
import SwiftUI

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
