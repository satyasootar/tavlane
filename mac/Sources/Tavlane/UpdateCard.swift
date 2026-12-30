import SwiftUI
import TavlaneCore

/// How far a new version is. The card over the sidebar's bottom icons is the one place that says so.
enum UpdateNews {
    case available(AppUpdate)
    case downloading(AppUpdate, Double)
    /// Downloaded and checked, in this folder.
    case ready(AppUpdate, URL)
    case failed(AppUpdate, String)

    var title: String {
        switch self {
        case .available(let update): "Version \(update.version) is available"
        case .downloading(let update, _): "Downloading version \(update.version)"
        case .ready(let update, _): "Version \(update.version) is ready"
        case .failed: "The update couldn’t be downloaded"
        }
    }
}

struct UpdateCard: View {
    let model: AppModel
    let news: UpdateNews
    @Environment(\.sidebarInk) private var ink

    var body: some View {
        let ink = ink ?? .plain
        let shape = RoundedRectangle(cornerRadius: 8, style: .continuous)
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .top, spacing: 4) {
                Text(news.title).font(Typo.textStrong).foregroundStyle(ink.title).fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                if case .downloading = news {} else {
                    Button { model.updateNews = nil } label: { Image(systemName: "xmark").font(.system(size: 9, weight: .semibold)) }
                        .buttonStyle(.plain)
                        .foregroundStyle(ink.text)
                        .help("Not now")
                        .accessibilityLabel("Not now")
                }
            }
            switch news {
            case .available(let update):
                Button(AppModel.canInstallUpdates ? "Download" : "Open the download page") { model.downloadUpdate(update) }.control()
            case .downloading(let update, let part):
                ProgressView(value: part).controlSize(.small)
                Button("Cancel") { model.cancelUpdate(update) }.control(.quiet)
            case .ready(_, let folder):
                Button("Restart") { model.installUpdate(from: folder) }.control(.primary)
            case .failed(let update, let why):
                Text(why).font(Typo.small).foregroundStyle(ink.text).fixedSize(horizontal: false, vertical: true)
                Button("Try again") { model.downloadUpdate(update) }.control()
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(ink.card, in: shape)
        .overlay { shape.strokeBorder(ink.line) }
        .padding(.horizontal, 8)
        .padding(.bottom, 8)
        .transition(.opacity)
        .onAppear { AppModel.announce(news.title) }
    }
}
