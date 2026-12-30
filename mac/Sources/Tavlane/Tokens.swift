import AppKit
import SwiftUI

/// The app's colors, each a light and a dark value, both opaque: the same table as `Theme.cs` and
/// `theme.rs`, changed together. A page asks this table and never writes a color itself. Labels and
/// projects keep their palette (`Palette`), code its own shades (`SyntaxHighlighter`).
/// The accent is not here: it is `.tint`, which `Themed` sets (see `Accent`).
enum Tone {
    // Surfaces.
    static let window = pair(0xF6F6F4, 0x101010, .windowBackgroundColor)
    static let page = pair(0xFFFFFF, 0x181817, .windowBackgroundColor)
    static let raised = pair(0xFFFFFF, 0x212120, .windowBackgroundColor)
    static let sunk = pair(0xFAFAF9, 0x141413, .windowBackgroundColor)
    static let hover = pair(0xF1F1EF, 0x222221, .controlColor)
    static let selected = pair(0xE8E8E5, 0x2B2B29, .controlColor)
    // Lines.
    static let line = pair(0xE9E9E6, 0x292927, .labelColor)
    static let strongLine = pair(0xD6D6D2, 0x3B3B38, .labelColor)
    // Text.
    static let text = pair(0x1B1B19, 0xEDEDEA, .labelColor)
    static let text2 = pair(0x585853, 0xB3B3AD, .labelColor)
    static let text3 = pair(0x6D6D67, 0x94948D, .secondaryLabelColor)
    // Meaning, always beside a word or an icon.
    static let late = pair(0xC2362F, 0xFF8A80, .labelColor)
    static let inProgress = pair(0xB85A12, 0xF0A063, .labelColor)
    static let today = pair(0x8A5B00, 0xE5BD62, .labelColor)
    static let done = pair(0x2B7A4B, 0x74CC95, .labelColor)
    static let review = pair(0x0C7480, 0x62C6D2, .labelColor)
    static let pink = pair(0xB2357C, 0xEE8DC0, .labelColor)
    static let violet = pair(0x6B4FC0, 0xB7A3FA, .labelColor)
    /// The blue of a label, whatever the accent is.
    static let blue = pair(Accent.light, Accent.dark, .labelColor)
    /// A primary button under the pointer: the ink, a little towards the page.
    static let textHover = pair(0x363634, 0xD3D3D1, .labelColor)
    /// What dims the window behind a dialog or the search.
    static let scrim = Color(nsColor: dynamic(light: rgb(0x1B1B19, 0.22), dark: NSColor(white: 0, alpha: 0.5)))

    private static func pair(_ light: UInt32, _ dark: UInt32, _ system: NSColor) -> Color {
        Color(nsColor: ns(light, dark, system))
    }

    /// The same for AppKit's own drawing. With Increase contrast on it is the system color named with it.
    nonisolated static func ns(_ light: UInt32, _ dark: UInt32, _ system: NSColor) -> NSColor {
        dynamic(light: rgb(light), dark: rgb(dark), highContrast: system)
    }

    /// AppKit asks for the color when it draws, on any thread, so none of this belongs to the main actor.
    nonisolated static func dynamic(light: NSColor, dark: NSColor, highContrast: NSColor? = nil) -> NSColor {
        NSColor(name: nil) { appearance in
            switch appearance.bestMatch(from: [
                .aqua, .darkAqua, .accessibilityHighContrastAqua, .accessibilityHighContrastDarkAqua,
            ]) {
            case .accessibilityHighContrastAqua: highContrast ?? light
            case .accessibilityHighContrastDarkAqua: highContrast ?? dark
            case .darkAqua: dark
            default: light
            }
        }
    }

    nonisolated static func rgb(_ value: UInt32, _ alpha: CGFloat = 1) -> NSColor {
        NSColor(
            srgbRed: CGFloat(value >> 16 & 0xFF) / 255, green: CGFloat(value >> 8 & 0xFF) / 255,
            blue: CGFloat(value & 0xFF) / 255, alpha: alpha)
    }
}

/// The accent marks what is chosen, the focus, and live agent work; it is never a button's fill. It is
/// the open project's color unless Settings say otherwise, brought to 4.5 to 1 on the page.
@Observable
final class Accent {
    static let light: UInt32 = 0x2C5BDB
    static let dark: UInt32 = 0x8CABFF
    static let shared = Accent()

