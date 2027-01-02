import AppKit
import SwiftUI

/// Text size: everything in the main window and its popovers drawn larger or smaller, in the steps of
/// the Windows app's `TextSize`. A page never asks for it: `textSized` lays it out in the room it would
/// have at 100% and draws it scaled. Sheets and the Settings window are the system's and keep their size.
enum TextSize {
    /// In percent.
    static let steps = [80, 90, 100, 110, 125, 150]
    /// The window's content in its own units, for a drag that is measured against the window.
    static let space = "window-content"

    /// The step nearest to what is stored: a value edited by hand can say anything.
    static func nearest(_ size: Int) -> Int {
        steps.min { abs($0 - size) < abs($1 - size) } ?? 100
    }

    /// The next larger (1) or smaller (-1) size; the last one stays.
    static func next(_ size: Int, by: Int) -> Int {
        let index = (steps.firstIndex(of: nearest(size)) ?? 2) + by
        return steps[min(max(index, 0), steps.count - 1)]
    }

    static func current(in defaults: UserDefaults) -> Int {
        nearest(defaults.integer(forKey: SettingKey.textSize))
    }
}

extension AppModel {
    var textSize: Int { TextSize.current(in: defaults) }

    func stepTextSize(_ by: Int) { setTextSize(TextSize.next(textSize, by: by)) }

    func setTextSize(_ size: Int) {
        defaults.set(size, forKey: SettingKey.textSize)
        let back = ToastButton(title: "Back to 100%") { [weak self] in self?.setTextSize(100) }
        happened("text-size", "Text size \(size)%", buttons: size == 100 ? [] : [back])
    }
}

extension View {
    func textSized() -> some View { modifier(TextSized()) }
}

private struct TextSized: ViewModifier {
    @AppStorage(SettingKey.textSize, store: Launch.defaults) private var size = 100

    func body(content: Content) -> some View {
        let scale = CGFloat(TextSize.nearest(size)) / 100
        ScaledLayout(scale: scale) {
            content
                .coordinateSpace(.named(TextSize.space))
                .scaleEffect(scale, anchor: .topLeading)
        }
    }
}

/// Gives its one child the room it has divided by the scale; the child draws itself scaled over it.
private struct ScaledLayout: Layout {
    let scale: CGFloat

    private func inside(_ proposal: ProposedViewSize) -> ProposedViewSize {
        ProposedViewSize(width: proposal.width.map { $0 / scale }, height: proposal.height.map { $0 / scale })
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        guard let child = subviews.first else { return .zero }
        let size = child.sizeThatFits(inside(proposal))
        return CGSize(width: size.width * scale, height: size.height * scale)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        subviews.first?.place(at: bounds.origin, anchor: .topLeading, proposal: inside(ProposedViewSize(bounds.size)))
    }
}

/// ⌘ with the wheel, but over a design page, where it zooms the page; and ⌘=, the plus key without Shift.
struct TextSizeKeys: NSViewRepresentable {
    let model: AppModel

    final class Catcher: NSView {
        var step: (Int) -> Void = { _ in }
        private var monitor: Any?
        private var turned: CGFloat = 0

        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            stop()
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: [.scrollWheel, .keyDown]) { [weak self] event in
                guard let self, let window = self.window, event.window === window else { return event }
                return self.take(event, in: window) ? nil : event
            }
        }

        private func take(_ event: NSEvent, in window: NSWindow) -> Bool {
            let keys = event.modifierFlags.intersection([.command, .shift, .option, .control])
            guard keys == .command else { return false }
            if event.type == .keyDown {
                guard event.charactersIgnoringModifiers == "=" else { return false }
                step(1)
                return true
            }
            if window.contentView?.hitTest(event.locationInWindow) is SheetView { return false }
            // A touchpad sends many small steps for one of a wheel.
            turned += event.scrollingDeltaY / (event.hasPreciseScrollingDeltas ? 40 : 1)
            if abs(turned) >= 1 {
                step(turned > 0 ? 1 : -1)
                turned = 0
            }
            return true
        }

        func stop() {
            if let monitor { NSEvent.removeMonitor(monitor) }
            monitor = nil
        }
    }

    func makeNSView(context: Context) -> Catcher { Catcher() }
    func updateNSView(_ view: Catcher, context: Context) { view.step = { [weak model] in model?.stepTextSize($0) } }
    static func dismantleNSView(_ view: Catcher, coordinator: ()) { view.stop() }
}
