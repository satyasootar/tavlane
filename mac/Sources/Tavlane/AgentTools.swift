import Foundation

/// A tool agents run in: the set-up it needs, and whether its own settings have the `tavlane` server. The rules of
/// `linux/src/agents.rs`, with its tests: change both.
nonisolated struct AgentTool: Identifiable, Sendable {
    let id: String
    let name: String
    let help: String
    /// Its settings file: a variable that says which folder, that folder under the home folder, and the file.
    let file: (variable: String, folder: String, name: String)

    private static let once = "Run it once in a terminal."

    static let all = [
        AgentTool(id: "claude", name: "Claude Code", help: once, file: ("CLAUDE_CONFIG_DIR", "", ".claude.json")),
        AgentTool(id: "codex", name: "Codex", help: once, file: ("CODEX_HOME", ".codex", "config.toml")),
        AgentTool(id: "gemini", name: "Gemini CLI", help: once, file: ("", ".gemini", "settings.json")),
        AgentTool(id: "antigravity", name: "Antigravity", help: "Paste it into .gemini/config/mcp_config.json in your home folder.",
                  file: ("", ".gemini/config", "mcp_config.json")),
        AgentTool(id: "cursor", name: "Cursor and others", help: "Paste it into the tool's mcp.json.", file: ("", ".cursor", "mcp.json")),
        AgentTool(id: "vscode", name: "VS Code", help: "Run MCP: Open User Configuration in VS Code and paste it there.",
                  file: ("", "Library/Application Support/Code/User", "mcp.json")),
        AgentTool(id: "copilot", name: "Copilot CLI", help: once, file: ("", ".copilot", "mcp-config.json")),
        AgentTool(id: "windsurf", name: "Windsurf", help: "Paste it into .codeium/windsurf/mcp_config.json in your home folder.",
                  file: ("", ".codeium/windsurf", "mcp_config.json")),
        AgentTool(id: "opencode", name: "OpenCode", help: "Paste it into opencode.json or opencode.jsonc in .config/opencode in your home folder.",
                  file: ("XDG_CONFIG_HOME", ".config", "opencode/opencode.json")),
        AgentTool(id: "kiro", name: "Kiro", help: "Paste it into .kiro/settings/mcp.json in your home folder.",
                  file: ("", ".kiro/settings", "mcp.json")),
        AgentTool(id: "qwen", name: "Qwen Code", help: once, file: ("", ".qwen", "settings.json")),
    ]

    /// The line for a terminal, or the JSON for the tool's file, with the command by its whole path.
    func setUp(command: String) -> String {
        let quoted = "\"\(command.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\""))\""
        return switch id {
        case "gemini": "gemini mcp add tavlane \(quoted) mcp"
        case "qwen": "qwen mcp add --scope user tavlane \(quoted) mcp"
        case "vscode": "{\n  \"servers\": {\n    \"tavlane\": {\n      \"type\": \"stdio\",\n      \"command\": \(quoted),\n      \"args\": [\"mcp\"]\n    }\n  }\n}"
        case "opencode":
            "{\n  \"$schema\": \"https://opencode.ai/config.json\",\n  \"mcp\": {\n    \"tavlane\": {\n      \"type\": \"local\",\n      \"command\": [\(quoted), \"mcp\"]\n    }\n  }\n}"
        case "antigravity", "cursor", "kiro", "windsurf": "{\n  \"mcpServers\": {\n    \"tavlane\": {\n      \"command\": \(quoted),\n      \"args\": [\"mcp\"]\n    }\n  }\n}"
        default: "\(id) mcp add tavlane -- \(quoted) mcp"
        }
    }

    /// It only looks for the name in the tool's own settings file; nothing else of the file is kept.
    func isSetUp(home: URL = FileManager.default.homeDirectoryForCurrentUser, environment: [String: String] = ProcessInfo.processInfo.environment) -> Bool {
        let set = file.variable.isEmpty ? nil : environment[file.variable].flatMap { $0.isEmpty ? nil : URL(filePath: $0) }
        let folder = set ?? (file.folder.isEmpty ? home : home.appending(path: file.folder))
        var at = folder.appending(path: file.name)
        // OpenCode reads either name; the one with comments wins where both are.
        let commented = at.deletingPathExtension().appendingPathExtension("jsonc")
        if id == "opencode", FileManager.default.fileExists(atPath: commented.path(percentEncoded: false)) { at = commented }
        guard let text = try? String(contentsOf: at, encoding: .utf8) else { return false }
        if id == "codex" {
            return text.split(separator: "\n").contains { $0.trimmingCharacters(in: .whitespaces).hasPrefix("[mcp_servers.") && Self.names(String($0)) }
        }
        // One with comments in it is no plain JSON: then its name anywhere has to do.
        guard let json = try? JSONDecoder().decode(JSONValue.self, from: Data(text.utf8)) else { return Self.names(text) }
        return Self.holds(json)
    }

    private static func names(_ text: String) -> Bool { text.lowercased().contains("tavlane") }

    /// Claude Code keeps servers for everything at the top, and for one folder under that folder.
    static func holds(_ json: JSONValue) -> Bool {
        guard case .object(let all) = json else { return false }
        return all.contains { key, value in
            guard ["mcpServers", "servers", "mcp"].contains(key), case .object(let servers) = value else { return holds(value) }
            return servers.contains { names($0.key) || names(CoreAnswer.text($0.value.plain)) }
        }
    }
}

