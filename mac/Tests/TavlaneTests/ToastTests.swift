import XCTest
@testable import Tavlane

/// Which message shows, by the rules of the Windows app's `ToastQueue`.
final class ToastTests: XCTestCase {
    @MainActor func testOneShowsAtATime() {
        let queue = ToastQueue()
        queue.show(Toast(id: "moved", title: "Moved"))
        queue.show(Toast(id: "archived", title: "Archived"))
        XCTAssertEqual(queue.current?.id, "archived")
        XCTAssertFalse(queue.has("moved"))
        // News from an agent waits; an error waits too and is there after it.
        queue.show(Toast(id: "agent", title: "Added", look: .agent))
        queue.show(Toast(id: "error", title: "Failed", look: .error, stays: 0))
        XCTAssertEqual(queue.current?.id, "archived")
        queue.dismiss("archived")
        XCTAssertEqual(queue.current?.id, "agent")
        queue.dismiss("agent")
        XCTAssertEqual(queue.current?.id, "error")
        // What the user does next shows in front of the error, which comes back.
        queue.show(Toast(id: "moved", title: "Moved"))
        XCTAssertEqual(queue.current?.id, "moved")
        queue.dismiss("moved")
        XCTAssertEqual(queue.current?.id, "error")
        queue.show(Toast(id: "error", title: "Failed again", look: .error, stays: 0))
        XCTAssertEqual(queue.current?.title, "Failed again")
        queue.dismiss("error")
        XCTAssertNil(queue.current)
    }
}
