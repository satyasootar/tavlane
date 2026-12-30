import AppKit
import SwiftUI

/// The one set of movements: `offset`, `opacity`, `scaleEffect`, and `rotationEffect` on one curve, never
/// a frame, a padding, or a column's width. The same names and times as `Motion.cs`. A movement never
/// delays what it belongs to, and starts from where the last one is (SwiftUI sees to that).
/// Each is `nil`, which lands at once, while movement is off.
enum Motion {
    /// Settings > Appearance > Animations, and the system's Reduce motion.
    static var isOn: Bool {
        Launch.defaults.bool(forKey: SettingKey.animations) && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
    }

    /// What a key started lands at once: people repeat it all day.
    static var moves: Bool {
        isOn && NSApp.currentEvent?.type != .keyDown
    }

    static func curve(_ duration: Double) -> Animation? {
        moves ? .timingCurve(0.16, 1, 0.3, 1, duration: duration) : nil
    }

    /// A page or a tab's content: 6 pt up, fading in.
    static var enter: Animation? { curve(0.16) }
    static var panelIn: Animation? { curve(0.20) }
    static var panelOut: Animation? { curve(0.14) }
    /// Popovers and dialogs.
    static var popIn: Animation? { curve(0.14) }
    static var lift: Animation? { curve(0.14) }
    /// Rows and cards that give way to one that moves.
    static var makeRoom: Animation? { curve(0.18) }
    /// The pill behind the chosen tab.
    static var slide: Animation? { curve(0.18) }
    /// The answer to a press.
    static var quick: Animation? { curve(0.08) }

    static let liftScale = 1.02
    static let liftTilt = 1.2
}

extension AnyTransition {
    static var pageEnter: AnyTransition {
        .asymmetric(insertion: .offset(y: 6).combined(with: .opacity), removal: .identity)
    }

    static var panel: AnyTransition { .offset(x: 24).combined(with: .opacity) }

    static var pop: AnyTransition {
        .scale(scale: 0.97).combined(with: .offset(y: -4)).combined(with: .opacity)
    }
}

/// The dot of an agent at work: it breathes, 1.8 s, and rests with movement off. The timeline stops by
/// itself while the window can't be seen.
struct LiveDot: View {
    var isStuck = false
    var size: CGFloat = 7

    var body: some View {
        if isStuck || !Motion.isOn {
            dot
        } else {
            TimelineView(.animation(minimumInterval: 0.1)) { time in
                let turn = time.date.timeIntervalSinceReferenceDate / 1.8 * 2 * Double.pi
                dot.opacity(0.675 + 0.325 * cos(turn))
            }
        }
    }

    private var dot: some View {
        Circle()
            .fill(isStuck ? AnyShapeStyle(Tone.inProgress) : AnyShapeStyle(.tint))
            .frame(width: size, height: size)
            .accessibilityHidden(true)
    }
}
