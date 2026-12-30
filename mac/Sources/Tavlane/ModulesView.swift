import SwiftUI
import TavlaneCore

/// Each part of the project as a small plan: what it is for, how far it is, what is next.
struct ModulesView: View {
    let model: AppModel
    @AppStorage(SettingKey.modulesView) private var layout: ModulesLayout = .cards
    @ViewState private var width: CGFloat = 1000
    /// The module being written in its card; an empty id is a new one.
    @ViewState private var form: Module?
    @ViewState private var showsArchived = false
    /// The finished ones that are open again.
    @ViewState private var opened: Set<String> = []

    var body: some View {
        let plans = ModulePlan.of(model.modules.filter { !$0.archived }, model.tasks, model.lanes)
        let archived = model.modules.filter(\.archived)
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Text("Modules").font(Typo.strong)
                Spacer()
                Menu {
                    Picker("View", selection: $layout) {
                        ForEach(ModulesLayout.allCases) { Label($0.title, systemImage: $0.symbol).tag($0) }
                    }
                    .pickerStyle(.inline)
                } label: { Label(layout.title, systemImage: layout.symbol) }
                    .menuControl(.quiet)
                    .help("Cards or a list")
                Button("New module", systemImage: "plus") { begin() }.control(.primary)
            }
            .pageBar()
            if model.modules.isEmpty && form == nil {
                empty
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 24) {
                        page(plans)
                        if !archived.isEmpty {
                            DisclosureGroup("Archived \(archived.count)", isExpanded: $showsArchived) {
                                list(ModulePlan.of(archived, model.tasks.filter { $0.moduleId != nil }, model.lanes)).padding(.top, 8)
                            }
                            .foregroundStyle(Tone.text2)
                        }
                    }
                    .padding(24)
                }
                .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
            }
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .onChange(of: model.selectedProject?.id) { (form, opened) = (nil, []) }
    }

    private var empty: some View {
        VStack(spacing: 6) {
            Text("No modules yet").font(Typo.strong)
            Text("A module is a part of the project you want to finish, such as Launch.").foregroundStyle(Tone.text2)
            Button("New module") { begin() }.control(.primary).padding(.top, 10)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func begin() {
        if let project = model.selectedProject { form = ModuleEditor.blank(for: project) }
    }

    @ViewBuilder
    private func page(_ plans: [ModulePlan]) -> some View {
        switch layout {
        case .cards:
            let isNew = form?.id.isEmpty == true
            let active = plans.filter { !$0.isFinished }
            let finished = plans.filter(\.isFinished)
            if isNew || !active.isEmpty {
                columns { if isNew { formCard } } cards: { cards(active) }
            }
            if !finished.isEmpty {
                VStack(alignment: .leading, spacing: 8) {
                    SectionHead(title: "Finished", count: finished.count)
                    columns {} cards: { cards(finished) }
                }
            }
        case .list:
            if form != nil { formCard.frame(maxWidth: 560) }
            list(plans)
        }
    }

    private func columns(@ViewBuilder first: () -> some View, @ViewBuilder cards: () -> some View) -> some View {
        ColumnsLayout(count: width < 860 ? 1 : width > 1500 ? 3 : 2) {
            first()
            cards()
        }
    }

    private func cards(_ plans: [ModulePlan]) -> some View {
        ForEach(plans) { plan in
            if let form, form.id == plan.id, !form.id.isEmpty {
                formCard
            } else {
                ModuleCard(model: model, plan: plan, isFolded: plan.isFinished && !opened.contains(plan.id)) {
                    if opened.remove(plan.id) == nil { opened.insert(plan.id) }
                } edit: { form = plan.module }
            }
        }
    }

    @ViewBuilder
    private var formCard: some View {
        if let form { ModuleForm(model: model, module: form) { self.form = nil }.id(form.id) }
    }

    private func list(_ plans: [ModulePlan]) -> some View {
        VStack(spacing: 0) {
            ForEach(plans) { plan in ModuleRow(model: model, plan: plan) { form = plan.module } }
        }
    }
}

/// Equal columns, each card under the shortest one; the cards keep their order for the keyboard and a screen reader.
// ponytail: every card is made at once. A card has seven lines at most, so make them lazily only past some hundred modules.
nonisolated struct ColumnsLayout: Layout {
    let count: Int
    var spacing: CGFloat = 16

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width ?? 600
        return CGSize(width: width, height: places(width, subviews).height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let wide = columnWidth(bounds.width)
        for (view, at) in zip(subviews, places(bounds.width, subviews).points) {
            view.place(at: CGPoint(x: bounds.minX + at.x, y: bounds.minY + at.y), proposal: ProposedViewSize(width: wide, height: nil))
        }
    }

    private func columnWidth(_ width: CGFloat) -> CGFloat { max((width - spacing * CGFloat(count - 1)) / CGFloat(count), 0) }

    private func places(_ width: CGFloat, _ subviews: Subviews) -> (points: [CGPoint], height: CGFloat) {
        let wide = columnWidth(width)
        var ends = [CGFloat](repeating: 0, count: count)
        let points = subviews.map { view in
            let column = ends.indices.min { ends[$0] < ends[$1] } ?? 0
            let at = CGPoint(x: CGFloat(column) * (wide + spacing), y: ends[column])
            ends[column] += view.sizeThatFits(ProposedViewSize(width: wide, height: nil)).height + spacing
            return at
        }
        return (points, max((ends.max() ?? 0) - spacing, 0))
    }
}

/// What a module's "…" menu and its right-click menu share.
private struct ModuleActions: View {
    let model: AppModel
    let module: Module
    let edit: () -> Void

    var body: some View {
        Button("Show Tasks") { model.showWorkItems(module: module) }
        if !module.archived { Button("Edit", action: edit) }
        if !module.archived {
            PinMenuItem(model: model, kind: .module, itemID: module.id, projectID: module.projectId)
            Divider()
            // What dragging does, for the keyboard.
            Button("Move Up") { move(by: -1) }.disabled(neighbour(-1) == nil)
            Button("Move Down") { move(by: 1) }.disabled(neighbour(1) == nil)
        }
        Divider()
        Button(module.archived ? "Unarchive" : "Archive") { model.setModuleArchived(module, archived: !module.archived) }
        Button("Delete", role: .destructive) { model.deleteModule(module) }
    }

    /// The place of the next module that shows on this side.
    private func neighbour(_ step: Int) -> Int? {
        guard let at = model.modules.firstIndex(where: { $0.id == module.id }) else { return nil }
        return step < 0 ? model.modules[..<at].lastIndex { !$0.archived } : model.modules[(at + 1)...].firstIndex { !$0.archived }
    }

    private func move(by step: Int) {
        if let to = neighbour(step) { model.moveModule(module.id, to: to) }
    }
}

private struct ModuleRow: View {
    let model: AppModel
    let plan: ModulePlan
    let edit: () -> Void

    var body: some View {
        HomeLine(height: 40) { show() } content: {
            Image(systemName: plan.module == nil ? "tray" : "shippingbox").frame(width: 28)
            Text(plan.name).font(Typo.textMedium).lineLimit(1).frame(width: 180, alignment: .leading).help(plan.name)
            Text((plan.module?.description ?? "").replacingOccurrences(of: "\n", with: " "))
                .foregroundStyle(Tone.text2).lineLimit(1).frame(maxWidth: .infinity, alignment: .leading)
            if let due = plan.nextDue { Text("Next due \(Day.label(for: due))").font(Typo.small).foregroundStyle(Tone.text2) }
            ProgressLine(fraction: plan.fraction).frame(width: 120)
            Text(plan.says).font(Typo.small).foregroundStyle(Tone.text2).frame(minWidth: 56, alignment: .trailing)
        }
        .focusedValue(\.moduleArchiveTarget, plan.module)
        .contextMenu { if let module = plan.module { ModuleActions(model: model, module: module, edit: edit) } }
        .modifier(ModuleDrop(model: model, plan: plan))
    }

    private func show() { model.showTasks(of: plan) }
}

private struct ModuleCard: View {
    let model: AppModel
    let plan: ModulePlan
    /// A finished module is its first line.
    let isFolded: Bool
    let fold: () -> Void
    let edit: () -> Void
    private static let shown = 5

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            head
            if !isFolded {
                if let text = plan.module?.description, !text.isEmpty {
                    Text(text.replacingOccurrences(of: "\n", with: " ")).foregroundStyle(Tone.text2).lineLimit(1).help(text)
                }
                HStack(spacing: 12) {
                    ProgressLine(fraction: plan.fraction)
                    Text(plan.says).font(Typo.small).foregroundStyle(Tone.text2)
                }
                tasks
            }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, isFolded ? 10 : 18)
        .surface(Tone.raised, edge: Tone.line, corner: 8)
        .modifier(ModuleDrop(model: model, plan: plan))
        .focusedValue(\.moduleArchiveTarget, plan.module)
        .contextMenu { if let module = plan.module { ModuleActions(model: model, module: module, edit: edit) } }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("\(plan.name), \(plan.says) done")
    }

    private var head: some View {
        HStack(spacing: 10) {
            if plan.isFinished {
                Button(action: fold) { StatusIcon(status: .done) }.buttonStyle(.plain).help(isFolded ? "Show it whole" : "Fold")
            } else {
                Image(systemName: plan.module == nil ? "tray" : "shippingbox").foregroundStyle(Tone.text2)
            }
            Button { model.showTasks(of: plan) } label: { Text(plan.name).font(.system(size: 15, weight: .semibold)).lineLimit(1) }
                .buttonStyle(.plain)
                .help(plan.name)
            Spacer(minLength: 8)
            if plan.isFinished {
                Text(plan.says).font(Typo.small).foregroundStyle(Tone.text2)
            } else if let due = plan.nextDue {
                Text("Next due \(Day.label(for: due))").font(Typo.small).foregroundStyle(Tone.text2)
            }
            if let module = plan.module {
                Menu { ModuleActions(model: model, module: module, edit: edit) } label: { Image(systemName: "ellipsis") }
                    .menuControl(.quiet, icon: true)
                    .help("More")
            }
        }
        .frame(height: 28)
        .contentShape(Rectangle())
        .modifier(ModuleHandle(plan: plan))
    }

    private var tasks: some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(plan.open.prefix(Self.shown), id: \.id) { task in
                TaskLine(
                    model: model, task: task, says: task.dueDate.map { Day.label(for: $0) }, isSelected: model.selectedTaskID == task.id, isCompact: true
                ) { model.selectedTaskID = task.id }
                    .draggable(TaskDrag(id: task.id)) { Text(task.title).lineLimit(1).padding(8).frame(maxWidth: 320) }
            }
            if plan.open.count > Self.shown {
                Button("\(plan.open.count - Self.shown) more") { model.showTasks(of: plan) }.control(.quiet)
            }
            if let module = plan.module {
                Button {
                    model.beginNewTask { $0.moduleID = module.id }
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "plus").frame(width: 28)
                        Text("New task in \(module.name)").lineLimit(1)
                    }
                    .foregroundStyle(Tone.text3)
                    .frame(height: 32)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
            }
        }
    }
}

