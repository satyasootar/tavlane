import Foundation
import TavlaneCore
@testable import Tavlane

enum Fixture {
    /// A task as the core writes one, with `fields` in place of the empty ones.
    static func task(_ id: String, _ fields: [String: Any] = [:]) -> TaskItem {
        var json: [String: Any] = [
            "id": id, "project_id": "p", "lane_id": "todo", "number": 1, "title": id, "notes": "", "how_to_test": "", "status": "todo",
            "priority": "none", "sort_order": 0, "created_at": 0, "label_ids": [String](), "kind": "task", "agent": "",
            "agent_session": "", "created_by": "", "completed_by": "",
        ]
        json.merge(fields) { $1 }
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        // A test's own data: a mistake in it should stop the test.
        return try! decoder.decode(TaskItem.self, from: JSONSerialization.data(withJSONObject: json))
    }

    @MainActor static func at(_ day: String, hour: Double = 10, _ body: () throws -> Void) rethrows {
        let before = Day.now
        defer { Day.now = before }
        let date = (Day.date(from: day) ?? .now).addingTimeInterval(hour * 3600)
        Day.now = { date }
        try body()
    }
}
