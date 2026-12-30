import XCTest
@testable import Tavlane

/// New project and Project settings, with the cases of the Windows and Linux apps.
@MainActor
final class ProjectStartTests: XCTestCase {
    func testANewProjectTakesItsNameFromTheFolder() {
        for (folder, name) in [
            ("/Users/ada/field-notes", "Field notes"), ("/Users/ada/my_app.site/", "My app site"), ("/Users/ada/Tavlane", "Tavlane"), ("/", ""),
        ] {
            XCTAssertEqual(ProjectStart.name(of: folder), name, folder)
        }
        XCTAssertEqual(ProjectStart.full(" ~/code ", home: "/Users/ada"), "/Users/ada/code")
        XCTAssertEqual(ProjectStart.full("/code", home: "/Users/ada"), "/code")
    }

    func testAReadmeGivesItsFirstParagraph() {
        let readme = "# Field Notes\n\n[![Build](badge.svg)](ci)\n<img src=\"a.png\">\n\nNotes from the garden,\nkept in one place.\n\n## Install\n"
        XCTAssertEqual(ProjectStart.firstLines(readme), "Notes from the garden,\nkept in one place.")
        XCTAssertEqual(ProjectStart.firstLines("# Only a title\r\n"), "")
        let cut = ProjectStart.firstLines(Array(repeating: "word", count: 400).joined(separator: " "))
        XCTAssertTrue(cut.hasSuffix("word…") && cut.count <= 601)
    }

    func testAnAgentsWorkReadsAsASentence() {
        func says(_ tasks: Int, _ finished: Int, _ working: Int, _ waiting: Int) -> String {
            ProjectAgent(actor: "claude", tasks: tasks, finished: finished, working: working, waiting: waiting, at: 0).worked
        }
        XCTAssertEqual(says(12, 9, 1, 2), "9 tasks finished, 1 in progress, 2 wait for you")
        XCTAssertEqual(says(1, 0, 0, 1), "1 task waits for you")
        XCTAssertEqual(says(3, 0, 0, 0), "3 tasks changed")
    }
}
