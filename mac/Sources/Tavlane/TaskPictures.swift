import AppKit
import ImageIO
import TavlaneCore
import SwiftUI

/// An image of a task, as the core keeps it.
nonisolated struct TaskPicture: Decodable, Equatable, Identifiable {
    let name: String
    let path: String

    var id: String { name }
}

extension AppModel {
    func pictures(of task: TaskItem) -> [TaskPicture] {
        (try? store.call("attachments", ["task_id": task.id])) ?? []
    }

    func addPictures(_ files: [URL], to task: TaskItem) {
        for file in files {
            // The core refuses a path through a link, and the temporary folder is behind one.
            let path = realpath(file.path, nil).map { real in
                defer { free(real) }
                return String(cString: real)
            } ?? file.path
            guard attempt({ try store.run("add_attachment", ["task_id": task.id, "path": path]) }) != nil else { return }
        }
        reloadTasks()
    }

    /// Takes the picture on the clipboard. False when there is none.
    func pastePicture(into task: TaskItem) -> Bool {
        let board = NSPasteboard.general
        let files = (board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? [])
            .filter { ["png", "jpg", "jpeg", "webp", "gif"].contains($0.pathExtension.lowercased()) }
        if !files.isEmpty {
            addPictures(files, to: task)
            return true
        }
        guard board.string(forType: .string) == nil, let image = NSImage(pasteboard: board), let tiff = image.tiffRepresentation,
              let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]) else { return false }
        let file = FileManager.default.temporaryDirectory.appending(path: "\(UUID().uuidString).png")
        defer { try? FileManager.default.removeItem(at: file) }
        guard (try? png.write(to: file)) != nil else { return false }
        addPictures([file], to: task)
        return true
    }
}

/// The task's images as small pictures, read at that size. A click opens one in the system's viewer.
struct TaskPictures: View {
    let model: AppModel
    let task: TaskItem
    let pictures: [TaskPicture]
    @ViewState private var pending: TaskPicture?

    var body: some View {
        FlowLayout(spacing: 8) {
            ForEach(pictures) { picture in
                Button { NSWorkspace.shared.open(URL(filePath: picture.path)) } label: { Thumbnail(path: picture.path) }
                    .buttonStyle(.plain)
                    .contextMenu {
                        Button("Open") { NSWorkspace.shared.open(URL(filePath: picture.path)) }
                        Button("Delete…") { pending = picture }
                    }
                    .accessibilityLabel("Picture")
            }
        }
        .confirmationDialog(
            "Delete this picture?", isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }), presenting: pending
        ) { picture in
            Button("Delete", role: .destructive) {
                model.attempt { try model.store.run("remove_attachment", ["task_id": task.id, "name": picture.name]) }
                model.reloadTasks()
            }
        } message: { _ in Text("The file is deleted. This can't be undone.") }
    }
}

private struct Thumbnail: View {
    let path: String
    @ViewState private var image: CGImage?

    var body: some View {
        ZStack {
            Tone.sunk
            if let image { Image(decorative: image, scale: 2).resizable().scaledToFill() }
        }
        .frame(width: 120, height: 80)
        .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
        .overlay { RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Tone.line) }
        .task(id: path) { image = await Self.read(path) }
    }

    @concurrent nonisolated private static func read(_ path: String) async -> CGImage? {
        guard let source = CGImageSourceCreateWithURL(URL(filePath: path) as CFURL, nil) else { return nil }
        return CGImageSourceCreateThumbnailAtIndex(source, 0, [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: 360,
        ] as CFDictionary)
    }
}
