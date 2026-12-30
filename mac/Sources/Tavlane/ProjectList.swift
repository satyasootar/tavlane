import TavlaneCore
import SwiftUI

/// Every project in one list, under the project's name in the sidebar (⌘P). Type to filter, Up and Down to
/// move, Return or a click to slide to the project, Escape to close; drag a row to another place.
struct ProjectList: View {
    let model: AppModel
    @ViewState private var filter = ""
    @ViewState private var highlighted: String?
    /// Open tasks per project, read once when the list opens.
    @ViewState private var openCounts: [String: Int] = [:]

    static let width: CGFloat = 312

    private var shown: [Project] {
        let words = filter.lowercased().split(separator: " ")
        guard !words.isEmpty else { return model.projects }
        return model.projects.filter { project in
            let text = "\(project.name) \(project.key)".lowercased()
            return words.allSatisfy { text.contains($0) }
        }
    }

    /// The field always has the keyboard; it shows once there is something to filter.
    private var showsField: Bool { model.projects.count > 8 || !filter.isEmpty }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Image(systemName: "magnifyingglass").foregroundStyle(Tone.text3)
                PlainTextField(
                    placeholder: "Find a project", text: $filter, focusesOnAppear: true,
                    onSubmit: openHighlighted, onMove: move, onCancel: close
                )
            }
            .padding(.horizontal, 14)
            .frame(height: showsField ? 40 : 1)
            .opacity(showsField ? 1 : 0)
            if showsField { line }
            if shown.isEmpty {
                Text("No projects match “\(filter)”.")
                    .foregroundStyle(Tone.text2)
                    .frame(maxWidth: .infinity, minHeight: 60)
            } else {
                list
            }
            line
            VStack(spacing: 0) {
                command("New project", "plus", "⇧⌘N") { model.beginNewProject() }
                if let project = model.spaceProject {
                    command("Edit theme", "paintpalette", "⇧⌘T") { model.editTheme(of: project) }
                    command("Project settings", "slider.horizontal.3", "⌥⌘,") { model.projectBeingEdited = project }
                }
                command("Manage projects", "folder", "⌥⌘P") { model.isManagingProjects = true }
            }
            .padding(6)
        }
        .frame(width: Self.width)
        .onAppear {
            highlighted = model.spaceID ?? model.projects.first?.id
            openCounts = Dictionary(uniqueKeysWithValues: model.home.projects.map { ($0.projectId, $0.open) })
        }
        .onChange(of: filter) {
            if !shown.contains(where: { $0.id == highlighted }) { highlighted = shown.first?.id }
        }
    }

    private var line: some View {
        Rectangle().fill(Tone.line).frame(height: 1)
    }

    private var list: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(spacing: 0) {
                    ForEach(shown, id: \.id) { project in
                        row(project)
                            .id(project.id)
                    }
                }
                .padding(6)
            }
            .frame(maxHeight: 420)
            .fixedSize(horizontal: false, vertical: true)
            .onAppear { if let highlighted { proxy.scrollTo(highlighted, anchor: .center) } }
            .onChange(of: highlighted) { if let highlighted { proxy.scrollTo(highlighted) } }
        }
    }

    private func row(_ project: Project) -> some View {
        let isCurrent = project.id == model.spaceID && model.projectDraft == nil
        let index = model.projects.firstIndex { $0.id == project.id } ?? 0
        return HStack(spacing: 10) {
            ProjectTile(icon: project.icon, size: 20)
            Text(project.name)
                .font(isCurrent ? Typo.textStrong : Typo.text)
                .lineLimit(1)
            Spacer(minLength: 6)
            if let count = openCounts[project.id], count > 0 {
                Text("\(count)").foregroundStyle(Tone.text3).help("\(count) open tasks")
            }
            Text(index < 9 ? "⌃\(index + 1)" : "").foregroundStyle(Tone.text3).frame(width: 24, alignment: .trailing)
        }
        .font(Typo.small)
        .padding(.horizontal, 8)
        .frame(height: 40)
        .background(highlighted == project.id ? Tone.hover : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
        .contentShape(Rectangle())
        .onTapGesture { open(project.id) }
        .onHover { if $0 { highlighted = project.id } }
        .contextMenu { ProjectMenu(model: model, project: project) }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(isCurrent ? [.isButton, .isSelected] : .isButton)
        .draggable(ProjectDrag(id: project.id)) { ProjectTile(icon: project.icon, size: 22) }
        .dropDestination(for: ProjectDrag.self) { items, _ in
            guard let moved = items.first, moved.id != project.id else { return false }
            model.moveProject(moved.id, to: index)
            return true
        }
    }

    private func command(_ title: String, _ symbol: String, _ keys: String, action: @escaping () -> Void) -> some View {
        ListCommand(title: title, symbol: symbol, keys: keys) {
            close()
            action()
        }
    }

    private func move(_ step: Int) {
        let ids = shown.map(\.id)
        guard !ids.isEmpty else { return }
        let index = highlighted.flatMap { ids.firstIndex(of: $0) } ?? -1
        highlighted = ids[min(max(index + step, 0), ids.count - 1)]
    }

    private func openHighlighted() {
        if let highlighted, shown.contains(where: { $0.id == highlighted }) { open(highlighted) }
    }

    private func open(_ id: String) {
        close()
        model.pager.show(id, model: model)
    }

    private func close() {
        model.isShowingProjectList = false
    }
}

private struct ListCommand: View {
    let title: String
    let symbol: String
    let keys: String
    let action: () -> Void
    @ViewState private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                Image(systemName: symbol).foregroundStyle(Tone.text2).frame(width: 20)
                Text(title)
                Spacer()
                Text(keys).font(Typo.small).foregroundStyle(Tone.text3)
            }
            .padding(.horizontal, 8)
            .frame(height: 30)
            .background(isHovered ? Tone.hover : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
    }
}

/// A project being dragged to a new place in the list.
private struct ProjectDrag: Codable, Transferable {
    let id: String

    static var transferRepresentation: some TransferRepresentation {
        CodableRepresentation(contentType: .data)
    }
}

extension AppModel {
    /// Opens the list of all projects under the project's name; the sidebar comes in first if it is hidden.
    func showProjectList() {
        revealSidebar()
        isShowingProjectList = true
    }
}
