import TavlaneCore
import SwiftUI

/// Color tokens stored with projects and labels. Unknown tokens fall back to gray.
enum Palette {
    static let tokens = ["indigo", "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple", "gray"]

    /// The colors project themes start from, the same in both looks and on every system.
    static func hex(_ token: String) -> String {
        switch token {
        case "indigo": "#5856D6"
        case "blue": "#0078D4"
        case "teal": "#00B7C3"
        case "green": "#10893E"
        case "yellow": "#FFB900"
        case "orange": "#F7630C"
        case "red": "#E81123"
        case "pink": "#E3008C"
        case "purple": "#8764B8"
        default: "#7A7574"
        }
    }

    static func color(_ token: String) -> Color {
        switch token {
        case "indigo": .indigo
        case "blue": Tone.blue
        case "teal": Tone.review
        case "green": Tone.done
        case "yellow": Tone.today
        case "orange": Tone.inProgress
        case "red": Tone.late
        case "pink": Tone.pink
        case "purple": Tone.violet
        default: .gray
        }
    }
}

enum ProjectIcons {
    /// Filled symbols for the Icon tab of `IconPicker`. Older projects may use outline names; any SF
    /// Symbol name still shows.
    static let all = [
        "star.fill", "bookmark.fill", "heart.fill", "flag.fill", "bolt.fill", "triangle.fill", "asterisk", "bell.fill",
        "lightbulb.fill", "square.on.circle.fill", "square.grid.2x2.fill", "circle.grid.3x3.fill",
        "square.stack.3d.up.fill", "cylinder.split.1x2.fill", "tray.fill", "square.on.square.fill",
        "folder.fill", "tray.full.fill", "calendar", "envelope.fill", "checkmark.square.fill", "doc.fill", "book.fill",
        "ellipsis.bubble.fill", "person.2.fill", "apple.terminal.fill", "wrench.and.screwdriver.fill", "square.fill",
        "oval.fill", "circle.fill", "moon.fill", "sun.max.fill", "globe.americas.fill", "leaf.fill", "cloud.fill",
        "pawprint.fill", "basket.fill", "gift.fill", "bed.double.fill", "fork.knife", "dumbbell.fill", "airplane",
        "music.note", "paintpalette.fill", "video.fill", "bandage.fill", "chevron.left.forwardslash.chevron.right",
        "baseball.fill", "house.fill", "briefcase.fill", "cart.fill", "camera.fill", "gamecontroller.fill",
        "graduationcap.fill", "sparkles", "chart.bar.fill", "paintbrush.fill", "building.2.fill", "car.fill",
        "figure.run", "brain.head.profile", "flame.fill", "tag.fill", "key.fill", "lock.fill", "mappin",
        "cup.and.saucer.fill", "scissors", "wand.and.stars", "puzzlepiece.fill", "trophy.fill", "target", "hammer.fill",
        "globe", "laptopcomputer", "iphone", "headphones", "film.fill", "photo.fill", "newspaper.fill",
        "cross.case.fill", "stethoscope", "pills.fill", "dollarsign.circle.fill", "creditcard.fill", "banknote.fill",
        "chart.pie.fill", "link", "server.rack", "cpu.fill", "antenna.radiowaves.left.and.right", "network",
        "shield.fill", "eye.fill", "hand.raised.fill", "atom", "flask.fill", "tree.fill", "mountain.2.fill", "snowflake",
        "drop.fill", "bicycle", "sailboat.fill", "tram.fill", "shippingbox.fill", "list.bullet.clipboard.fill",
        "pencil", "note.text", "bubble.left.and.bubble.right.fill", "phone.fill", "face.smiling.inverse",
    ]

    /// A project icon is an SF Symbol name or a single emoji.
    static func isEmoji(_ icon: String) -> Bool {
        guard let first = icon.unicodeScalars.first else { return false }
        return first.properties.isEmojiPresentation || (first.properties.isEmoji && first.value > 0x7F)
    }
}

/// A project icon on its own: the SF Symbol, or the emoji.
struct ProjectGlyph: View {
    let icon: String
    var size: CGFloat = 12

    var body: some View {
        if icon.isEmpty {
            // No icon (removed with the picker's trash): a dot, like Arc's spaces without one.
            Circle().frame(width: size * 0.6, height: size * 0.6)
        } else if ProjectIcons.isEmoji(icon) {
            Text(icon).font(.system(size: size * 1.15))
        } else {
            Image(systemName: icon)
                .font(.system(size: size, weight: .semibold))
        }
    }
}

struct ProjectTile: View {
    let icon: String
    var size: CGFloat = 20

