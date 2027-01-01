import AppKit
import CryptoKit
import TavlaneCore

/// Updates from the repository's GitHub releases, as in the Windows app (`Updater.cs`). The core reads
/// GitHub's answer (`update.rs`: which release is newer, and that the download is one of this
/// repository's own); this fetches it, asks, downloads and checks the DMG, and leaves the swap to a
/// script that runs once the app has quit. Data lives beside the store, never in the app bundle.
extension AppModel {
    private static var currentVersion: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0.0.0"
    }

    /// The launch check: while the setting is on, at most once a day.
    func checkForUpdatesIfDue() {
        guard defaults.bool(forKey: SettingKey.checkForUpdates) else { return }
        let last = defaults.double(forKey: SettingKey.lastUpdateCheckAt)
        if last > 0, Date.now.timeIntervalSince1970 - last < 24 * 60 * 60 { return }
        checkForUpdates(quiet: true)
    }

    /// Only a real app bundle in a folder we can write to is swapped: a bare executable's "bundle" is the
    /// folder it sits in, and an app opened from its disk image is read-only.
    static var canInstallUpdates: Bool {
        let app = Bundle.main.bundleURL
        return app.pathExtension == "app" && FileManager.default.isWritableFile(atPath: app.deletingLastPathComponent().path)
    }

    /// Looks for a newer release, which the card in the sidebar offers. Quiet (the launch check) says nothing
    /// unless there is one.
    func checkForUpdates(quiet: Bool) {
        // One that is downloading or ready is on its card already.
        guard !isCheckingForUpdates, updateDownload == nil else { return revealSidebar() }
        isCheckingForUpdates = true
        Task {
            defer { isCheckingForUpdates = false }
            do {
                let update = try await Self.newestUpdate(after: Self.currentVersion)
                defaults.set(Date.now.timeIntervalSince1970, forKey: SettingKey.lastUpdateCheckAt)
                if let update {
                    updateNews = .available(update)
                    if !quiet { revealSidebar() }
                } else if !quiet {
                    happened("update-checked", "Tavlane is up to date. You have version \(Self.currentVersion).")
                }
            } catch {
                if !quiet {
                    toasts.show(Toast(id: "update-checked", title: "Couldn’t check for updates", look: .error, details: error.localizedDescription, stays: 0))
                }
            }
        }
    }

    /// GitHub's newest release when it is newer than `current` and has a DMG. A repository with no
    /// release yet (404) has no update.
    private static func newestUpdate(after current: String) async throws -> AppUpdate? {
        guard let url = URL(string: latestReleaseUrl()) else { throw failure("The releases address isn’t a URL.") }
        var request = URLRequest(url: url)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("Tavlane", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if status == 404 { return nil }
        guard (200..<300).contains(status) else { throw failure("GitHub answered with status \(status).") }
        return newerRelease(releaseJson: String(decoding: data, as: UTF8.self), current: current, asset: "Tavlane.dmg")
    }

    /// Downloads and checks the DMG, with its progress on the card.
    func downloadUpdate(_ update: AppUpdate) {
        guard Self.canInstallUpdates else {
            if let page = URL(string: update.pageUrl) { NSWorkspace.shared.open(page) }
            return
        }
        updateNews = .downloading(update, 0)
        updateDownload = Task { [self] in
            do {
                let folder = FileManager.default.temporaryDirectory.appending(path: "Tavlane-update", directoryHint: .isDirectory)
                // What the last update left behind.
                try? FileManager.default.removeItem(at: folder)
                try FileManager.default.createDirectory(
                    at: folder.appending(path: "mount", directoryHint: .isDirectory), withIntermediateDirectories: true)
                try await Self.download(update, to: folder.appending(path: "Tavlane.dmg")) { [weak self] part in
                    Task { @MainActor in
                        if let self, case .downloading = self.updateNews { self.updateNews = .downloading(update, part) }
                    }
                }
                if Task.isCancelled { return }
                updateNews = .ready(update, folder)
            } catch {
                if Task.isCancelled { return }
                updateDownload = nil
                updateNews = .failed(update, error.localizedDescription)
            }
        }
    }

    func cancelUpdate(_ update: AppUpdate) {
        updateDownload?.cancel()
        updateDownload = nil
        updateNews = .available(update)
    }

    /// Starts the script that swaps the app, and quits so it can. Only Restart on the card comes here.
    func installUpdate(from folder: URL) {
        do {
            let script = folder.appending(path: "install.sh")
            try Self.installScript(app: Bundle.main.bundleURL.path, folder: folder.path, processID: ProcessInfo.processInfo.processIdentifier)
                .write(to: script, atomically: true, encoding: .utf8)
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/bin/sh")
            process.arguments = [script.path]
            try process.run()
            NSApp.terminate(nil)
        } catch {
            errorMessage = "The update couldn’t be installed: \(error.localizedDescription)"
        }
    }

    /// Writes the update's DMG to `file`, unless it doesn't match the SHA-256 the release states: a
    /// download that doesn't match is refused.
    // ponytail: the whole DMG (about 6 MB) is held in memory to hash it; hash in pieces if it gets big.
    private static func download(_ update: AppUpdate, to file: URL, told: @escaping @Sendable (Double) -> Void) async throws {
        guard let url = URL(string: update.downloadUrl) else { throw failure("The update’s download address isn’t a URL.") }
        var request = URLRequest(url: url)
        request.setValue("Tavlane", forHTTPHeaderField: "User-Agent")
        let (saved, response) = try await URLSession.shared.download(for: request, delegate: DownloadProgress(told: told))
        defer { try? FileManager.default.removeItem(at: saved) }
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { throw failure("The download answered with status \(status).") }
        let data = try Data(contentsOf: saved)
        let actual = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        guard update.sha256.isEmpty || actual.caseInsensitiveCompare(update.sha256) == .orderedSame else {
            throw failure("The downloaded update doesn’t match the release’s checksum, so it wasn’t installed.")
        }
        try data.write(to: file)
    }

    /// What runs after the app has quit, as `/bin/sh` text: wait for process `processID`, mount
    /// `folder`/Tavlane.dmg at `folder`/mount, copy its Tavlane.app beside the old one, swap the
    /// two (the old one goes to `folder`), and open the app. A step that fails before the swap leaves
    /// the old app where it is, and it is the one opened again; `folder`/update.log says why.
    /// Internal for `UpdateInstallScriptTests`.
    static func installScript(app appPath: String, folder: String, processID: Int32) -> String {
        func quoted(_ path: String) -> String {
            "'" + path.replacingOccurrences(of: "'", with: "'\\''") + "'"
        }
        let app = quoted(appPath)
        let newApp = quoted(appPath + ".new")
        let oldApp = quoted(folder + "/Tavlane-old.app")
        let mount = quoted(folder + "/mount")
        return """
            #!/bin/sh
            exec >\(quoted(folder + "/update.log")) 2>&1
            while kill -0 \(processID) 2>/dev/null; do sleep 0.2; done
            (
              set -e
              hdiutil attach -nobrowse -readonly -mountpoint \(mount) \(quoted(folder + "/Tavlane.dmg"))
              rm -rf \(newApp)
              ditto \(quoted(folder + "/mount/Tavlane.app")) \(newApp)
              mv \(app) \(oldApp)
              mv \(newApp) \(app) || { mv \(oldApp) \(app); exit 1; }
            )
            hdiutil detach \(mount) -force
            open \(app)

            """
    }

    private static func failure(_ message: String) -> NSError {
        NSError(domain: "Tavlane.Update", code: 1, userInfo: [NSLocalizedDescriptionKey: message])
    }
}

/// Follows how much of a download is there.
private nonisolated final class DownloadProgress: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    private let told: @Sendable (Double) -> Void
    private var watch: NSKeyValueObservation?

    init(told: @escaping @Sendable (Double) -> Void) { self.told = told }

    func urlSession(_ session: URLSession, didCreateTask task: URLSessionTask) {
        watch = task.progress.observe(\.fractionCompleted) { [told] progress, _ in told(progress.fractionCompleted) }
    }
}
