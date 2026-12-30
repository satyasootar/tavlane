import AppKit
import SwiftUI

/// A button on a message. The message goes as it is pressed; its action may show another.
struct ToastButton {
    let title: String
    let run: () -> Void
}

/// The icon in front of a message: done, an agent, or something that went wrong.
enum ToastLook { case done, agent, error }

/// A short message at the bottom of the page that blocks nothing: an icon, one line, an action, and how
/// long it stays. Showing another with the same `id` replaces it in place.
struct Toast {
    let id: String
    let title: String
    var text = ""
    var buttons: [ToastButton] = []
    var look = ToastLook.done
    /// The technical text behind a Details button, with Copy.
    var details = ""
    /// Seconds it stays when left alone. Zero stays until it is closed (an error).
    var stays = 5.0
}

/// One message shows at a time. The same rules as `ToastQueue` in the Windows app's `Toasts.cs`.
@Observable
final class ToastQueue {
    private(set) var current: Toast?
    /// Counts up with every message shown, so the clock starts anew.
    private(set) var serial = 0
    private var waiting: [Toast] = []
    private static let usual = 5.0

    /// What the user just did shows at once, in place of the last such message, so its Undo is there while
    /// it is wanted; one that stays (an error), one from an agent, and one that stays longer than usual
    /// step back and show again after it. News from an agent waits for its turn.
    func show(_ toast: Toast) {
        let index = waiting.firstIndex { $0.id == toast.id }
        guard let shown = current, shown.id != toast.id else { return set(toast) }
        if toast.stays > 0, toast.look != .agent || shown.stays <= 0 {
            if let index { waiting.remove(at: index) }
            if shown.stays <= 0 || shown.look == .agent || shown.stays > Self.usual { waiting.insert(shown, at: 0) }
            set(toast)
        } else if let index {
            waiting[index] = toast
        } else {
            waiting.append(toast)
        }
    }

    func has(_ id: String) -> Bool {
        current?.id == id || waiting.contains { $0.id == id }
    }

    /// Hides the message, shown or waiting; the next one waiting shows.
    func dismiss(_ id: String) {
        waiting.removeAll { $0.id == id }
        guard current?.id == id else { return }
        let next = waiting.firstIndex { $0.stays > 0 } ?? waiting.indices.first
        set(next.map { waiting.remove(at: $0) })
    }

    private func set(_ toast: Toast?) {
        current = toast
        serial += 1
    }
}

/// Runs once, from the message's Undo or from ⌘Z, whichever comes first.
private final class UndoOnce {
    private var action: (() -> Void)?

    init(_ action: @escaping () -> Void) {
        self.action = action
    }

    func run() {
        let action = action
        self.action = nil
        action?()
    }
}

extension AppModel {
    /// The message for something done, with its Undo, which ⌘Z runs too.
    func happened(_ id: String, _ title: String, text: String = "", buttons: [ToastButton] = [], stays: Double = 5, undo: (() -> Void)? = nil) {
        var all = buttons
        if let undo {
            let once = UndoOnce(undo)
            let manager = NSApp.mainWindow?.undoManager
            manager?.registerUndo(withTarget: once) { [toasts] _ in
                once.run()
                toasts.dismiss(id)
            }
            all.append(ToastButton(title: "Undo") {
                once.run()
                manager?.removeAllActions(withTarget: once)
            })
        }
        toasts.show(Toast(id: id, title: title, text: text, buttons: all, stays: stays))
        Self.announce(title)
    }

    /// Tells a screen reader, which doesn't look at a message by itself.
    static func announce(_ text: String) {
        guard let window = NSApp.mainWindow else { return }
        NSAccessibility.post(
            element: window, notification: .announcementRequested,
            userInfo: [.announcement: text, .priority: NSAccessibilityPriorityLevel.high.rawValue])
    }

    /// Copies and says so.
    func copy(_ text: String, says: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        happened("copied", says, stays: 2.4)
    }
}

/// Draws the current message at the bottom centre of the page. It never takes the keyboard, and its clock
/// stops while the pointer is on it.
struct ToastHost: View {
    let queue: ToastQueue
    @ViewState private var isHovered = false
    @ViewState private var showsDetails = false

    var body: some View {
        ZStack {
            if let toast = queue.current {
                view(of: toast)
                    .id(toast.id)
                    .transition(.offset(y: 8).combined(with: .opacity))
            }
        }
        .animation(Motion.popIn, value: queue.serial)
        .padding(.bottom, 20)
        .task(id: queue.serial) {
            showsDetails = false
            guard let toast = queue.current, toast.stays > 0 else { return }
            var left = toast.stays
            while left > 0 {
                try? await Task.sleep(for: .milliseconds(100))
                if Task.isCancelled { return }
                if !isHovered { left -= 0.1 }
            }
            queue.dismiss(toast.id)
        }
    }

    private func view(of toast: Toast) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 10) {
                icon(toast.look)
                VStack(alignment: .leading, spacing: 2) {
                    Text(toast.title).font(Typo.textMedium)
                    if !toast.text.isEmpty { Text(toast.text).foregroundStyle(Tone.text2) }
                }
                .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 8)
                if toast.buttons.count < 2 { actions(toast) }
                if toast.stays <= 0 {
                    Button { queue.dismiss(toast.id) } label: { Image(systemName: "xmark") }
                        .iconControl("Close")
                        .controlSize(.small)
                }
            }
            if toast.buttons.count > 1 {
                HStack { Spacer(); actions(toast) }
            }
            if showsDetails {
                Text(toast.details)
                    .font(Typo.code)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(8)
                    .surface(Tone.sunk, corner: 6)
            }
        }
        .padding(.leading, 14)
        .padding(.trailing, 8)
        .padding(.vertical, 8)
        .frame(width: 360)
        .overlaySurface()
        .onHover { isHovered = $0 }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(toast.title)
    }

    @ViewBuilder
    private func actions(_ toast: Toast) -> some View {
        if !toast.details.isEmpty {
            Button(showsDetails ? "Copy" : "Details") {
                if showsDetails {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(toast.details, forType: .string)
                } else {
                    showsDetails = true
                }
            }
            .control(.quiet)
        }
        ForEach(toast.buttons, id: \.title) { button in
            Button(button.title) {
                queue.dismiss(toast.id)
                button.run()
            }
            .control(.quiet)
        }
    }

    @ViewBuilder
    private func icon(_ look: ToastLook) -> some View {
        switch look {
        case .done: StatusIcon(status: .done).accessibilityHidden(true)
        case .agent: LiveDot(isStuck: true)
        case .error: Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Tone.late)
        }
    }
}
