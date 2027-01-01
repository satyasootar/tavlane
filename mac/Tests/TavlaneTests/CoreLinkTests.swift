import TavlaneCore
import XCTest
@testable import Tavlane

final class CoreLinkTests: XCTestCase {
    // Exercise real UniFFI and SQLite calls from the XCTest bundle. A link-only
    // fixture could pass even if archive visibility broke the callable boundary.
    func testStoreRoundTrip() throws {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "SQLite link check")
        XCTAssertEqual(try store.projects(includeArchived: false).map(\.id), [project.id])
        let lane = try XCTUnwrap(store.lanes(projectId: project.id).first)
        var task = try store.createTask(laneId: lane.id, title: "Before", atTop: false)
        task.title = "After"
        _ = try store.updateTask(task: task)
        XCTAssertEqual(try store.tasks(projectId: project.id).map(\.title), ["After"])
    }

    // The calls the store has no typed method for go through one door, and refusals keep their words.
    @MainActor func testCallsByName() throws {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "By name")
        struct Page: Decodable { let id: String; let name: String }
        let page: Page = try store.canvas("create_canvas", ["project": project.key, "name": "Flow"])
        XCTAssertEqual(page.name, "Flow")
        XCTAssertThrowsError(try store.canvas("get_canvas", ["canvas": "NONE-C9"]) as Page) { error in
            XCTAssertFalse(error.userMessage.isEmpty)
        }
    }
}
