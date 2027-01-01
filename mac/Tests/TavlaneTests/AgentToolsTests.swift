import XCTest
@testable import Tavlane

/// Settings › Agents, with the cases of the Linux app (`agents.rs`).
@MainActor
final class AgentToolsTests: XCTestCase {
    private func tool(_ id: String) throws -> AgentTool { try XCTUnwrap(AgentTool.all.first { $0.id == id }) }

    func testAToolIsSetUpWhenItsOwnFileNamesTheServer() throws {
        let home = FileManager.default.temporaryDirectory.appending(path: "tavlane-agents-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: home) }
        func write(_ file: String, _ text: String) throws {
            let file = home.appending(path: file)
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try text.write(to: file, atomically: true, encoding: .utf8)
        }
        func has(_ id: String, _ environment: [String: String] = [:]) throws -> Bool { try tool(id).isSetUp(home: home, environment: environment) }
        XCTAssertFalse(try has("claude"))
        // A project folder of that name is no server.
        try write(".claude.json", #"{"projects": {"/code/tavlane": {"mcpServers": {}}}}"#)
        XCTAssertFalse(try has("claude"))
        try write(".claude.json", #"{"projects": {"/code/web": {"mcpServers": {"tavlane": {"command": "x"}}}}}"#)
        XCTAssertTrue(try has("claude"))
        try write(".codex/config.toml", "# tavlane\n[mcp_servers.other]\n")
        XCTAssertFalse(try has("codex"))
        try write(".codex/config.toml", "[mcp_servers.tavlane]\ncommand = \"x\"\n")
        XCTAssertTrue(try has("codex"))
        try write(".config/opencode/opencode.json", "{ // mine\n \"mcp\": { \"tavlane\": {} } }")
        XCTAssertTrue(try has("opencode"))
        for (id, file) in [("antigravity", ".gemini/config/mcp_config.json"), ("kiro", ".kiro/settings/mcp.json")] {
            XCTAssertFalse(try has(id))
            try write(file, try tool(id).setUp(command: "/my apps/tavlane"))
            XCTAssertTrue(try has(id))
        }
        try write(".config/opencode/opencode.jsonc", #"{"mcp": {"other": {}}}"#)
        XCTAssertFalse(try has("opencode"))
        XCTAssertFalse(try has("codex", ["CODEX_HOME": home.appending(path: "other").path(percentEncoded: false)]))
    }

    func testEverySetUpNamesTheCommandAndWhatIsJSONParses() throws {
        for tool in AgentTool.all {
            let text = tool.setUp(command: "/Users/ada/my \"apps\"/tavlane")
            XCTAssertTrue(text.contains("tavlane") && text.contains("mcp"), tool.id)
            if text.hasPrefix("{") {
                XCTAssertTrue(AgentTool.holds(try JSONDecoder().decode(JSONValue.self, from: Data(text.utf8))), tool.id)
            }
        }
    }

    func testEverySettingIsListedOnceInAGroup() {
        let ids = SettingEntry.all.map(\.id)
        XCTAssertEqual(ids.count, Set(ids).count)
        XCTAssertEqual(Set(SettingEntry.all.map(\.pane)), Set(SettingsTab.allCases))
    }
}