    /// The project's symbol or emoji on its own, no colored tile behind it.
    var body: some View {
        Group {
            if ProjectIcons.isEmoji(icon) {
                Text(icon)
                    .font(.system(size: size * 0.7))
            } else {
                // No icon shows a folder here; the bottom bar shows a dot instead (`ProjectGlyph`).
                Image(systemName: icon.isEmpty ? "folder.fill" : icon)
                    .font(.system(size: size * 0.62, weight: .medium))
                    .foregroundStyle(.primary)
            }
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }
}

extension TaskKind {
    static let all: [TaskKind] = [.task, .feature, .improvement, .bug]

    var title: String {
        switch self {
        case .task: "Task"
        case .feature: "Feature"
        case .improvement: "Improvement"
        case .bug: "Bug"
        }
    }

    var symbol: String {
        switch self {
        case .task: "checkmark.square"
        case .feature: "sparkles"
        case .improvement: "arrow.up.forward.square"
        case .bug: "ant"
        }
    }

    var color: Color {
        switch self {
        case .task: Tone.text3
        case .feature: Tone.violet
        case .improvement: Tone.done
        case .bug: Tone.late
        }
    }
}

/// The mark in front of a task id that shows its type.
struct KindIcon: View {
    let kind: TaskKind
    var size: CGFloat = 16

    var body: some View {
        Image(systemName: kind.symbol)
            .font(.system(size: size * 0.75, weight: .medium))
            .foregroundStyle(kind.color)
            .frame(width: size, height: size)
            .help(kind.title)
            .accessibilityLabel(kind.title)
    }
}

extension AgentSession {
    /// Working and blocked hold a task: no other agent can claim it.
    var holds: Bool { self == .working || self == .blocked }

    var title: String {
        switch self {
        case .none: "None"
        case .working: "Working"
        case .blocked: "Blocked"
        case .idle: "Idle"
        }
    }

    var symbol: String {
        switch self {
        case .blocked: "hand.raised"
        default: "sparkles"
        }
    }
}

/// Who holds a task: the agent's name on a chip, orange while it's blocked.
struct AgentChip: View {
    let task: TaskItem

    var body: some View {
        Chip {
            LiveDot(isStuck: task.agentSession == .blocked)
            Text(task.agent).lineLimit(1).foregroundStyle(Tone.text2)
        }
        .help("\(task.agent) · \(task.agentSession.title)")
        .accessibilityLabel("Agent \(task.agent), \(task.agentSession.title)")
    }
}

extension Priority {
    static let all: [Priority] = [.urgent, .high, .medium, .low, .noPriority]

    var title: String {
        switch self {
        case .urgent: "Urgent"
        case .high: "High"
        case .medium: "Medium"
        case .low: "Low"
        case .noPriority: "No priority"
        }
    }
}

/// Three rising bars, one to three of them filled, and a red square for urgent.
struct PriorityIcon: View {
    let priority: Priority

    private var filled: Int {
        switch priority {
        case .high: 3
        case .medium: 2
        case .low: 1
        case .urgent, .noPriority: 0
        }
    }

    var body: some View {
        Group {
            if priority == .urgent {
                RoundedRectangle(cornerRadius: 3, style: .continuous)
                    .fill(Tone.late)
                    .frame(width: 13, height: 13)
                    .overlay { Text("!").font(.system(size: 10, weight: .heavy)).foregroundStyle(Tone.page) }
            } else {
                HStack(alignment: .bottom, spacing: 1.5) {
                    ForEach(0..<3, id: \.self) { bar in
                        RoundedRectangle(cornerRadius: 1)
                            .fill(bar < filled ? Tone.text2 : Tone.strongLine)
                            .frame(width: 3, height: 4 + CGFloat(bar) * 3)
                    }
                }
            }
        }
        .frame(width: 16, height: 16)
        .help(priority.title)
        .accessibilityElement()
        .accessibilityLabel(priority.title)
    }
}

/// A small bordered pill, the building block of card properties.
struct Chip<Content: View>: View {
    @ViewBuilder let content: Content

    var body: some View {
        HStack(spacing: 5) { content }
            .font(Typo.small)
            .padding(.horizontal, 6)
            .frame(height: 20)
            .surface(Tone.raised, edge: Tone.line, corner: 5)
    }
}

struct LabelChip: View {
    let label: TaskLabel

    var body: some View {
        Chip {
            Circle()
                .fill(Palette.color(label.color))
                .frame(width: 7, height: 7)
            Text(label.name)
                .lineLimit(1)
                .foregroundStyle(Tone.text2)
        }
    }
}

extension View {
    /// Liquid Glass on macOS 26 and later (the regular material on macOS 15), or solid when Settings >
    /// Appearance > Interface style says so. `style` overrides the setting: board cards pass their own.
    func liquidGlass(
        in shape: some InsettableShape, interactive: Bool = false, tint: Color? = nil,
        isPressed: Bool = false, style: SurfaceStyle? = nil
    ) -> some View {
        modifier(GlassSurface(shape: shape, isInteractive: interactive, tint: tint, isPressed: isPressed, style: style))
    }

