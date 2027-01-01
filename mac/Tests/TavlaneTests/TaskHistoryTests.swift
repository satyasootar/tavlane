import TavlaneCore
import XCTest
@testable import Tavlane

final class TaskHistoryTests: XCTestCase {
    @MainActor private func change(
        _ seq: Int64, _ field: String, _ old: String, _ new: String, by actor: String = "", at: Int64? = nil
    ) -> TaskChange {
        TaskChange(taskId: "a", at: at ?? seq * 100_000, field: field, oldValue: old, newValue: new, actor: actor, outcome: "", seq: seq)
    }

    @MainActor func testAClaimIsOneLineAndAnEntryIsSaidInWords() {
        let claim = change(3, "agent", "", "claude · Working", by: "claude", at: 500_000)
        let move = change(2, "status", "To Do", "In Progress", by: "claude", at: 500_100)
        let history = [claim, move, change(1, "created", "", "To Do")]
        XCTAssertEqual(TaskHistory.entries(history).map(\.seq), [3, 1])
        XCTAssertEqual(TaskHistory.move(ofClaim: claim, in: history)?.seq, 2)
        XCTAssertEqual(TaskHistory.says(claim), "took this")
        XCTAssertEqual(TaskHistory.says(history[2]), "made this task in To Do")
        XCTAssertEqual(TaskHistory.who(history[2]), "You")
        XCTAssertEqual(TaskHistory.says(change(4, "priority", "High", "")), "removed the priority")
    }

    @MainActor func testAMoveTakenBackWithinAMinuteDoesNotCount() {
        let history = [
            change(4, "status", "Done", "Review", at: 1_030_000), change(3, "status", "Review", "Done", at: 1_000_000),
            change(2, "status", "In Progress", "Review", by: "codex", at: 500_000), change(1, "created", "", "To Do", at: 1),
        ]
        XCTAssertEqual(TaskHistory.finished(history)?.actor, "codex")
    }

    @MainActor func testChecklistsAreCounted() {
        XCTAssertEqual(Checklist.says("- [ ] one\n- [x] two\ntext"), "1 of 2 checked")
        XCTAssertEqual(Checklist.says("  * [X] done\n+ [ ] next\n- [x]missing space"), "1 of 2 checked")
        XCTAssertNil(Checklist.says("- one"))
    }
}
