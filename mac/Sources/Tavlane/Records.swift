import TavlaneCore

// The core's records as `ProjectStore.call` reads them from JSON (`Bridge.swift`). UniFFI makes the types;
// the names in the JSON are the ones serde writes (`core/src/model.rs`).

private nonisolated func named<T>(_ names: [String: T], _ decoder: any Decoder) throws -> T {
    let name = try decoder.singleValueContainer().decode(String.self)
    guard let value = names[name] else {
        throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "Unknown value '\(name)'."))
    }
    return value
}

nonisolated extension TaskStatus: Decodable {
    public init(from decoder: any Decoder) throws {
        self = try named(["backlog": .backlog, "todo": .todo, "doing": .doing, "done": .done], decoder)
    }
}

nonisolated extension Priority: Decodable {
    public init(from decoder: any Decoder) throws {
        self = try named(["none": .noPriority, "low": .low, "medium": .medium, "high": .high, "urgent": .urgent], decoder)
    }
}

nonisolated extension TaskKind: Decodable {
    public init(from decoder: any Decoder) throws {
        self = try named(["task": .task, "bug": .bug, "feature": .feature, "improvement": .improvement], decoder)
    }
}

nonisolated extension AgentSession: Decodable {
    public init(from decoder: any Decoder) throws {
        self = try named(["": .none, "working": .working, "blocked": .blocked, "idle": .idle], decoder)
    }
}

nonisolated extension ThemeMode: Decodable {
    public init(from decoder: any Decoder) throws {
        self = try named(["auto": .auto, "light": .light, "dark": .dark], decoder)
    }
}

nonisolated extension TaskItem: Decodable {
    private nonisolated enum Key: String, CodingKey {
        case id, projectId, laneId, number, title, notes, howToTest, status, priority, dueDate, startDate, sortOrder
        case createdAt, completedAt, commitId, commitDate, labelIds, kind, cycleId, moduleId, archivedAt, agent
        case agentSession, createdBy, completedBy
    }

    public init(from decoder: any Decoder) throws {
        let from = try decoder.container(keyedBy: Key.self)
        self.init(
            id: try from.decode(String.self, forKey: .id),
            projectId: try from.decode(String.self, forKey: .projectId),
            laneId: try from.decode(String.self, forKey: .laneId),
            number: try from.decode(Int64.self, forKey: .number),
            title: try from.decode(String.self, forKey: .title),
            notes: try from.decode(String.self, forKey: .notes),
            howToTest: try from.decode(String.self, forKey: .howToTest),
            status: try from.decode(TaskStatus.self, forKey: .status),
            priority: try from.decode(Priority.self, forKey: .priority),
            dueDate: try from.decodeIfPresent(String.self, forKey: .dueDate),
            startDate: try from.decodeIfPresent(String.self, forKey: .startDate),
            sortOrder: try from.decode(Int64.self, forKey: .sortOrder),
            createdAt: try from.decode(Int64.self, forKey: .createdAt),
            completedAt: try from.decodeIfPresent(Int64.self, forKey: .completedAt),
            commitId: try from.decodeIfPresent(String.self, forKey: .commitId),
            commitDate: try from.decodeIfPresent(String.self, forKey: .commitDate),
            labelIds: try from.decode([String].self, forKey: .labelIds),
            kind: try from.decode(TaskKind.self, forKey: .kind),
            cycleId: try from.decodeIfPresent(String.self, forKey: .cycleId),
            moduleId: try from.decodeIfPresent(String.self, forKey: .moduleId),
            archivedAt: try from.decodeIfPresent(Int64.self, forKey: .archivedAt),
            agent: try from.decode(String.self, forKey: .agent),
            agentSession: try from.decode(AgentSession.self, forKey: .agentSession),
            // Never in an answer: only the session that claimed a task knows its key.
            agentClaim: "",
            createdBy: try from.decode(String.self, forKey: .createdBy),
            completedBy: try from.decode(String.self, forKey: .completedBy)
        )
    }
}

nonisolated extension Project: Decodable {
    private nonisolated enum Key: String, CodingKey {
        case id, name, notes, archived, sortOrder, createdAt, key, icon, color, themeColors, themeMode, themeIntensity, themeGrain
    }

    public init(from decoder: any Decoder) throws {
        let from = try decoder.container(keyedBy: Key.self)
        self.init(
            id: try from.decode(String.self, forKey: .id),
            name: try from.decode(String.self, forKey: .name),
            notes: try from.decode(String.self, forKey: .notes),
            archived: try from.decode(Bool.self, forKey: .archived),
            sortOrder: try from.decode(Int64.self, forKey: .sortOrder),
            createdAt: try from.decode(Int64.self, forKey: .createdAt),
            key: try from.decode(String.self, forKey: .key),
            icon: try from.decode(String.self, forKey: .icon),
            color: try from.decode(String.self, forKey: .color),
            themeColors: try from.decode([String].self, forKey: .themeColors),
            themeMode: try from.decode(ThemeMode.self, forKey: .themeMode),
            themeIntensity: try from.decode(Int64.self, forKey: .themeIntensity),
            themeGrain: try from.decode(Int64.self, forKey: .themeGrain)
        )
    }
}
