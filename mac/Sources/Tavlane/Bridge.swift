import Foundation
import TavlaneCore

/// The core's calls by name, the ones the Windows and Linux apps make (`core/src/ffi.rs`), for
/// everything the store has no typed method for: Home, the archive, images, canvases, prototypes, and
/// the hand-off text. Answers are read with `Codable`; the core's `snake_case` names become Swift's.
nonisolated extension ProjectStore {
    /// Arguments are plain JSON values: `String`, `Int`, `Double`, `Bool`, `NSNull`, arrays, and dictionaries.
    func call<T: Decodable>(_ method: String, _ arguments: [String: Any] = [:]) throws -> T {
        try CoreAnswer.read(callJson(method: method, arguments: CoreAnswer.text(arguments)))
    }

    /// For calls whose answer nobody reads.
    func run(_ method: String, _ arguments: [String: Any] = [:]) throws {
        let _: Ignored = try call(method, arguments)
    }

    /// A canvas call: the tools agents have, with the same rules.
    func canvas<T: Decodable>(_ tool: String, _ arguments: [String: Any]) throws -> T {
        try call("canvas", ["tool": tool, "args": arguments])
    }
}

/// Reads as any answer, `null` included.
nonisolated struct Ignored: Decodable {
    init(from decoder: any Decoder) throws {}
}

/// A refusal of the core, in its words.
nonisolated struct CoreCallError: LocalizedError {
    let kind: String
    let message: String

    var errorDescription: String? { message }
    /// The file itself could not be read or written, so nothing about the request was wrong.
    var isStorage: Bool { kind == "storage" }
    var isNotFound: Bool { kind == "not_found" }
}

nonisolated enum CoreAnswer {
    nonisolated private struct Refusal: Decodable {
        let kind: String
        let message: String
    }

    nonisolated private struct Envelope<T: Decodable>: Decodable {
        let value: T

        nonisolated private enum Keys: String, CodingKey {
            case ok, error
        }

        init(from decoder: any Decoder) throws {
            let answer = try decoder.container(keyedBy: Keys.self)
            if let refusal = try answer.decodeIfPresent(Refusal.self, forKey: .error) {
                throw CoreCallError(kind: refusal.kind, message: refusal.message)
            }
            value = try answer.decode(T.self, forKey: .ok)
        }
    }

    static func read<T: Decodable>(_ answer: String) throws -> T {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(Envelope<T>.self, from: Data(answer.utf8)).value
    }

    static func text(_ value: Any) -> String {
        guard JSONSerialization.isValidJSONObject(value),
              let data = try? JSONSerialization.data(withJSONObject: value)
        else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }
}

/// Any JSON, for parts that are kept or sent back as they came.
nonisolated enum JSONValue: Codable, Equatable {
    case null, bool(Bool), number(Double), string(String), array([JSONValue]), object([String: JSONValue])

    init(from decoder: any Decoder) throws {
        let value = try decoder.singleValueContainer()
        if value.decodeNil() {
            self = .null
        } else if let flag = try? value.decode(Bool.self) {
            self = .bool(flag)
        } else if let number = try? value.decode(Double.self) {
            self = .number(number)
        } else if let text = try? value.decode(String.self) {
            self = .string(text)
        } else if let list = try? value.decode([JSONValue].self) {
            self = .array(list)
        } else {
            self = .object(try value.decode([String: JSONValue].self))
        }
    }

    func encode(to encoder: any Encoder) throws {
        var value = encoder.singleValueContainer()
        switch self {
        case .null: try value.encodeNil()
        case .bool(let flag): try value.encode(flag)
        case .number(let number): try value.encode(number)
        case .string(let text): try value.encode(text)
        case .array(let list): try value.encode(list)
        case .object(let fields): try value.encode(fields)
        }
    }

    /// For `call`'s arguments.
    var plain: Any {
        switch self {
        case .null: NSNull()
        case .bool(let flag): flag
        case .number(let number): number == number.rounded() && abs(number) < 1e15 ? Int(number) as Any : number
        case .string(let text): text
        case .array(let list): list.map(\.plain)
        case .object(let fields): fields.mapValues(\.plain)
        }
    }

    var text: String? { if case .string(let text) = self { text } else { nil } }
}