    /// The older names of `control` and `menuControl`.
    @ViewBuilder
    func glassButton(prominent: Bool = false, circle: Bool = false) -> some View {
        buttonStyle(ControlButtonStyle(kind: prominent ? .primary : circle ? .quiet : .second, icon: circle))
    }

    func glassMenu(prominent: Bool = false, circle: Bool = false) -> some View {
        menuControl(prominent ? .primary : circle ? .quiet : .second, icon: circle)
    }
}

/// What `liquidGlass` puts behind a view: Liquid Glass, or solid like a solid board card (`CardSurface`):
/// the control background and a hairline around it, a little darker while pressed.
private struct GlassSurface<S: InsettableShape>: ViewModifier {
    let shape: S
    let isInteractive: Bool
    let tint: Color?
    let isPressed: Bool
    /// `nil` follows Settings > Appearance > Interface style.
    let style: SurfaceStyle?
    @AppStorage(SettingKey.interfaceStyle) private var interfaceStyle: SurfaceStyle = .solid

    func body(content: Content) -> some View {
        switch style ?? interfaceStyle {
        case .glass:
            if #available(macOS 26, *) {
                content.glassEffect(Glass.regular.tint(tint).interactive(isInteractive), in: shape)
            } else {
                content.background(.regularMaterial, in: shape)
            }
        case .solid:
            // The hairline is the rim of a second fill, not a stroke: a cached window image
            // (`tools/snap.sh`) draws a stroked capsule's curves fainter than its straight runs.
            content
                .background(shape.inset(by: 1).fill(isPressed ? Tone.selected : Tone.raised))
                .background(shape.fill(Tone.strongLine))
        }
    }
}

/// A row of choices, the chosen one on a pill that slides between them.
struct GlassTabs<Value: Hashable>: View {
    @Binding var selection: Value
    let options: [(value: Value, title: String)]
    @Namespace private var thumb

    var body: some View {
        HStack(spacing: 2) {
            ForEach(options, id: \.value) { option in
                let isSelected = option.value == selection
                Button {
                    withAnimation(Motion.slide) { selection = option.value }
                } label: {
                    Text(option.title)
                        .font(isSelected ? Typo.textMedium : Typo.text)
                        .foregroundStyle(isSelected ? Tone.text : Tone.text2)
                        .padding(.horizontal, 9)
                        .frame(minWidth: 44)
                        .frame(height: 24)
                        .background {
                            if isSelected {
                                RoundedRectangle(cornerRadius: 5, style: .continuous)
                                    .fill(Tone.raised)
                                    .shadow(color: .black.opacity(0.08), radius: 1, y: 0.5)
                                    .matchedGeometryEffect(id: "thumb", in: thumb)
                            }
                        }
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(isSelected ? .isSelected : [])
            }
        }
        .padding(2)
        .surface(Tone.selected, corner: 7)
        .fixedSize()
        .accessibilityElement(children: .contain)
    }
}

/// A date on a glass capsule; a click opens a calendar beside it, with Today and a button that
/// clears it (No Due Date). `title` names the date: the due date unless said otherwise.
struct GlassDatePicker: View {
    @Binding var day: String?
    var title = "Due date"
    var clearTitle = "No Due Date"
    @ViewState private var isPicking = false

    var body: some View {
        Button {
            isPicking = true
        } label: {
            HStack(spacing: 5) {
                Text(day.map(Day.label(for:)) ?? "None")
                Image(systemName: "chevron.up.chevron.down")
                    .font(.system(size: 8, weight: .bold))
                    .foregroundStyle(.secondary)
            }
        }
        .glassButton()
        .controlSize(.small)
        .accessibilityLabel(title)
        // To the left: the date sits at the panel's right edge, so below would run off the window.
        .appKitPopover(isPresented: $isPicking, arrowEdge: .leading) {
            VStack(spacing: 10) {
                DatePicker(title, selection: date, displayedComponents: .date)
                    .datePickerStyle(.graphical)
                    .labelsHidden()
                HStack {
                    Button("Today") { pick(Day.today) }
                    Spacer()
                    if day != nil {
                        Button(clearTitle) { pick(nil) }
                    }
                }
                .glassButton()
                .controlSize(.small)
            }
            .padding(12)
            .frame(width: 250)
        }
    }

    private var date: Binding<Date> {
        Binding(get: { Day.date(from: day) ?? .now }, set: { day = Day.string(from: $0) })
    }

    private func pick(_ newDay: String?) {
        day = newDay
        isPicking = false
    }
}