/// A card is taken by its head, to change the order.
private struct ModuleHandle: ViewModifier {
    let plan: ModulePlan

    func body(content: Content) -> some View {
        if let module = plan.module {
            content.draggable(TaskDrag(id: module.id, isModule: true)) { Text(module.name).font(Typo.strong).lineLimit(1).padding(10) }
        } else {
            content
        }
    }
}

/// A task let go here joins the module, and a module takes its place.
private struct ModuleDrop: ViewModifier {
    let model: AppModel
    let plan: ModulePlan
    @ViewState private var isOver = false

    func body(content: Content) -> some View {
        content
            .overlay { if isOver { RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(.tint, lineWidth: 2) } }
            .dropDestination(for: TaskDrag.self) { items, _ in items.first.map(take) ?? false } isTargeted: { isOver = $0 }
    }

    private func take(_ item: TaskDrag) -> Bool {
        if item.isModule {
            guard item.id != plan.id, let to = model.modules.firstIndex(where: { $0.id == plan.id }) else { return false }
            model.moveModule(item.id, to: to)
            return true
        }
        guard let task = model.tasks.first(where: { $0.id == item.id }), (task.moduleId ?? "") != plan.id else { return false }
        return withAnimation(Motion.makeRoom) {
            model.change(
                [task.id], says: "\(model.identifier(of: task)) moved to \(plan.name)", to: { _ in ["module": plan.module?.name ?? ""] },
                back: { ["module": model.module(of: $0)?.name ?? ""] })
        }
    }
}