    /// The open project's color: the first of its theme, else its own. The window keeps it up to date.
    var project: NSColor?

    func color(for choice: AccentChoice) -> Color {
        let chosen: NSColor? = switch choice {
        case .project: project
        case .system: .controlAccentColor
        default: choice.color.map { NSColor($0) }
        }
        guard let chosen = chosen?.usingColorSpace(.sRGB) else { return Tone.blue }
        return Color(nsColor: Tone.dynamic(
            light: Self.readable(chosen, onDark: false), dark: Self.readable(chosen, onDark: true)))
    }

    /// The accent as it is now, for AppKit's own drawing.
    static var current: NSColor {
        NSColor(shared.color(for: Launch.defaults.choice(SettingKey.accent, default: AccentChoice.project)))
    }

    /// `color` moved towards black, or white on the dark page, just far enough to read at 4.5 to 1.
    static func readable(_ color: NSColor, onDark: Bool) -> NSColor {
        let ground = luminance(onDark ? Tone.rgb(0x181817) : .white)
        var color = color
        for _ in 0..<20 where contrast(luminance(color), ground) < 4.5 {
            color = color.blended(withFraction: 0.08, of: onDark ? .white : .black) ?? color
        }
        return color
    }

    static func contrast(_ one: CGFloat, _ other: CGFloat) -> CGFloat {
        (max(one, other) + 0.05) / (min(one, other) + 0.05)
    }

    static func luminance(_ color: NSColor) -> CGFloat {
        guard let color = color.usingColorSpace(.sRGB) else { return 0 }
        func linear(_ value: CGFloat) -> CGFloat {
            value <= 0.03928 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
        }
        return 0.2126 * linear(color.redComponent) + 0.7152 * linear(color.greenComponent)
            + 0.0722 * linear(color.blueComponent)
    }
}

/// Text sizes: the only ones a page uses.
enum Typo {
    /// The one page title, 26/34.
    static let title = Font.system(size: 26, weight: .semibold)
    /// A panel's or dialog's title, 20/28.
    static let subtitle = Font.system(size: 20, weight: .semibold)
    /// A section's title, 14/20.
    static let strong = Font.system(size: 14, weight: .semibold)
    /// Text to read, 14/23 with `lineSpacing(6)`.
    static let reading = Font.system(size: 14)
    /// Everything else.
    static let text = Font.system(size: 13)
    static let textMedium = Font.system(size: 13, weight: .medium)
    static let textStrong = Font.system(size: 13, weight: .semibold)
    /// Ids, dates, and counts; numbers of one width.
    static let small = Font.system(size: 12).monospacedDigit()
    static let code = Font.system(size: 12, design: .monospaced)
}

extension View {
    /// A flat card: Raised, a Line edge, 8 pt corners, no shadow.
    func card(padding: CGFloat = 0) -> some View {
        self.padding(padding).surface(Tone.raised, edge: Tone.line, corner: 8)
    }

    /// A fill with an edge, both inside the corners.
    func surface(_ fill: Color, edge: Color? = nil, corner: CGFloat = 6) -> some View {
        let shape = RoundedRectangle(cornerRadius: corner, style: .continuous)
        return background(shape.fill(fill)).overlay { if let edge { shape.strokeBorder(edge) } }
    }

    /// What lies over the page: popovers drawn in the window, dialogs, and messages.
    func overlaySurface(corner: CGFloat = 10) -> some View {
        surface(Tone.raised, edge: Tone.strongLine, corner: corner)
            .shadow(color: .black.opacity(0.14), radius: 16, y: 6)
    }

    /// The frame of a text field. The accent shows where the keyboard is.
    func fieldFrame(isFocused: Bool = false) -> some View {
        let shape = RoundedRectangle(cornerRadius: 6, style: .continuous)
        return background(shape.fill(Tone.raised))
            .overlay { shape.strokeBorder(isFocused ? AnyShapeStyle(.tint) : AnyShapeStyle(Tone.strongLine)) }
    }

    /// The bar on top of a page, 48 pt, with a line under it.
    func pageBar() -> some View {
        frame(height: 48)
            .padding(.horizontal, 16)
            .frame(maxWidth: .infinity)
            .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }

