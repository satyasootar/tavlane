import AppKit
import TavlaneCore
import SwiftUI

/// The panel that sets a project's theme, beside the sidebar. Every change shows in the sidebar and the
/// window at once, and closing the panel saves; Reset gives the look without a theme.
struct ThemeEditor: View {
    let model: AppModel
    @ViewState private var draft: Project
    @ViewState private var handles: [HSB]
    @ViewState private var selected = 0
    @ViewState private var palette = ThemePalette.bright
    @AppStorage(SettingKey.themeTint) private var tint: ThemeTint = .window

    init(model: AppModel, project: Project) {
        self.model = model
        _draft = State(initialValue: project)
        _handles = State(initialValue: SpaceTheme.colors(of: project).map(HSB.init))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Theme of \(draft.name.isEmpty ? "the new project" : draft.name)")
                    .font(Typo.textStrong)
                    .lineLimit(1)
                Spacer(minLength: 8)
                Button { close() } label: { Image(systemName: "xmark") }
                    .iconControl("Close (Escape)")
                    .controlSize(.small)
            }
            GlassTabs(selection: $draft.themeMode, options: [(.auto, "Match app"), (.light, "Light"), (.dark, "Dark")])
            VStack(spacing: 6) {
                ColorField(handles: $handles, selected: $selected, changed: wake)
                HStack(spacing: 2) {
                    Text(handles.count == 1 ? "1 color" : "\(handles.count) colors").foregroundStyle(Tone.text2)
                    Spacer()
                    Button(action: removeHandle) { Image(systemName: "minus") }
                        .iconControl("Remove the chosen color")
                        .disabled(handles.count <= 1)
                    Button(action: addHandle) { Image(systemName: "plus") }
                        .iconControl("Add a color")
                        .disabled(handles.count >= 3)
                }
                .controlSize(.small)
            }
            VStack(alignment: .leading, spacing: 8) {
                GlassTabs(selection: $palette, options: ThemePalette.allCases.map { ($0, $0.title) })
                Swatches(
                    palette: palette, current: draft.themeIntensity == 0 ? nil : handles.first,
                    pick: recolor, noColor: { draft.themeIntensity = 0 })
            }
            ThemeSlider(name: "Strength", value: $draft.themeIntensity) {
                LinearGradient(
                    colors: [Tone.window] + SpaceTheme(draft).stops, startPoint: .leading, endPoint: .trailing)
            }
            ThemeSlider(name: "Grain", value: $draft.themeGrain) {
                Grain.image.resizable(resizingMode: .tile)
                    .opacity(0.5)
                    .mask(LinearGradient(colors: [.clear, .black], startPoint: .leading, endPoint: .trailing))
                    .background(Tone.selected)
            }
            HStack {
                Text("Show in")
                Spacer()
                Text("all projects").font(Typo.small).foregroundStyle(Tone.text3)
            }
            .padding(.bottom, -6)
            GlassTabs(selection: $tint, options: [ThemeTint.window, .sidebar, .off].map { ($0, $0.title) })
            HStack {
                Button("Reset", action: reset).control(.quiet).help("The look without a theme")
                Spacer()
                Button("Done") { close() }.control()
            }
        }
        .padding(16)
        .frame(width: 296)
        .onChange(of: handles) { publish() }
        .onChange(of: draft) { model.previewTheme(draft) }
        .onExitCommand { close() }
        .onDisappear { model.saveTheme(of: draft.id) }
    }

    private func close() {
        model.themeEditorProjectID = nil
    }

    private func publish() {
        let hexes = handles.map(\.hex)
        if draft.themeColors != hexes { draft.themeColors = hexes }
    }

    /// A color chosen while the strength is off shows itself.
    private func wake() {
        if draft.themeIntensity == 0 { draft.themeIntensity = 50 }
    }

    private func reset() {
        draft.themeColors = []
        draft.themeMode = .auto
        draft.themeIntensity = 0
        draft.themeGrain = 0
        handles = SpaceTheme.colors(of: draft).map(HSB.init)
        // The handles are the project's own color again, which isn't a theme color anyone chose.
        selected = 0
    }

    /// Moves the first handle to `swatch` and turns the others with it, keeping their spacing. A
    /// gray swatch makes every handle that gray.
    private func recolor(_ swatch: HSB) {
        guard let first = handles.first else { return }
        wake()
        handles = handles.enumerated().map { index, handle in
            if index == 0 { return swatch }
            if swatch.saturation < 0.05 { return HSB(hue: handle.hue, saturation: 0, brightness: swatch.brightness) }
            let hue = (swatch.hue + handle.hue - first.hue + 1).truncatingRemainder(dividingBy: 1)
            let saturation = (swatch.saturation + handle.saturation - first.saturation).clamped(to: 0.15...1)
            return HSB(hue: hue, saturation: saturation, brightness: swatch.brightness)
        }
        selected = 0
    }

    /// 65 degrees further round.
    private func addHandle() {
        guard handles.count < 3, let last = handles.last else { return }
        let hue = (last.hue + 65.0 / 360).truncatingRemainder(dividingBy: 1)
        handles.append(HSB(hue: hue, saturation: max(0.35, last.saturation), brightness: last.brightness))
        selected = handles.count - 1
        wake()
    }

    private func removeHandle() {
        guard handles.count > 1 else { return }
        handles.remove(at: handles.indices.contains(selected) ? selected : handles.count - 1)
        selected = min(selected, handles.count - 1)
    }
}

