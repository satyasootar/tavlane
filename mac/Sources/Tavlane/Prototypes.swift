import AppKit
import SwiftUI
import TavlaneCore

/// A prototype as the store has it.
nonisolated struct Prototype: Decodable, Identifiable, Equatable {
    let id: String
    let number: Int
    let name: String
    /// `draft`, `review`, or `approved`.
    let state: String
    let tweaks: JSONValue
    /// The option the user picked of the newest version; empty when none was picked.
    let variant: String
    let taskId: String?
    let updatedAt: Int64
    let errors: JSONValue
    /// The newest version, its options, and the comments still open.
    let version: Int
    let variants: [String]
    let openComments: Int

    var stateTitle: String { state == "approved" ? "Approved" : state == "review" ? "In review" : "Draft" }

    /// What went wrong in the page's last run.
    var problems: [String] {
        guard case .object(let fields) = errors, case .array(let all)? = fields["messages"] else { return [] }
        return all.compactMap(\.text)
    }

    var values: [String: JSONValue] { if case .object(let values) = tweaks { values } else { [:] } }
}

nonisolated struct PrototypeFile: Decodable, Equatable {
    let path: String
    let size: Int
}

nonisolated struct PrototypeVersion: Decodable, Equatable {
    let number: Int
    let variant: String
    let at: Int64
    let actor: String
    let files: [PrototypeFile]
}

nonisolated struct PrototypeComment: Decodable, Equatable, Identifiable {
    let id: String
    let number: Int
    let version: Int
    let text: String
    let selector: String
    let place: String
    let state: String
    let reply: String
    let createdAt: Int64
    let actor: String
    let resolvedBy: String

    var isOpen: Bool { state == "open" }
}

// MARK: Adjust

