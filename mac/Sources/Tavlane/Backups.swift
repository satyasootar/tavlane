import Foundation
import TavlaneCore

/// Daily JSON exports next to the data file, so a bad import or a slip of the mouse can be undone.
enum Backups {
    static let kept = 14

    static func folder(for storePath: String) -> URL {
        URL(fileURLWithPath: storePath).deletingLastPathComponent().appending(path: "Backups", directoryHint: .isDirectory)
    }

    static func lastBackup(in defaults: UserDefaults) -> Date? {
        let seconds = defaults.double(forKey: SettingKey.lastBackupAt)
        return seconds > 0 ? Date(timeIntervalSince1970: seconds) : nil
    }

    static func runIfDue(model: AppModel) {
        guard model.defaults.bool(forKey: SettingKey.automaticBackups) else { return }
        if let last = lastBackup(in: model.defaults), Date.now.timeIntervalSince(last) < 24 * 60 * 60 { return }
        backUp(model: model)
    }

    @discardableResult
    static func backUp(model: AppModel) -> Bool {
        guard let json = model.exportJSON() else { return false }
        let folder = folder(for: model.storePath)
        let stamp = Date.now.formatted(.iso8601.year().month().day().time(includingFractionalSeconds: false))
            .replacingOccurrences(of: ":", with: "-")
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try json.write(to: folder.appending(path: "Tavlane \(stamp).json"), atomically: true, encoding: .utf8)
            model.defaults.set(Date.now.timeIntervalSince1970, forKey: SettingKey.lastBackupAt)
            prune(folder)
            return true
        } catch {
            model.errorMessage = "Backup failed: \(error.localizedDescription)"
            return false
        }
    }

    /// The backups beside the store, the newest first.
    static func files(for storePath: String) -> [URL] { files(in: folder(for: storePath)) }

    private static func files(in folder: URL) -> [URL] {
        ((try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? [])
            .filter { $0.pathExtension == "json" }
            .sorted { $0.lastPathComponent > $1.lastPathComponent }
    }

    /// Makes a new store from a backup. The file that can't be opened is renamed and kept beside it.
    static func restore(_ backup: URL, to storePath: String) throws {
        let files = FileManager.default
        let fresh = storePath + ".restoring"
        let parts = ["", "-wal", "-shm"]
        // What a restore that didn't finish left behind.
        for part in parts where files.fileExists(atPath: fresh + part) { try files.removeItem(atPath: fresh + part) }
        let json = try String(contentsOf: backup, encoding: .utf8)
        do {
            // Closed again at the end of this block, before its file moves.
            let store = try ProjectStore.open(path: fresh)
            _ = try store.importJson(json: json, mode: .replace)
        }
        let now = Date.now.formatted(.iso8601.year().month().day().time(includingFractionalSeconds: false)).replacingOccurrences(of: ":", with: "-")
        for (from, to) in [(storePath, "\(storePath).unreadable-\(now)"), (fresh, storePath)] {
            for part in parts where files.fileExists(atPath: from + part) { try files.moveItem(atPath: from + part, toPath: to + part) }
        }
    }

    private static func prune(_ folder: URL) {
        for old in files(in: folder).dropFirst(kept) {
            try? FileManager.default.removeItem(at: old)
        }
    }
}