/// The `tavlane` command: this app under another name (`Contents/Helpers/tavlane`), with a link to it where a
/// person's own programs are.
nonisolated enum AgentCommand {
    static let link = FileManager.default.homeDirectoryForCurrentUser.appending(path: ".local/bin/tavlane")
    static let own = Bundle.main.bundleURL.appending(path: "Contents/Helpers/tavlane")

    static var isInstalled: Bool { FileManager.default.isExecutableFile(atPath: link.path(percentEncoded: false)) }
    /// How a set-up names the command: by its whole path, which works from anywhere.
    static var path: String { (isInstalled ? link : own).path(percentEncoded: false) }

    /// Whether what is there is a link. A program that was copied there is left alone.
    static var isLink: Bool { (try? FileManager.default.destinationOfSymbolicLink(atPath: link.path(percentEncoded: false))) != nil }

    static func install() throws {
        try FileManager.default.createDirectory(at: link.deletingLastPathComponent(), withIntermediateDirectories: true)
        if isLink { try FileManager.default.removeItem(at: link) }
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: own)
    }

    static func remove() throws {
        if isLink { try FileManager.default.removeItem(at: link) }
    }

    /// Runs the command on this app's data: what it printed, or why it didn't. Not for the main thread.
    static func run(_ arguments: [String], store: String) throws -> Data {
        let process = Process()
        process.executableURL = URL(filePath: path)
        process.arguments = arguments
        process.environment = ProcessInfo.processInfo.environment.merging(["TAVLANE_STORE": store]) { $1 }
        let (output, errors) = (Pipe(), Pipe())
        (process.standardOutput, process.standardError) = (output, errors)
        try process.run()
        // One that hangs is ended after 10 seconds, which closes its output too.
        let id = process.processIdentifier
        let clock = DispatchWorkItem { kill(id, SIGTERM) }
        DispatchQueue.global().asyncAfter(deadline: .now() + 10, execute: clock)
        let answer = output.fileHandleForReading.readDataToEndOfFile()
        let says = String(decoding: errors.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        process.waitUntilExit()
        clock.cancel()
        guard process.terminationStatus == 0 else {
            let why = process.terminationReason == .uncaughtSignal ? "tavlane gave no answer in 10 seconds." : says.isEmpty ? "tavlane did not run." : says
            throw CoreCallError(kind: "command", message: why)
        }
        return answer
    }

    /// `tavlane projects`: how many it answers with.
    static func test(store: String) throws -> Int {
        try JSONDecoder().decode([Ignored].self, from: run(["projects"], store: store)).count
    }

    /// The agents' guide. `tavlane` alone works only where a terminal finds it, so the path is said first.
    static func guide(store: String) throws -> String {
        "On this Mac the `tavlane` command is `\(path)`. Use that path where `tavlane` alone isn't found.\n\n"
            + String(decoding: try run(["help"], store: store), as: UTF8.self)
    }
}