/// One knob of a prototype's `tweaks.json`: a value the user can move while the page runs. The rules are
/// those of `PrototypeTweaks` in the Windows app's `Prototypes.cs`, with their tests: change both.
nonisolated struct Knob: Equatable, Identifiable {
    let name: String
    /// `number`, `color`, `switch`, or `choice`.
    let kind: String
    let variable: String
    var min = 0.0
    var max = 1.0
    var step = 1.0
    var unit = ""
    var on = "1"
    var off = "0"
    /// The words of a choice; the colors a color offers.
    var options: [String] = []
    /// Where the file starts it.
    var start = JSONValue.null

    var id: String { name }

    private static func isPlain(_ text: some StringProtocol, _ others: String) -> Bool {
        text.unicodeScalars.allSatisfy { $0.isASCII && ($0.properties.isAlphabetic || ("0"..."9").contains($0)) || others.unicodeScalars.contains($0) }
    }

    /// A short value for a CSS variable: nothing that ends a declaration or opens a function or an address.
    private static func isCSS(_ text: String) -> Bool { (1...60).contains(text.utf8.count) && isPlain(text, " .,#%-_/") }

    static func isColor(_ word: String) -> Bool {
        word.hasPrefix("#") && [4, 7].contains(word.utf8.count) && word.dropFirst().allSatisfy { $0.isASCII && $0.isHexDigit }
    }

    /// `#abc` as `#aabbcc`.
    static func sixDigits(_ hex: String) -> String {
        hex.count == 4 ? "#" + hex.dropFirst().map { "\($0)\($0)" }.joined().lowercased() : hex.lowercased()
    }

    /// The knobs of a `tweaks.json`. One that doesn't read is left out, not an error.
    static func read(_ text: String) -> [Knob] {
        guard case .array(let all)? = try? JSONDecoder().decode(JSONValue.self, from: Data(text.utf8)) else { return [] }
        var knobs: [Knob] = []
        for case .object(let item) in all.prefix(24) {
            func word(_ key: String) -> String { (item[key]?.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
            func number(_ key: String) -> Double? { if case .number(let number)? = item[key] { number } else { nil } }
            let (name, kind, variable) = (word("name"), word("kind"), word("var"))
            guard (1...40).contains(name.count), ["number", "color", "switch", "choice"].contains(kind),
                  variable.hasPrefix("--"), (3...64).contains(variable.utf8.count), isPlain(variable, "-_"),
                  !knobs.contains(where: { $0.name.lowercased() == name.lowercased() }) else { continue }
            var knob = Knob(name: name, kind: kind, variable: variable)
            if case .array(let options)? = item["options"] { knob.options = Array(options.compactMap(\.text).filter(isCSS).prefix(12)) }
            (knob.min, knob.max) = (number("min") ?? 0, number("max") ?? 1)
            if kind == "number" && knob.min >= knob.max || kind == "choice" && knob.options.isEmpty { continue }
            if let step = number("step"), step > 0 { knob.step = step }
            if word("unit").count <= 8, isPlain(word("unit"), "%"), !word("unit").contains(where: \.isNumber) { knob.unit = word("unit") }
            if isCSS(word("on")) { knob.on = word("on") }
            if isCSS(word("off")) { knob.off = word("off") }
            knob.start = item["value"] ?? .null
            knobs.append(knob)
        }
        return knobs
    }

    /// The value when the knob allows it: a number is brought between its ends, on a step.
    private func allowed(_ value: JSONValue?) -> JSONValue? {
        switch (kind, value) {
        case ("number", .number(let number)?):
            let stepped = ((min + ((number - min) / step).rounded() * step) * 1e6).rounded() / 1e6
            return .number(Swift.min(Swift.max(stepped, min), max))
        case ("switch", .bool(let on)?): return .bool(on)
        case ("choice", .string(let word)?) where options.contains(word): return .string(word)
        case ("color", .string(let word)?) where Self.isColor(word): return .string(word.lowercased())
        default: return nil
        }
    }

    /// What it is at: what the user left it at, else where the file starts it, else the kind's own start.
    func value(_ saved: [String: JSONValue]) -> JSONValue {
        if let value = allowed(saved[name]) ?? allowed(start) { return value }
        return switch kind {
        case "number": .number(min)
        case "switch": .bool(false)
        case "choice": .string(options[0])
        default: .string("#000000")
        }
    }

    func css(_ value: JSONValue) -> String {
        switch allowed(value) {
        case .bool(let isOn)?: return isOn ? on : off
        case .string(let word)?: return word
        case .number(let number)?:
            let short = (number * 1e4).rounded() / 1e4
            return (short == short.rounded() ? String(Int(short)) : String(short)) + unit
        default: return ""
        }
    }

    /// A value for people: "44 px", where the page gets `44px`.
    func says(_ value: JSONValue) -> String {
        let css = css(value)
        return kind == "number" && unit.first?.isLetter == true ? "\(css.dropLast(unit.count)) \(unit)" : css
    }

    /// The colors to offer: the file's own, where it starts, and the one it is at.
    func colors(_ now: String) -> [String] {
        var colors: [String] = []
        for color in (options + [start.text ?? ""]).filter(Self.isColor).map(Self.sixDigits) where colors.count < 8 && !colors.contains(color) {
            colors.append(color)
        }
        return colors.contains(now) ? colors : colors + [now]
    }

    /// Every knob's CSS variable and its text, which is all a page is ever given.
    static func variables(_ knobs: [Knob], _ saved: [String: JSONValue]) -> [String: String] {
        Dictionary(knobs.map { ($0.variable, $0.css($0.value(saved))) }) { _, last in last }
    }
}

// MARK: Widths

nonisolated enum PrototypeWidth: String, CaseIterable {
    case desktop, tablet, phone

    var symbol: String { self == .desktop ? "desktopcomputer" : self == .tablet ? "ipad" : "iphone" }
    /// Desktop fills the stage.
    var pixels: CGFloat? { self == .desktop ? nil : self == .tablet ? 768 : 375 }
}

/// How a page lies on the stage: laid out at its real width, and drawn smaller when there is less room.
nonisolated struct PrototypeFit: Equatable {
    /// A desktop page is never laid out narrower than this, or a small window would show the tablet's layout.
    static let desktop: CGFloat = 1280

    let width: CGFloat
    let scale: CGFloat

    init(_ width: PrototypeWidth, room: CGFloat) {
        self.width = width.pixels ?? max(room, Self.desktop)
        scale = min(room / self.width, 1)
    }

    var says: String { "\(Int(width.rounded())) px" + (scale < 1 ? " at \(Int((scale * 100).rounded()))%" : "") }
}

// MARK: The viewer

/// What the viewer of a prototype shows, and what it does. Kept (`canvases.viewer`), with the one web view of
/// the app: made as the first prototype opens, and closed a minute after the viewer was left.
@Observable
final class PrototypeViewer {
    @ObservationIgnored unowned let model: AppModel
    private(set) var record: Prototype?
    private(set) var versions: [PrototypeVersion] = []
    private(set) var comments: [PrototypeComment] = []
    /// The version and the option on screen.
    private(set) var version = 0
    private(set) var variant = "A"
    /// The newest version when the user chose the one on screen: an older one is then looked at on purpose.
    private(set) var newest = 0
    /// The version that was on screen when a newer one came, and the newer one.
    private(set) var compare: (old: Int, new: Int)?
    var showsCode = false {
        // In the files there is nothing to point at.
        didSet { if showsCode { comment(false) } }
    }
    var file: String?
    var width = PrototypeWidth.desktop
    /// The stage, without its edges.
    var room = CGSize.zero { didSet { if room != oldValue { sendPins() } } }
    /// Comments and Adjust show; nil until the user says, and then a wide window shows them.
    var showsSide: Bool?
    /// Narrower than 900 points, they start folded.
    var pageWidth: CGFloat = 1000
    var isSideShown: Bool { showsSide ?? (pageWidth >= 900) }
    func toggleSide() { showsSide = !isSideShown }
    var isAdjusting = false
    private(set) var isCommenting = false
    /// The element the comment being written is about; nil is the whole prototype.
    private(set) var picked: PrototypePick?
    /// What is written and not added yet.
    var draft = ""
    /// The caret goes to the comment each time this changes.
    private(set) var writes = 0
    private(set) var gone: Set<Int> = []
    /// The comment whose pin the pointer is on.
    private(set) var hovered = 0
    private(set) var hasAsked = false
    private(set) var isLoaded = false
    /// The first screen has been there: its picture isn't needed any more.
    private(set) var isSeen = false
    private(set) var shot: NSImage?
    private(set) var problem: String?
    private(set) var refused = 0
    private(set) var firstRefused = ""
    private(set) var knobs: [Knob] = []
    /// What Adjust is at while it is being moved.
    private var values: [String: JSONValue]?
    private(set) var web: PrototypeWeb?
    @ObservationIgnored private var errors: [String] = []
    @ObservationIgnored private var sentPins = ""
    @ObservationIgnored private var isPushing = false
    /// What waits for a rest, by name; another one of a name takes the first one's place.
    @ObservationIgnored private var waits: [String: Task<Void, Never>] = [:]

    init(_ model: AppModel) { self.model = model }

    /// The id people see (`WEB-P3`).
    var id: String { model.canvases.prototypeID ?? "" }
    var saved: [String: JSONValue] { values ?? record?.values ?? [:] }
    var options: [String] { versions.filter { $0.number == version }.map(\.variant).sorted() }
    var nextComment: Int { (comments.map(\.number).max() ?? 0) + 1 }
    var fit: PrototypeFit { PrototypeFit(width, room: max(room.width, 40)) }
    var files: [PrototypeFile] { versions.first { $0.number == version && $0.variant == variant }?.files ?? [] }

    /// The folder of the version on screen, laid out as a browser can open it.
    var folder: URL? {
        guard let record else { return nil }
        let path: String? = model.attempt { try model.store.call("prototype_folder", ["id": record.id, "version": version, "variant": variant]) }
        return path.map { URL(filePath: $0, directoryHint: .isDirectory) }
    }

    private func after(_ name: String, _ seconds: Double, _ run: @escaping (PrototypeViewer) -> Void) {
        waits[name]?.cancel()
        waits[name] = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            if let self, !Task.isCancelled { run(self) }
        }
    }

    // MARK: What the store has

    /// Reads the open prototype again; another one starts from its first screen.
    func fill() {
        waits.removeValue(forKey: "left")?.cancel()
        guard let project = model.selectedProject, !id.isEmpty else { return }
        let all: [Prototype] = (try? model.store.call("prototypes", ["project_id": project.id])) ?? []
        guard let now = all.first(where: { "\(project.key)-P\($0.number)" == id }) else { return close() }
        let isFresh = record?.id != now.id || version > now.version
        record = now
        if isFresh, let project = model.selectedProject { model.noteOpened(.design, "\(project.key)-P\(now.number)", in: project.id, now.name) }
        versions = (try? model.store.call("prototype_versions", ["id": now.id])) ?? []
        comments = (try? model.store.call("prototype_comments", ["id": now.id])) ?? []
        if compare?.new != now.version { compare = nil }
        guard isFresh else { return sendPins() }
        (showsCode, picked, draft, hasAsked, isSeen, values) = (false, nil, "", false, false, nil)
        shot = NSImage(contentsOf: SheetView.pictureFile(now.id))
        showNewest()
    }

    /// Back to the design page, which is as it was left.
    func close() { model.canvases.prototypeID = nil }

    /// The viewer is off the window. A minute later its web view closes.
    func left() {
        saveTweaks()
        record = nil
        after("left", 60) { own in
            own.web?.close()
            own.web = nil
        }
    }

    /// Does something to the prototype, and reads what came of it.
    @discardableResult
    private func change(_ method: String, _ args: [String: Any] = [:]) -> Bool {
        guard let record, model.attempt({ try model.store.run(method, args.merging(["id": record.id]) { mine, _ in mine }) }) != nil else { return false }
        model.reloadTasks()
        fill()
        return true
    }

    // MARK: What is on screen

    func showNewest() {
        guard let record else { return }
        (version, newest, file) = (record.version, record.version, nil)
        variant = record.variant.isEmpty ? "A" : record.variant
        load()
    }

    /// Any version there is, in the option on screen when it has that.
    func show(version number: Int) {
        (version, newest, file) = (number, record?.version ?? number, nil)
        if !options.contains(variant) { variant = "A" }
        load()
    }

    func show(option: String) {
        variant = option
        load()
    }

    func startCompare() {
        guard let record else { return }
        compare = (version, record.version)
        show(version: record.version)
    }

    func endCompare() {
        compare = nil
        showNewest()
    }

    /// Sends the web view to the version on screen, from its first page. The first time, it is made.
    func load() {
        saveTweaks()
        waits["errors"]?.cancel()
        waits["picture"]?.cancel()
        (isLoaded, problem, refused, errors, gone, isCommenting) = (false, nil, 0, [], [], false)
        guard let record, let folder else { return }
        knobs = Knob.read((try? String(contentsOf: folder.appending(path: "tweaks.json"), encoding: .utf8)) ?? "")
        let web = web ?? PrototypeWeb { [weak self] event in self?.happened(event) }
        self.web = web
        web.load(record.id, folder)
    }

    private func happened(_ event: PrototypeEvent) {
        guard record != nil else { return }
        switch event {
        case .loaded:
            isLoaded = problem == nil
            let isFirst = !isSeen
            isSeen = true
            // A new document starts out of comment mode, without pins, and at the file's own values.
            sentPins = ""
            sendPins()
            sendMode()
            sendValues()
            settleErrors()
            if isFirst { after("picture", 0.7) { $0.takePicture() } }
        case .failed(let why): (isLoaded, problem) = (false, why)
        case .refused(let what):
            refused += 1
            if refused == 1 { firstRefused = what }
        case .said(let said): heard(said)
        }
    }

    private func heard(_ said: PrototypeSaid) {
        switch said {
        case .escape: comment(false)
        case .comment: comment(true)
        case .refused(let what): happened(.refused(what))
        case .error(let what):
            // The core keeps 20; the same message twice says nothing more.
            guard errors.count < 20, !errors.contains(what) else { return }
            errors.append(what)
            settleErrors()
        case .picked(let element):
            // A page can't open the comment by itself.
            guard isCommenting else { return }
            (isCommenting, picked, showsSide, isAdjusting) = (false, element, true, false)
            sendMode()
            sendPins()
            writes += 1
        case .hover(let number): hovered = number
        case .gone(let numbers): gone = Set(numbers)
        }
    }

    /// Kept beside the prototype for agents a moment after the last one, when they differ from the last run's.
    private func settleErrors() {
        after("errors", 0.6) { own in
            guard own.isLoaded, let record = own.record, record.problems != own.errors else { return }
            own.change("set_prototype_errors", ["version": own.version, "variant": own.variant, "messages": own.errors])
        }
    }

    /// Keeps a picture of what the newest version opens with, for its frame on a design page.
    private func takePicture() {
        // The pins of comments are not the page's.
        guard let record, let web, isLoaded, !isCommenting, !showsCode, width == .desktop, version == record.version,
              variant == (record.variant.isEmpty ? "A" : record.variant), !comments.contains(where: { $0.isOpen && !$0.selector.isEmpty }) || shot == nil
        else { return }
        let file = SheetView.pictureFile(record.id)
        web.picture { [weak self] data in
            guard let data else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            guard (try? data.write(to: file, options: .atomic)) != nil else { return }
            self?.model.canvases.sheet.view.forgetPictures()
        }
    }

    // MARK: What the page is told

    private func tell(_ message: [String: Any]) {
        if isLoaded { web?.tell(message) }
    }

    private func sendMode() { tell(["kind": "mode", "comment": isCommenting]) }
    private func sendValues() { tell(["kind": "tweaks", "values": Knob.variables(knobs, saved)]) }

    /// The pins of the open comments, and of the one being written. The page draws them, so they scroll with it.
    private func sendPins() {
        guard isLoaded, let web else { return }
        var pins: [[String: Any]] = comments.filter { $0.isOpen && !$0.selector.isEmpty }.map {
            ["number": $0.number, "selector": $0.selector, "place": $0.place, "drop": false]
        }
        if let picked { pins.append(["number": nextComment, "selector": picked.selector, "place": picked.place, "drop": true]) }
        var (tint, ink) = ("", "")
        web.view.effectiveAppearance.performAsCurrentDrawingAppearance {
            (tint, ink) = (RGB(Color(nsColor: Accent.current)).hex, RGB(Tone.page).hex)
        }
        let message: [String: Any] = ["kind": "pins", "tint": tint, "ink": ink, "scale": fit.scale, "motion": Motion.isOn, "pins": pins]
        let text = CoreAnswer.text(message)
        guard text != sentPins else { return }
        sentPins = text
        tell(message)
    }

    func hover(_ number: Int) { tell(["kind": "hover", "number": number]) }

    // MARK: Comments

    /// Comment mode, by the button, C, or Escape. On, the page has the keyboard: Tab goes through what it shows.
    func comment(_ on: Bool) {
        if on && showsCode { return }
        guard on || isCommenting else { return }
        isCommenting = on && isLoaded
        if on { (showsSide, isAdjusting) = (true, false) }
        sendMode()
        // Without a page to point at, it is about the whole prototype.
        if isCommenting, let view = web?.view { view.window?.makeFirstResponder(view) } else if on { writes += 1 }
    }

    /// The pin goes first; what was typed stays, about the whole prototype.
    func unpin() {
        picked = nil
        sendPins()
    }

    func addComment() {
        let text = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        let args: [String: Any] = [
            "text": text, "selector": picked?.selector ?? "", "element_text": picked?.text ?? "", "place": picked?.place ?? "",
            "version": version, "variant": variant,
        ]
        let before = picked
        picked = nil
        if change("add_prototype_comment", args) { draft = "" } else { picked = before }
    }

    func resolve(_ comment: PrototypeComment) {
        func set(_ resolved: Bool) -> Bool {
            change("resolve_prototype_comment", ["number": comment.number, "resolved": resolved, "reply": comment.reply])
        }
        if set(comment.isOpen), comment.isOpen { model.happened("prototype-resolved", "Comment resolved") { _ = set(false) } }
    }

    /// Brings the page to what a comment is about.
    func show(_ comment: PrototypeComment) {
        guard !comment.selector.isEmpty else { return }
        showsCode = false
        tell(["kind": "show", "selector": comment.selector])
    }

    /// The hand-off with the open comments and the adjusted values goes to the clipboard, about the option on
    /// screen, and the prototype is a draft again until the next version.
    func askForChanges() {
        guard let record else { return }
        // Nothing is asked for yet: the caret goes to where it is written.
        guard record.openComments > 0 else { return writes += 1 }
        saveTweaks()
        guard pickShown(), record.state == "draft" || change("set_prototype_state", ["state": "draft"]),
              let text = model.handOff(HandOffRequest(id: id), except: [], full: false) else { return }
        model.copy(text.markdown, says: "Copied. Paste it into your AI.")
        hasAsked = true
        after("asked", 4) { $0.hasAsked = false }
    }

    // MARK: Adjust

    /// A knob moved: the page follows at most once a frame, and the values are written once it rests.
    func move(_ knob: Knob, to value: JSONValue) {
        var all = saved
        all[knob.name] = value
        values = all
        if !isPushing {
            isPushing = true
            Task {
                try? await Task.sleep(for: .milliseconds(16))
                isPushing = false
                sendValues()
            }
        }
        after("values", 0.6) { $0.saveTweaks() }
    }

    func resetTweaks() {
        values = [:]
        sendValues()
        saveTweaks()
    }

    /// Writes what Adjust was left at: only this version's knobs, each at a value it allows.
    func saveTweaks() {
        guard let record, let values else { return }
        waits["values"]?.cancel()
        let kept = Dictionary(uniqueKeysWithValues: knobs.filter { values[$0.name] != nil }.map { ($0.name, $0.value(values)) })
        if kept != record.values { change("set_prototype_tweaks", ["values": kept.mapValues(\.plain)]) }
        self.values = nil
    }

    // MARK: Its state and versions

    func set(state: String) {
        if state == "approved" { approve() } else { change("set_prototype_state", ["state": state]) }
    }

    /// The option on screen is the one to go on from, when the newest version has several.
    private func pickShown() -> Bool {
        guard let record, record.variants.count > 1, version == record.version, record.variant != variant else { return true }
        return change("pick_prototype_variant", ["variant": variant])
    }

    /// Only the person at the app approves; the core refuses it to agents.
    func approve() {
        guard let record else { return }
        // Approving marks the newest version: it has to be the one on screen.
        guard version == record.version else { return model.happened("prototype-old", "Press Use this one first, then approve it") }
        saveTweaks()
        if pickShown() { change("set_prototype_state", ["state": "approved"]) }
    }

    /// The older version on screen, in its option, is the next version, and Undo takes that away.
    func useVersion() {
        guard let record, let folder else { return }
        let before = version
        let made: PrototypeVersion? = model.attempt {
            try model.store.call("save_prototype_version", ["id": record.id, "change": ["folder": folder.path(percentEncoded: false), "note": "Version \(before) again"]])
        }
        guard let made else { return }
        model.reloadTasks()
        fill()
        showNewest()
        model.happened("prototype-used", "The old version is now version \(made.number)") { [model] in
            model.attempt {
                try model.store.run("undo_prototype_version", ["id": record.id, "number": made.number])
                // What the save took with it: the picked option, and an approval.
                if !record.variant.isEmpty { try model.store.run("pick_prototype_variant", ["id": record.id, "variant": record.variant]) }
                if record.state == "approved" { try model.store.run("set_prototype_state", ["id": record.id, "state": "approved"]) }
            }
            model.reloadTasks()
        }
    }

    // MARK: More

    func link(_ task: String?) {
        let before = record?.taskId
        guard change("set_prototype_task", ["task_id": task ?? NSNull()]) else { return }
        let name = task.flatMap { id in model.tasks.first { $0.id == id } }.map(model.identifier)
        model.happened("prototype-linked", name.map { "Linked to \($0)" } ?? "Unlinked") { [weak self] in
            self?.change("set_prototype_task", ["task_id": before ?? NSNull()])
        }
    }

    /// New task, written about the prototype; the task made from it is the prototype's when it has none.
    func newTask() {
        guard let record else { return }
        let id = id
        model.beginNewTask { draft in
            draft.title = "Build \(record.name)"
            draft.notes = "Build what the prototype **\(id) \(record.name)** shows.\n\nIts brief (the approved version's files, the picked variant, the tweak values, and the comments): `tavlane prototype-handoff \(id)`"
            draft.prototypeID = record.taskId == nil ? record.id : nil
        }
    }

    func saveCopy() {
        guard let record, let folder else { return }
        let panel = NSOpenPanel()
        (panel.canChooseDirectories, panel.canChooseFiles, panel.canCreateDirectories) = (true, false, true)
        panel.prompt = "Save Here"
        guard panel.runModal() == .OK, let place = panel.url else { return }
        let to = place.appending(path: "\(id) \(record.name)".replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-"))
        guard model.attempt({ try FileManager.default.copyItem(at: folder, to: to) }) != nil else { return }
        model.happened("prototype-copied", "Copy saved", buttons: [
            ToastButton(title: "Show") { NSWorkspace.shared.activateFileViewerSelecting([to]) },
        ])
    }

    func archive() {
        guard let record else { return }
        saveTweaks()
        func set(_ archived: Bool) -> Bool {
            guard model.attempt({ try model.store.run("set_prototype_archived", ["id": record.id, "archived": archived]) }) != nil else { return false }
            model.reloadTasks()
            return true
        }
        guard set(true) else { return }
        close()
        model.happened("prototype-archived", "\(record.name) is archived") { _ = set(false) }
    }
}

extension RGB {
    var hex: String {
        String(format: "#%02x%02x%02x", Int((red * 255).rounded()), Int((green * 255).rounded()), Int((blue * 255).rounded()))
    }
}