/// The dotted color field: the angle is the hue, the distance from the middle how strong the color is.
/// Pressing near a handle takes it, pressing elsewhere moves the chosen one there. The first turns the
/// others with it. Arrows change the chosen color, 1 to 3 choose one.
private struct ColorField: View {
    @Binding var handles: [HSB]
    @Binding var selected: Int
    let changed: () -> Void
    @ViewState private var dragging: Int?
    @FocusState private var isFocused: Bool

    private static let size = CGSize(width: 264, height: 176)
    private static let center = CGPoint(x: size.width / 2, y: size.height / 2)
    private static let radius = size.height / 2 - 14

    var body: some View {
        ZStack {
            Canvas { context, size in
                let step: CGFloat = 11
                for y in stride(from: step / 2, to: size.height, by: step) {
                    for x in stride(from: step / 2, to: size.width, by: step) {
                        let (hue, saturation) = Self.hueAndSaturation(at: CGPoint(x: x, y: y))
                        context.fill(
                            Path(ellipseIn: CGRect(x: x - 1, y: y - 1, width: 2, height: 2)),
                            with: .color(Color(hue: hue, saturation: saturation, brightness: 0.9).opacity(0.6)))
                    }
                }
            }
            Path { $0.addLines(handles.map(Self.point(of:))) }
                .stroke(Tone.text3, style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
            ForEach(Array(handles.enumerated()), id: \.offset) { index, handle in
                Circle()
                    .fill(handle.color)
                    .overlay(Circle().strokeBorder(.white, lineWidth: 2.5))
                    .shadow(color: .black.opacity(0.3), radius: 2, y: 1)
                    .frame(width: 20, height: 20)
                    .scaleEffect(index == selected ? 1.25 : 1)
                    .animation(Motion.curve(0.16), value: selected)
                    .position(Self.point(of: handle))
            }
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .surface(Tone.sunk, edge: Tone.line, corner: 8)
        .contentShape(Rectangle())
        .gesture(
            DragGesture(minimumDistance: 0)
                .onChanged { value in
                    if dragging == nil {
                        selected = nearestHandle(to: value.startLocation) ?? selected
                        dragging = selected
                        isFocused = true
                    }
                    let (hue, saturation) = Self.hueAndSaturation(at: value.location)
                    move(hue: hue, saturation: saturation)
                }
                .onEnded { _ in dragging = nil }
        )
        .focusable()
        .focused($isFocused)
        .onMoveCommand { direction in
            guard handles.indices.contains(selected) else { return }
            let handle = handles[selected]
            switch direction {
            case .left: move(hue: (handle.hue + 1 - 1.0 / 180).truncatingRemainder(dividingBy: 1), saturation: handle.saturation)
            case .right: move(hue: (handle.hue + 1.0 / 180).truncatingRemainder(dividingBy: 1), saturation: handle.saturation)
            case .up: move(hue: handle.hue, saturation: min(1, handle.saturation + 0.02))
            case .down: move(hue: handle.hue, saturation: max(0, handle.saturation - 0.02))
            @unknown default: break
            }
        }
        .onKeyPress(characters: .decimalDigits) { press in
            guard let number = Int(press.characters), handles.indices.contains(number - 1) else { return .ignored }
            selected = number - 1
            return .handled
        }
        .accessibilityElement()
        .accessibilityLabel("Colors of the theme")
        .accessibilityValue(handles.map(\.hex).joined(separator: ", "))
    }

    private func move(hue: Double, saturation: Double) {
        guard handles.indices.contains(selected) else { return }
        let old = handles[selected]
        handles = handles.enumerated().map { index, handle in
            if index == selected { return HSB(hue: hue, saturation: saturation, brightness: handle.brightness) }
            guard selected == 0 else { return handle }
            return HSB(
                hue: (handle.hue + hue - old.hue + 1).truncatingRemainder(dividingBy: 1),
                saturation: (handle.saturation + saturation - old.saturation).clamped(to: 0...1), brightness: handle.brightness)
        }
        changed()
    }

    private func nearestHandle(to point: CGPoint) -> Int? {
        handles.enumerated()
            .map { ($0.offset, hypot(Self.point(of: $0.element).x - point.x, Self.point(of: $0.element).y - point.y)) }
            .filter { $0.1 < 18 }
            .min { $0.1 < $1.1 }?.0
    }

    private static func hueAndSaturation(at point: CGPoint) -> (Double, Double) {
        let dx = point.x - center.x
        let dy = center.y - point.y
        let turn = atan2(dy, dx) / (2 * .pi)
        return (Double(turn < 0 ? turn + 1 : turn), Double(min(1, hypot(dx, dy) / radius)))
    }

    private static func point(of handle: HSB) -> CGPoint {
        let angle = handle.hue * 2 * .pi
        return CGPoint(x: center.x + cos(angle) * handle.saturation * radius, y: center.y - sin(angle) * handle.saturation * radius)
    }
}

private enum ThemePalette: CaseIterable {
    case bright, soft, gray

    var title: String {
        switch self {
        case .bright: "Bright"
        case .soft: "Soft"
        case .gray: "Gray"
        }
    }

    var colors: [String] {
        switch self {
        case .bright: ["#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F"]
        case .soft: ["#F4C2C2", "#F8D5B5", "#F6E7A8", "#C8E6C0", "#B8E3DC", "#BBD8F2", "#C9C8F2", "#DCC6EE", "#F1C4DD"]
        case .gray: ["#FFFFFF", "#E4E4E4", "#C4C4C4", "#9C9C9C", "#747474", "#4E4E4E", "#2C2C2C", "#000000"]
        }
    }
}

/// A palette's swatches, and No color, which is always there.
private struct Swatches: View {
    let palette: ThemePalette
    let current: HSB?
    let pick: (HSB) -> Void
    let noColor: () -> Void

    var body: some View {
        HStack(spacing: 4.8) {
            Button(action: noColor) {
                Circle()
                    .strokeBorder(Tone.text3, style: StrokeStyle(lineWidth: 1.4, dash: [3, 2]))
                    .frame(width: 22, height: 22)
                    .overlay { if current == nil { ring } }
                    .contentShape(Circle())
            }
            .help("No color")
            .accessibilityLabel("No color")
            .accessibilityAddTraits(current == nil ? .isSelected : [])
            ForEach(palette.colors, id: \.self) { hex in
                if let swatch = HSB(hex: hex) {
                    Button { pick(swatch) } label: {
                        Circle()
                            .fill(swatch.color)
                            .overlay(Circle().strokeBorder(Tone.text.opacity(0.15)))
                            .frame(width: 22, height: 22)
                            .overlay { if current?.hex == swatch.hex { ring } }
                    }
                    .help(hex)
                    .accessibilityLabel("Color \(hex)")
                    .accessibilityAddTraits(current?.hex == swatch.hex ? .isSelected : [])
                }
            }
        }
        .buttonStyle(.plain)
    }

    private var ring: some View {
        Circle().strokeBorder(Tone.text, lineWidth: 2).padding(-3)
    }
}

/// 0 to 100 on a track that shows what it changes. Arrows move by 1, Page Up and Down by 10.
private struct ThemeSlider<Track: View>: View {
    let name: String
    @Binding var value: Int64
    @ViewBuilder let track: () -> Track
    @FocusState private var isFocused: Bool

    private static var knob: CGFloat { 16 }

    var body: some View {
        VStack(spacing: 6) {
            HStack {
                Text(name)
                Spacer()
                Text(value == 0 ? "Off" : "\(value)%").font(Typo.small).foregroundStyle(Tone.text2)
            }
            GeometryReader { geometry in
                let room = max(1, geometry.size.width - Self.knob)
                ZStack(alignment: .leading) {
                    track()
                        .frame(height: 8)
                        .clipShape(Capsule())
                        .overlay(Capsule().strokeBorder(Tone.strongLine))
                    Circle()
                        .fill(.white)
                        .overlay(Circle().strokeBorder(isFocused ? AnyShapeStyle(.tint) : AnyShapeStyle(Tone.strongLine), lineWidth: isFocused ? 2 : 1))
                        .shadow(color: .black.opacity(0.2), radius: 1, y: 1)
                        .frame(width: Self.knob, height: Self.knob)
                        .offset(x: room * CGFloat(value) / 100)
                }
                .frame(height: geometry.size.height)
                .contentShape(Rectangle())
                .gesture(
                    DragGesture(minimumDistance: 0).onChanged { drag in
                        set(Int64((drag.location.x - Self.knob / 2) / room * 100))
                    }
                )
            }
            .frame(height: 20)
            .focusable()
            .focusEffectDisabled()
            .focused($isFocused)
            .onMoveCommand { set(value + ($0 == .right || $0 == .up ? 1 : -1)) }
            .onKeyPress(.pageUp) { set(value + 10); return .handled }
            .onKeyPress(.pageDown) { set(value - 10); return .handled }
        }
        .accessibilityElement()
        .accessibilityLabel(name)
        .accessibilityValue(value == 0 ? "Off" : "\(value) percent")
        .accessibilityAdjustableAction { set(value + ($0 == .increment ? 5 : -5)) }
    }

    private func set(_ new: Int64) {
        value = new.clamped(to: 0...100)
    }
}