    func title() -> some View { font(Typo.title).tracking(-0.4) }
    func subtitle() -> some View { font(Typo.subtitle).tracking(-0.2) }
    func reading() -> some View { font(Typo.reading).lineSpacing(6) }
}

// MARK: Controls

enum ButtonKind {
    /// The one main action of a view: ink.
    case primary
    /// Raised with an edge: what a plain button is.
    case second
    /// No edge until the pointer is on it.
    case quiet
    /// Deletes: the button that names the result.
    case danger
}

/// Every button of the app: 28 pt high, 6 pt corners, 9 pt at the sides. `icon` makes it a square.
struct ControlButtonStyle: ButtonStyle {
    var kind: ButtonKind = .second
    var icon = false
    /// The fill of a toggle or tab that is on.
    var isOn = false

    func makeBody(configuration: Configuration) -> some View {
        ControlFace(kind: kind, icon: icon, isOn: isOn, isPressed: configuration.isPressed) { configuration.label }
    }
}

private struct ControlFace<Label: View>: View {
    let kind: ButtonKind
    let icon: Bool
    let isOn: Bool
    let isPressed: Bool
    @ViewBuilder let label: () -> Label
    @Environment(\.controlSize) private var controlSize
    @Environment(\.isEnabled) private var isEnabled
    @AppStorage(SettingKey.interfaceStyle) private var interface: SurfaceStyle = .solid
    @ViewState private var isHovered = false

    private var height: CGFloat { controlSize == .small || controlSize == .mini ? 24 : 28 }

    private var ink: Color {
        switch kind {
        case .primary: Tone.page
        case .second: Tone.text
        case .quiet: isOn || isHovered ? Tone.text : Tone.text2
        case .danger: .white
        }
    }

    private var fill: Color {
        switch kind {
        case .primary: isHovered ? Tone.textHover : Tone.text
        case .second: isPressed || isOn ? Tone.selected : isHovered ? Tone.hover : Tone.raised
        case .quiet: isPressed || isOn ? Tone.selected : isHovered ? Tone.hover : .clear
        case .danger: Color(nsColor: Tone.rgb(isHovered ? 0xAC2F29 : 0xC2362F))
        }
    }

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 6, style: .continuous)
        label()
            .labelStyle(ControlLabelStyle())
            .font(kind == .primary || kind == .danger ? Typo.textStrong : Typo.text)
            .lineLimit(1)
            .foregroundStyle(ink)
            .padding(.horizontal, icon ? 0 : 9)
            .frame(minWidth: icon ? height : nil, minHeight: height, maxHeight: height)
            .background {
                if interface == .glass && kind == .second {
                    Color.clear.liquidGlass(in: shape, interactive: true, isPressed: isPressed, style: .glass)
                } else {
                    shape.fill(fill)
                }
            }
            .overlay { if kind == .second { shape.strokeBorder(Tone.strongLine) } }
            .contentShape(shape)
            .opacity(isEnabled ? 1 : 0.4)
            .scaleEffect(isPressed ? 0.97 : 1)
            .animation(Motion.quick, value: isPressed)
            .onHover { isHovered = $0 }
    }
}

/// 6 pt between a control's icon and its word.
struct ControlLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 6) {
            configuration.icon.font(.system(size: 12, weight: .medium))
            configuration.title
        }
    }
}

extension View {
    func control(_ kind: ButtonKind = .second, isOn: Bool = false) -> some View {
        buttonStyle(ControlButtonStyle(kind: kind, isOn: isOn))
    }

    /// The same for a button that is only an icon; `help` is its name for a screen reader too, and has
    /// the shortcut.
    func iconControl(_ help: String, isOn: Bool = false) -> some View {
        buttonStyle(ControlButtonStyle(kind: .quiet, icon: true, isOn: isOn)).help(help).accessibilityLabel(help)
    }

    /// A menu that looks like one of these buttons.
    func menuControl(_ kind: ButtonKind = .second, icon: Bool = false) -> some View {
        menuStyle(.button)
            .buttonStyle(ControlButtonStyle(kind: kind, icon: icon))
            .menuIndicator(.hidden)
            .fixedSize()
    }
}
