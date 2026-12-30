import Foundation
import TavlaneCore

/// Home across all projects as the core counts it in one read (`core/src/home.rs`). The sidebar's card
/// asks it too, for what comes next.
struct HomeData: Decodable {
    struct Waiting: Decodable {
        let task: TaskItem
        /// The agent that moved it to review, and when.
        let actor: String
        let at: Int64
    }

    struct Working: Decodable {
        let task: TaskItem
        let claimedAt: Int64?
    }

    enum Reason: String, Decodable {
        case late, due, review
    }

    struct Today: Decodable {
        let reason: Reason
        let task: TaskItem
    }

    enum Kind: String, Decodable {
        case task, diagram, prototype
    }

    struct Recent: Decodable {
        let kind: Kind
        let id: String
        /// `WEB-12`, `WEB-C1`, `WEB-P3`.
        let key: String
        let projectId: String
        let title: String
        let change: String
        let at: Int64
        let actor: String
        let task: TaskItem?
    }

    struct ProjectNumbers: Decodable {
        let projectId: String
        let open: Int
        let done: Int
        let late: Int
        let nextDue: String?
        let upNext: TaskItem?
    }

    var waiting: [Waiting] = []
    var working: [Working] = []
    var today: [Today] = []
    var upNext: [TaskItem] = []
    var recent: [Recent] = []
    var projects: [ProjectNumbers] = []
}

extension AppModel {
    /// Read once and kept until the store's data or the day changes.
    var home: HomeData {
        // Both are watched, so a view that shows any of this is drawn again with them.
        _ = tasks
        let stamp = "\(storeRevision) \(taskRevision) \(Day.today)"
        if let kept = homeKept, kept.stamp == stamp { return kept.data }
        let started = Calendar.current.startOfDay(for: .now).timeIntervalSince1970
        let data: HomeData = (try? store.call(
            "home", ["today": Day.today, "today_started": Int(started * 1000)])) ?? HomeData()
        homeKept = (stamp, data)
        return data
    }

    /// How many design pages a project has.
    func designCount(forProject projectID: String) -> Int {
        struct Count: Decodable { let canvases: Int }
        _ = storeRevision
        if designCountsKept?.revision != storeRevision {
            let counts: [String: Count] = (try? store.canvas("canvas_counts", [:])) ?? [:]
            designCountsKept = (storeRevision, counts.mapValues(\.canvases))
        }
        return designCountsKept?.counts[projectID] ?? 0
    }
}
