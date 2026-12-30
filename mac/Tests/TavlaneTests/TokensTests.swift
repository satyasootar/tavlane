import AppKit
import XCTest
@testable import Tavlane

/// The accent reads at 4.5 to 1 on the page of either look, whatever color a project has.
final class TokensTests: XCTestCase {
    @MainActor func testAnyProjectColorReadsOnThePage() {
        for value: UInt32 in [0xFFFF00, 0x000000, 0xFFFFFF, 0x808080, 0xFF3B30, 0x0A0A40] {
            for onDark in [false, true] {
                let ground = Accent.luminance(onDark ? Tone.rgb(0x181817) : .white)
                let color = Accent.readable(Tone.rgb(value), onDark: onDark)
                XCTAssertGreaterThanOrEqual(Accent.contrast(Accent.luminance(color), ground), 4.5)
            }
        }
        // One that reads already stays as it is.
        XCTAssertEqual(Accent.readable(Tone.rgb(Accent.light), onDark: false), Tone.rgb(Accent.light))
    }
}
