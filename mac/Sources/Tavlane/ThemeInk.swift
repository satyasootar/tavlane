import AppKit
import SwiftUI

/// What is read on what: the same arithmetic, and tests, as `SpaceTheme` in the Windows app's `Basics.cs`.
extension SpaceTheme {
    /// How much of the gradient's strength is drawn over the base.
    static let gradientShare = 0.75

    /// Off means off: under 10 the gradient fades to nothing, and from 10 up it is what it always was.
    func strength(isDark: Bool) -> Double {
        (0.25 + 0.55 * intensity) * (isDark ? 0.8 : 1) * min(1, intensity / 0.1)
    }

    private func ground(under: RGB) -> RGB {
        under.mixed(with: RGB(base), by: baseOpacity)
    }

    /// The colors small text in the sidebar can lie on: each stop over the base, and the same under a
    /// white card of opacity `card`.
    func grounds(isDark: Bool, under: RGB, card: Double = 0) -> [RGB] {
        let share = strength(isDark: isDark) * Self.gradientShare * fit(isDark: isDark, under: under, card: card)
        return stops.flatMap { stop in
            let tinted = ground(under: under).mixed(with: RGB(stop), by: share)
            return card > 0 ? [tinted, tinted.mixed(with: .white, by: card)] : [tinted]
        }
    }

    /// The part of the gradient that is drawn: less than all of it where a color is so strong that even
    /// full black ink (white on a dark sidebar) would not read on it at 4.5 to 1.
    func fit(isDark: Bool, under: RGB, card: Double = 0) -> Double {
        let ink = isDark ? RGB.white : .black
        let ground = ground(under: under)
        let strength = strength(isDark: isDark) * Self.gradientShare
        let colors = stops.map { RGB($0) }
        func reads(_ part: Double) -> Bool {
            colors.allSatisfy { stop in
                let tinted = ground.mixed(with: stop, by: strength * part)
                return ink.contrast(tinted) >= 4.5
                    && (card <= 0 || ink.contrast(tinted.mixed(with: .white, by: card)) >= 4.5)
            }
        }
        var part = 1.0
        while part > 0, !reads(part) { part = max(0, part - 0.02) }
        return part
    }

    /// The opacity, `least` or more, at which black ink (white on a dark sidebar) reads at 4.5 to 1 on
    /// every one of `grounds`.
    func inkOpacity(isDark: Bool, least: Double, under: RGB, card: Double = 0) -> Double {
        let ink = isDark ? RGB.white : .black
        var opacity = least
        for ground in grounds(isDark: isDark, under: under, card: card) {
            while opacity < 1, ground.mixed(with: ink, by: opacity).contrast(ground) < 4.5 { opacity = min(1, opacity + 0.01) }
        }
        return opacity
    }

    /// `color` (the red of a late count) moved towards the ink only as far as it takes to read at 4.5 to 1.
    func reading(_ color: RGB, isDark: Bool, under: RGB, card: Double = 0) -> RGB {
        let grounds = grounds(isDark: isDark, under: under, card: card)
        var part = 0.0
        func at(_ part: Double) -> RGB { color.mixed(with: isDark ? .white : .black, by: part) }
        while part < 1, grounds.contains(where: { at(part).contrast($0) < 4.5 }) { part = min(1, part + 0.05) }
        return at(part)
    }

    /// The window's own color, what shows through a base that isn't opaque.
    static func under(isDark: Bool) -> RGB { RGB(hex: isDark ? "#101010" : "#F6F6F4") }

    /// The sidebar's inks over this theme.
    func ink(isDark: Bool) -> SidebarInk {
        let under = Self.under(isDark: isDark)
        // The card is white: at 50 percent on a light sidebar, where it only helps, at 8 on a dark one.
        let card = isDark ? 0.08 : 0
        let color: Color = isDark ? .white : .black
        func ink(_ least: Double) -> Color {
            color.opacity(inkOpacity(isDark: isDark, least: least, under: under, card: card))
        }
        return SidebarInk(
            title: ink(0.90), text: ink(0.68), faint: ink(0.56), hover: color.opacity(0.06), selected: color.opacity(0.10),
            line: color.opacity(0.10), edge: color.opacity(0.20), card: .white.opacity(isDark ? 0.08 : 0.50),
            late: reading(RGB(hex: isDark ? "#FF8A80" : "#C2362F"), isDark: isDark, under: under, card: card).color)
    }
}

/// An opaque sRGB color, for arithmetic.
struct RGB: Equatable {
    var red: Double
    var green: Double
    var blue: Double

    static let white = RGB(red: 1, green: 1, blue: 1)
    static let black = RGB(red: 0, green: 0, blue: 0)

    init(red: Double, green: Double, blue: Double) {
        (self.red, self.green, self.blue) = (red, green, blue)
    }

    init(hex: String) {
        let value = UInt32(hex.dropFirst(), radix: 16) ?? 0
        self.init(red: Double(value >> 16 & 0xFF) / 255, green: Double(value >> 8 & 0xFF) / 255, blue: Double(value & 0xFF) / 255)
    }

    init(_ color: Color) {
        let color = NSColor(color).usingColorSpace(.sRGB) ?? NSColor(srgbRed: 0.5, green: 0.5, blue: 0.5, alpha: 1)
        self.init(red: color.redComponent, green: color.greenComponent, blue: color.blueComponent)
    }

    var color: Color { Color(.sRGB, red: red, green: green, blue: blue) }

    func mixed(with other: RGB, by part: Double) -> RGB {
        let part = part.clamped(to: 0...1)
        return RGB(
            red: red + (other.red - red) * part, green: green + (other.green - green) * part,
            blue: blue + (other.blue - blue) * part)
    }

    private var luminance: Double {
        func linear(_ part: Double) -> Double { part <= 0.03928 ? part / 12.92 : pow((part + 0.055) / 1.055, 2.4) }
        return 0.2126 * linear(red) + 0.7152 * linear(green) + 0.0722 * linear(blue)
    }

    /// The contrast of WCAG 2, from 1 (the same) to 21; small text needs 4.5.
    func contrast(_ other: RGB) -> Double {
        let (one, two) = (luminance, other.luminance)
        return (max(one, two) + 0.05) / (min(one, two) + 0.05)
    }
}
