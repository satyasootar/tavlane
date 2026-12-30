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

struct ModulesView: View {
    let model: AppModel
    @AppStorage(SettingKey.modulesView) private var layout: ModulesLayout = .cards

    var body: some View {
        VStack(spacing: 0) {
            if model.modules.isEmpty {
                ContentUnavailableView {
                    Label("No Modules Yet", systemImage: "shippingbox")
                } description: {
                    Text("A module groups related work, like an epic or a feature, so you can see how far it is.")
                } actions: {
                    Button("New Module") { model.isCreatingModule = true }
                        .glassButton(prominent: true)
                }
            } else {
                ScrollView {
                    let active = model.modules.filter { !$0.archived }
                    let archived = model.modules.filter(\.archived)
                    VStack(alignment: .leading, spacing: 24) {
                        if !active.isEmpty {
                            laidOut(active)
                        }
                        if !archived.isEmpty {
                            DisclosureGroup("Archived") {
                                laidOut(archived)
                                    .padding(.top, 12)
                            }
                        }
                    }
                    .padding(24)
                }
            }
        }
    }

    /// The modules as cards, or one to a row (the header's View menu, `SettingKey.modulesView`).
    @ViewBuilder
    private func laidOut(_ modules: [Module]) -> some View {
        switch layout {
        case .cards:
            // No widest column: the cards share the page's whole width.
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 300), spacing: 16)], spacing: 16) {
                ForEach(modules, id: \.id) { module in
                    ModuleCard(model: model, module: module)
                }
            }
        case .list:
            VStack(spacing: 0) {
                ForEach(modules, id: \.id) { module in
                    ModuleRow(model: model, module: module)
                }
            }
            .padding(6)
            .liquidGlass(in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        }
    }
}

/// What a module's "…" menu and its right-click menu share.
private struct ModuleActions: View {
    let model: AppModel
    let module: Module

    var body: some View {
        Button("Edit…") { model.moduleBeingEdited = module }
        Button(module.archived ? "Unarchive" : "Archive") {
            model.setModuleArchived(module, archived: !module.archived)
        }
        Button("Delete", role: .destructive) { model.deleteModule(module) }
    }
}

/// A module in the list view: the progress ring the sidebar shows, name, description, counts.
private struct ModuleRow: View {
    let model: AppModel
    let module: Module

    var body: some View {
        let tasks = model.tasks(inModule: module)
        let progress = TaskProgress(tasks)
        let ring = ModuleProgress(tasks, lanes: model.lanes)
        HStack(spacing: 12) {
            ProgressRing(progress: ring, size: 16)
            Text(module.name)
                .font(.callout.weight(.semibold))
                .lineLimit(1)
                .frame(minWidth: 100, idealWidth: 220, maxWidth: 220, alignment: .leading)
            Text(module.description.replacingOccurrences(of: "\n", with: " "))
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .frame(maxWidth: .infinity, alignment: .leading)
            Text("\(progress.done) of \(progress.total) done")
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .frame(width: 110, alignment: .trailing)
            Text(progress.percent)
                .font(.caption.weight(.semibold))
                .frame(width: 44, alignment: .trailing)
            Button("View on Board") { model.showWorkItems(module: module) }
                .glassButton()
                .controlSize(.small)
            Menu {
                ModuleActions(model: model, module: module)
            } label: {
                Image(systemName: "ellipsis")
            }
            .glassMenu(circle: true)
            .controlSize(.small)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 8)
        .contentShape(Rectangle())
        .help(ring.summary)
        .focusable()
        .focusedValue(\.moduleArchiveTarget, module)
        .contextMenu {
            if !module.archived {
                PinMenuItem(model: model, kind: .module, itemID: module.id, projectID: module.projectId)
            }
            ModuleActions(model: model, module: module)
        }
    }
}

private struct ModuleCard: View {
    let model: AppModel
    let module: Module

    var body: some View {
        let tasks = model.tasks(inModule: module)
        let progress = TaskProgress(tasks)
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Image(systemName: "shippingbox.fill").foregroundStyle(.tint)
                Text(module.name).font(.headline).lineLimit(1)
                Spacer()
                Menu {
                    ModuleActions(model: model, module: module)
                } label: {
                    Image(systemName: "ellipsis")
                }
                .glassMenu(circle: true)
                .controlSize(.small)
            }
            Text(module.description.isEmpty ? "No description." : module.description)
                .font(.callout)
                .foregroundStyle(.secondary)
                .lineLimit(2, reservesSpace: true)
            ProgressBar(fraction: progress.fraction)
            HStack {
                Text("\(progress.done) of \(progress.total) done")
                Spacer()
                Text(progress.percent).fontWeight(.semibold)
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            Button("View on Board") { model.showWorkItems(module: module) }
                .glassButton()
                .controlSize(.small)
                .frame(maxWidth: .infinity, alignment: .trailing)
        }
        .padding(16)
        .liquidGlass(in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .focusable()
        .focusedValue(\.moduleArchiveTarget, module)
        .contextMenu {
            if !module.archived {
                PinMenuItem(model: model, kind: .module, itemID: module.id, projectID: module.projectId)
            }
            ModuleActions(model: model, module: module)
        }
    }
}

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
