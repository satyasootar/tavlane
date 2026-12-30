import TavlaneCore
import XCTest
@testable import Tavlane

/// The rules of ⌘K, with the cases of the Windows app (`PaletteSearchTests.cs`).
@MainActor
final class PaletteSearchTests: XCTestCase {
    private func rank(_ text: String, _ title: String, notes: String = "") -> Int? {
        SearchRank.of(text, text.split(separator: " ").map(String.init), title, id: "WEB-7",
                      narrows: { "website".contains($0) }, elsewhere: { notes.contains($0) })
    }

    func testItRanksAsTheCoreDoes() {
        for (text, expected) in [
            ("web-7", SearchRank.exact), ("write", SearchRank.starts), ("page about", SearchRank.wordStarts), ("bout", SearchRank.inTitle),
            ("about team", SearchRank.elsewhere),
            // The project only narrows: another word has to hit the task.
            ("website about", SearchRank.wordStarts), ("website", nil), ("about nothing", nil),
        ] as [(String, Int?)] {
            XCTAssertEqual(rank(text, "Write the About page", notes: "Who is on the team"), expected, text)
        }
    }

    func testItFindsAnyScriptAndMarksWhatMatched() {
        XCTAssertEqual(rank("töne", "Schöne Töne"), SearchRank.wordStarts)
        XCTAssertEqual(rank("東京", "新しい東京の章"), SearchRank.inTitle)
        XCTAssertEqual(rank("लिखो", "अध्याय लिखो"), SearchRank.wordStarts)
        let pieces = SearchRank.pieces("Write the About page", ["abo"])
        XCTAssertEqual(pieces.map(\.text), ["Write the ", "Abo", "ut page"])
        XCTAssertEqual(pieces.map(\.matched), [false, true, false])
        XCTAssertEqual(SearchRank.pieces("Write", []).map(\.text), ["Write"])
    }
}