/// A module written in its card: Return goes to the description, ⌘Return saves, Escape cancels.
private struct ModuleForm: View {
    let model: AppModel
    @ViewState private var module: Module
    @ViewState private var isMissing = false
    let close: () -> Void
    private enum Field { case name, description }
    @FocusState private var field: Field?

    init(model: AppModel, module: Module, close: @escaping () -> Void) {
        (self.model, self.close) = (model, close)
        _module = State(initialValue: module)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            TextField("Name", text: $module.name, prompt: Text("Launch"))
                .font(Typo.strong)
                .focused($field, equals: .name)
                .onSubmit { field = .description }
                .padding(.horizontal, 10)
                .frame(height: 34)
                .fieldFrame(isFocused: field == .name)
            if isMissing { Text("Give the module a name.").font(Typo.small).foregroundStyle(Tone.late) }
            TextField("Description", text: $module.description, prompt: Text("What has to be true when it is finished"), axis: .vertical)
                .lineLimit(2...6)
                .focused($field, equals: .description)
                .padding(10)
                .fieldFrame(isFocused: field == .description)
            HStack {
                Spacer()
                Button("Cancel", action: close).control(.quiet).keyboardShortcut(.cancelAction)
                Button(module.id.isEmpty ? "Create" : "Save", action: save).control(.primary).keyboardShortcut(.return, modifiers: .command)
            }
        }
        .textFieldStyle(.plain)
        .padding(20)
        .surface(Tone.raised, edge: Tone.strongLine, corner: 8)
        .onAppear { field = .name }
    }

    private func save() {
        guard !module.name.trimmingCharacters(in: .whitespaces).isEmpty else {
            (isMissing, field) = (true, .name)
            return
        }
        if model.saveModule(module, isNew: module.id.isEmpty) { close() }
    }
}

extension AppModel {
    /// The Tasks page with only a module's tasks, or only those without one.
    fileprivate func showTasks(of plan: ModulePlan) {
        showWorkItems(module: plan.module)
        if plan.module == nil { moduleFilter = "" }
    }
}
