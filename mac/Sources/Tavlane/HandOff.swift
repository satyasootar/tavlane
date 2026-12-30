import TavlaneCore
import SwiftUI

/// What to hand off: a task (`WEB-7`), a project (`WEB`, or one `module` of it), a design page (`WEB-C1`, or
/// one diagram of it by its `group`), or a prototype (`WEB-P3`).
struct HandOffRequest: Equatable {
    let id: String
    var module: String?
    var group: String?
}

/// The core's answer: one Markdown text for an AI, with the parts it has. The command prints the same text.
nonisolated struct HandOffText: Decodable, Equatable {
    struct Part: Decodable, Equatable, Identifiable {
        let key: String
        let name: String
        let words: Int
        let on: Bool

        var id: String { key }
    }

    let id: String
    /// What the choice of parts is remembered by.
    let kind: String
    let markdown: String
    let words: Int
    let parts: [Part]
    /// Parts the core left out by itself to keep the text short (`designs`).
    let leftOut: [String]?

    /// The first lines that say something.
    var preview: String {
        markdown.split(separator: "\n").prefix(3).joined(separator: "\n")
    }

    /// The command that prints this very text.
    static func command(_ request: HandOffRequest, except: Set<String>, full: Bool) -> String {
        var command = "tavlane handoff \(request.id)"
        if let module = request.module { command += " --module \"\(module)\"" }
        if let group = request.group { command += " --group \(group)" }
        if !except.isEmpty { command += " --except \(except.sorted().joined(separator: ","))" }
        return full ? command + " --full" : command
    }
}

extension AppModel {
    func handOff(_ request: HandOffRequest, except: Set<String>, full: Bool) -> HandOffText? {
        var args: [String: Any] = ["id": request.id, "except": except.sorted(), "full": full]
        args["module"] = request.module
        args["group"] = request.group
        return attempt { try store.call("handoff", ["args": args]) }
    }

    /// What ⇧⌘H hands off: the selected task, else what is open in Design, else the project.
    func beginHandOff() {
        if commandTask == nil, projectTab == .design, let page = canvases.openID {
            if let prototype = canvases.prototypeID { return handingOff = HandOffRequest(id: prototype) }
            guard let frame = canvases.editor.only, frame.isFrame else { return handingOff = HandOffRequest(id: page) }
            return handingOff = frame.isDiagram ? HandOffRequest(id: page, group: frame.id) : HandOffRequest(id: frame.prototype)
        }
        let id = commandTask.map(identifier(of:)) ?? spaceProject?.key
        handingOff = id.map { HandOffRequest(id: $0) }
    }
}

/// A bar's Hand off button; the popover opens under it.
struct HandOffButton: View {
    let model: AppModel
    let request: HandOffRequest
    var kind = ButtonKind.primary
    @ViewState private var isOpen = false

    var body: some View {
        Button {
            // What was just typed belongs in the text.
            NSApp.keyWindow?.makeFirstResponder(nil)
            isOpen = true
        } label: { Label("Hand off", systemImage: "paperplane") }
            .control(kind)
            .help("Hand off to an AI (⇧⌘H)")
            .appKitPopover(isPresented: $isOpen, arrowEdge: .bottom) {
                HandOffPanel(model: model, request: request) { isOpen = false }
            }
    }
}

struct HandOffPanel: View {
    let model: AppModel
    let request: HandOffRequest
    let close: () -> Void
    @ViewState private var text: HandOffText?
    @ViewState private var except: Set<String> = []
    /// The designs, asked for again after the core left them out for length.
    @ViewState private var full = false
    @ViewState private var says = ""
    @ViewState private var copied: String?
    @ViewState private var rest: Task<Void, Never>?
    @FocusState private var hasKeyboard: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                HStack {
                    Text("Hand off \(request.module ?? request.id)").font(.system(size: 15, weight: .semibold))
                    Spacer()
                    Button(action: close) { Image(systemName: "xmark") }.iconControl("Close (Escape)").keyboardShortcut(.cancelAction)
                }
                Text("Everything an AI needs to start, as one Markdown text.").font(Typo.text).foregroundStyle(Tone.text2)
            }
            .padding(EdgeInsets(top: 12, leading: 16, bottom: 8, trailing: 12))
            if let text {
                ForEach(text.parts) { part in
                    Toggle(isOn: isOn(part)) {
                        HStack {
                            Text(part.name).font(Typo.text)
                            Spacer()
                            Text(Self.count(part.words)).font(Typo.small).foregroundStyle(Tone.text3)
                        }
                    }
                    .toggleStyle(.checkbox)
                    .padding(.horizontal, 16)
                    .frame(height: 36)
                }
                if text.leftOut?.isEmpty == false {
                    Text("Linked designs left out to keep it short").font(Typo.small).foregroundStyle(Tone.text2).padding(.horizontal, 16)
                }
                HStack(spacing: 8) {
                    Text(Self.count(text.words)).font(Typo.small).foregroundStyle(Tone.text2)
                    Spacer()
                    Button(copied == "command" ? "Copied" : "Copy command") {
                        copy(HandOffText.command(request, except: except, full: full), "command", "Command copied. Run it in your terminal.")
                    }
                    .control()
                    Button(copied == "context" ? "Copied" : "Copy context") {
                        copy(text.markdown, "context", "Context copied. Paste it into any AI.")
                    }
                    .control(.primary)
                    .keyboardShortcut(.defaultAction)
                    .focused($hasKeyboard)
                }
                .padding(EdgeInsets(top: 12, leading: 16, bottom: 12, trailing: 16))
                Group {
                    if copied == nil {
                        Text(text.preview).font(Typo.code).lineSpacing(3)
                    } else {
                        Label(says, systemImage: "checkmark.circle.fill").font(Typo.text).foregroundStyle(Tone.done)
                    }
                }
                .foregroundStyle(Tone.text2)
                .lineLimit(3)
                .frame(maxWidth: .infinity, minHeight: 54, alignment: .leading)
                .padding(.horizontal, 16)
                .padding(.vertical, 12)
                .background(Tone.sunk)
                .overlay(alignment: .top) { Rectangle().fill(Tone.line).frame(height: 1) }
            }
        }
        .frame(width: 380)
        .onAppear {
            guard let first = model.handOff(request, except: [], full: false) else { return close() }
            // Only parts this text has are named, or the core would refuse another kind's.
            except = Set((model.defaults.string(forKey: key(first)) ?? "").split(separator: ",").map(String.init))
            text = except.isEmpty ? first : model.handOff(request, except: except, full: false) ?? first
            hasKeyboard = true
        }
        .onDisappear { rest?.cancel() }
    }

    private static func count(_ words: Int) -> String { words == 1 ? "1 word" : "\(words.formatted()) words" }

    private func key(_ text: HandOffText) -> String { "handOffOff.\(text.kind)" }

    private func isOn(_ part: HandOffText.Part) -> Binding<Bool> {
        Binding(get: { part.on }, set: { isOn in
            if isOn { except.remove(part.key) } else { except.insert(part.key) }
            if part.key == "designs" { full = isOn }
            guard let next = model.handOff(request, except: except, full: full) else { return }
            text = next
            model.defaults.set(except.sorted().joined(separator: ","), forKey: key(next))
        })
    }

    /// The window stays open, so the text can be copied again.
    private func copy(_ words: String, _ which: String, _ says: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(words, forType: .string)
        self.says = says
        copied = which
        AppModel.announce(says)
        rest?.cancel()
        rest = Task {
            try? await Task.sleep(for: .milliseconds(2400))
            if !Task.isCancelled { copied = nil }
        }
    }
}
