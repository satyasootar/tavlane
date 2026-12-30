import SwiftUI
import TavlaneCore
import XCTest
@testable import Tavlane

/// The sidebar's text over a project theme, by the rules and tests of the Windows app (`SidebarInkTests`).
final class ThemeInkTests: XCTestCase {
    @MainActor private func theme(_ hexes: [String], _ intensity: Double, mode: ThemeMode = .auto) -> SpaceTheme {
        SpaceTheme(colors: hexes.map { RGB(hex: $0).color }, mode: mode, intensity: intensity, grain: 0)
    }

    @MainActor func testEveryLineReadsOnTheBrightColorsAtFullStrength() {
        for hex in ["#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F"] {
            for isDark in [false, true] {
                let theme = theme([hex], 1)
                let under = SpaceTheme.under(isDark: isDark)
                let card = isDark ? 0.08 : 0
                let opacity = theme.inkOpacity(isDark: isDark, least: 0.56, under: under, card: card)
                let late = theme.reading(RGB(hex: isDark ? "#FF8A80" : "#C2362F"), isDark: isDark, under: under, card: card)
                for ground in theme.grounds(isDark: isDark, under: under, card: card) {
                    let ink = ground.mixed(with: isDark ? .white : .black, by: opacity)
                    XCTAssertGreaterThanOrEqual(ink.contrast(ground), 4.5, "\(hex) dark \(isDark)")
                    XCTAssertGreaterThanOrEqual(late.contrast(ground), 4.5, "late on \(hex) dark \(isDark)")
                }
            }
        }
    }

    @MainActor func testAStrengthOfZeroDrawsNoGradientAndTenOrMoreIsUnchanged() {
        XCTAssertEqual(theme(["#0078D4"], 0).strength(isDark: false), 0)
        XCTAssertEqual(theme(["#0078D4"], 0.05).strength(isDark: false), (0.25 + 0.55 * 0.05) * 0.5, accuracy: 0.000001)
        for intensity in [0.1, 0.45, 1] {
            XCTAssertEqual(theme(["#0078D4"], intensity).strength(isDark: false), 0.25 + 0.55 * intensity, accuracy: 0.000001)
        }
        // A color no ink reads on is drawn weaker; one that reads is drawn whole.
        XCTAssertLessThan(theme(["#FFFF00"], 1, mode: .dark).fit(isDark: true, under: RGB(hex: "#202020")), 1)
        XCTAssertEqual(theme(["#0078D4"], 0.45).fit(isDark: false, under: RGB(hex: "#F3F3F3")), 1)
    }
}
