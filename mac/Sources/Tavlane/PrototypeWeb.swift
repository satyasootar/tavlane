import AppKit
import Network
import WebKit

/// Where a prototype's pages are, and what they may ask for. A prototype is a stranger's page: each has an
/// address of its own, and gets the files of its own folder and nothing else. The rules are those of the
/// other apps (`PrototypeSite` in `Prototypes.cs`, `webview.rs`), with their tests: change them together.
nonisolated enum PrototypeSite {
    static let scheme = "tavlane-prototype"

    /// The address of a prototype's first page.
    static func start(_ id: String) -> String? {
        let fits = (1...60).contains(id.utf8.count) && id.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber) || $0 == "-" }
        return fits && !id.hasPrefix("-") && !id.hasSuffix("-") ? "\(scheme)://\(id.lowercased())/index.html" : nil
    }

    /// What is after the prototype's own address: the path of one of its files.
    private static func own(_ address: String, _ start: String) -> Substring? {
        let site = start.dropLast("index.html".count)
        return address.hasPrefix(site) ? address.dropFirst(site.count) : nil
    }

    /// Whether the page, or a frame in it, may go to an address.
    static func mayGo(_ address: String, _ start: String, isFrame: Bool = false) -> Bool {
        own(address, start) != nil || isFrame && ["about:blank", "about:srcdoc"].contains(address)
    }

    /// The file an address asks for; nil when it is not one of the folder.
    static func file(_ address: String, _ start: String, in folder: URL) -> URL? {
        guard let rest = own(address, start), let path = rest.prefix(while: { $0 != "?" && $0 != "#" }).removingPercentEncoding else { return nil }
        let parts = (path.isEmpty ? "index.html" : path).split(separator: "/", omittingEmptySubsequences: false)
        guard !path.contains("\0"), parts.allSatisfy({ !["", ".", ".."].contains($0) }) else { return nil }
        // A link in the folder doesn't lead out of it.
        let root = folder.resolvingSymlinksInPath().path(percentEncoded: false)
        let file = folder.appending(path: parts.joined(separator: "/")).resolvingSymlinksInPath()
        let inside = file.path(percentEncoded: false).hasPrefix(root.hasSuffix("/") ? root : root + "/")
        return inside && (try? file.resourceValues(forKeys: [.isRegularFileKey]))?.isRegularFile == true ? file : nil
    }

    static func kind(_ file: URL) -> String {
        switch file.pathExtension.lowercased() {
        case "html": "text/html; charset=utf-8"
        case "css": "text/css; charset=utf-8"
        case "js": "text/javascript; charset=utf-8"
        case "json": "application/json"
        case "svg": "image/svg+xml"
        case "png": "image/png"
        case "jpg", "jpeg": "image/jpeg"
        case "webp": "image/webp"
        case "gif": "image/gif"
        case "woff2": "font/woff2"
        default: "application/octet-stream"
        }
    }

    /// What a page's own policy lets it load: its files, and what it made itself.
    static func policy(_ start: String) -> String {
        let own = start.dropLast("/index.html".count)
        let all = "\(own) data: blob:"
        return "default-src \(all) 'unsafe-inline' 'unsafe-eval'; connect-src \(all); frame-src \(all); form-action \(own); base-uri \(own); object-src 'none'"
    }

    /// Everything is blocked but the page's own files and what it holds itself.
    static var rules: String {
        let own = [scheme, "data", "blob", "about"].map {
            #"{"trigger":{"url-filter":"^\#($0):","url-filter-is-case-sensitive":true},"action":{"type":"ignore-previous-rules"}}"#
        }
        return "[" + ([#"{"trigger":{"url-filter":".*"},"action":{"type":"block"}}"#] + own).joined(separator: ",") + "]"
    }
}

/// An element picked in comment mode: how to find it, its own words, and where it is (JSON).
nonisolated struct PrototypePick: Equatable {
    let selector: String
    let text: String
    let place: String
}

/// What a page says to the app: read as a stranger's text, cut to size, its numbers written again.
nonisolated enum PrototypeSaid: Equatable {
    case escape, comment
    case error(String), refused(String), picked(PrototypePick), hover(Int), gone([Int])

    init?(_ text: String) {
        guard text.utf8.count <= 16 * 1024,
              case .object(let said)? = try? JSONDecoder().decode(JSONValue.self, from: Data(text.utf8)) else { return nil }
        /// One line without control characters, at most so long.
        func words(_ name: String, _ most: Int) -> String? {
            let line = String(String.UnicodeScalarView((said[name]?.text ?? "").unicodeScalars.map { $0.properties.generalCategory == .control ? " " : $0 }))
            let cut = String(line.trimmingCharacters(in: .whitespaces).prefix(most))
            return cut.isEmpty ? nil : cut
        }
        func number(_ value: JSONValue?) -> Int? {
            guard case .number(let number)? = value, (0...1_000_000).contains(number), number == number.rounded() else { return nil }
            return Int(number)
        }
        switch said["kind"]?.text {
        case "escape": self = .escape
        case "comment": self = .comment
        case "error":
            guard let message = words("message", 500) else { return nil }
            self = .error(message)
        case "refused":
            guard let message = words("message", 120) else { return nil }
            self = .refused(message)
        case "hover":
            guard let number = number(said["number"]) else { return nil }
            self = .hover(number)
        case "gone":
            guard case .array(let numbers)? = said["numbers"] else { return nil }
            self = .gone(numbers.prefix(500).compactMap { number($0) })
        case "picked":
            guard let selector = words("selector", 500) else { return nil }
            self = .picked(PrototypePick(selector: selector, text: words("text", 200) ?? "", place: Self.place(said["place"])))
        default: return nil
        }
    }

    /// The element's box and where in it the click was, as whole numbers; empty when one isn't there.
    private static func place(_ place: JSONValue?) -> String {
        guard case .object(let place)? = place else { return "" }
        var parts: [String] = []
        for name in ["x", "y", "width", "height", "dx", "dy"] {
            if case .number(let number)? = place[name], abs(number) <= 10_000_000 {
                parts.append("\"\(name)\":\(Int(number.rounded()))")
            } else if place[name] != nil || !name.hasPrefix("d") {
                return ""
            }
        }
        return "{" + parts.joined(separator: ",") + "}"
    }
}

enum PrototypeEvent {
    case loaded
    /// The page can't be shown, in words.
    case failed(String)
    /// It asked for an address that is not its own.
    case refused(String)
    case said(PrototypeSaid)
}

/// The web view prototypes run in, shut in: no network, no new windows, no downloads, no permissions, nothing
/// kept on disk. It loads nothing before the filter that blocks every other address is in place.
final class PrototypeWeb: NSObject, WKNavigationDelegate, WKUIDelegate, WKScriptMessageHandler, WKURLSchemeHandler {
    private(set) var view: WKWebView!
    private let happened: (PrototypeEvent) -> Void
    /// The one prototype that is served now.
    private var served: (start: String, folder: URL)?
    private var isReady = false

    init(_ happened: @escaping (PrototypeEvent) -> Void) {
        self.happened = happened
        super.init()
        let configuration = WKWebViewConfiguration()
        let data = WKWebsiteDataStore.nonPersistent()
        // Where a request that got through would go: nothing listens there, and no name is looked up.
        data.proxyConfigurations = [ProxyConfiguration(httpCONNECTProxy: .hostPort(host: "127.0.0.1", port: 9))]
        configuration.websiteDataStore = data
        configuration.setURLSchemeHandler(self, forURLScheme: PrototypeSite.scheme)
        configuration.preferences.javaScriptCanOpenWindowsAutomatically = false
        configuration.mediaTypesRequiringUserActionForPlayback = .all
        let content = configuration.userContentController
        content.addUserScript(WKUserScript(source: Self.script, injectionTime: .atDocumentStart, forMainFrameOnly: false))
        content.add(self, name: "tavlane")
        view = PageView(frame: .zero, configuration: configuration)
        view.navigationDelegate = self
        view.uiDelegate = self
        view.allowsLinkPreview = false
        view.allowsMagnification = false
        view.setAccessibilityLabel("Prototype")
        WKContentRuleListStore.default().compileContentRuleList(forIdentifier: "prototype", encodedContentRuleList: PrototypeSite.rules) { [weak self] rules, error in
            guard let self else { return }
            guard let rules else {
                return self.happened(.failed("The page was not opened, because its address filter could not be set up. \(error?.localizedDescription ?? "")"))
            }
            self.view.configuration.userContentController.add(rules)
            self.isReady = true
            self.go()
        }
    }

    func load(_ id: String, _ folder: URL) {
        guard let start = PrototypeSite.start(id) else { return happened(.failed("The page has no address.")) }
        served = (start, folder)
        go()
    }

    private func go() {
        guard isReady, let start = served?.start, let address = URL(string: start) else { return }
        view.load(URLRequest(url: address, cachePolicy: .reloadIgnoringLocalCacheData))
    }

    /// Ends the page's process: the view and the controller hold each other until then.
    func close() {
        served = nil
        view.stopLoading()
        view.configuration.userContentController.removeAllScriptMessageHandlers()
        view.removeFromSuperview()
        view.navigationDelegate = nil
        view.uiDelegate = nil
    }

    func tell(_ message: [String: Any]) {
        view.evaluateJavaScript("window.dispatchEvent(new CustomEvent('tavlane-app', { detail: \(CoreAnswer.text(message)) }))", completionHandler: nil)
    }

    /// What the page shows now, as a PNG.
    func picture(_ then: @escaping (Data?) -> Void) {
        view.takeSnapshot(with: nil) { image, _ in
            let image = image?.cgImage(forProposedRect: nil, context: nil, hints: nil)
            then(image.flatMap { NSBitmapImageRep(cgImage: $0).representation(using: .png, properties: [:]) })
        }
    }

    // MARK: What the page asks for

    func webView(_ webView: WKWebView, start task: any WKURLSchemeTask) {
        guard let address = task.request.url else { return }
        var (status, kind, policy, bytes) = (404, "text/plain", "default-src 'none'", Data())
        if let served, let file = PrototypeSite.file(address.absoluteString, served.start, in: served.folder), let read = try? Data(contentsOf: file) {
            (status, kind, policy, bytes) = (200, PrototypeSite.kind(file), PrototypeSite.policy(served.start), read)
        }
        let answer = HTTPURLResponse(url: address, statusCode: status, httpVersion: "HTTP/1.1", headerFields: [
            "Content-Type": kind, "Content-Length": String(bytes.count), "Content-Security-Policy": policy, "X-Content-Type-Options": "nosniff",
            "X-DNS-Prefetch-Control": "off", "Referrer-Policy": "no-referrer",
            // Another version has the same addresses.
            "Cache-Control": "no-store",
        ])
        guard let answer else { return }
        task.didReceive(answer)
        task.didReceive(bytes)
        task.didFinish()
    }

    /// Every answer is whole before this can be asked.
    func webView(_ webView: WKWebView, stop task: any WKURLSchemeTask) {}

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        let address = action.request.url?.absoluteString ?? ""
        // No frame to go to is a new window.
        if let served, let frame = action.targetFrame, !action.shouldPerformDownload, PrototypeSite.mayGo(address, served.start, isFrame: !frame.isMainFrame) {
            return .allow
        }
        happened(.refused(action.shouldPerformDownload || address.isEmpty ? "a download" : String(address.prefix(120))))
        return .cancel
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        // What can't be shown would be a download.
        if response.canShowMIMEType { return .allow }
        happened(.refused("a download"))
        return .cancel
    }

    func webView(
        _ webView: WKWebView, decideMediaCapturePermissionsFor origin: WKSecurityOrigin, initiatedBy frame: WKFrameInfo, type: WKMediaCaptureType
    ) async -> WKPermissionDecision { .deny }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) { happened(.loaded) }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) { failed(error) }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) { failed(error) }

    private func failed(_ error: any Error) {
        let error = error as NSError
        // A page that was sent elsewhere (cancelled), or that was refused (interrupted, 102), says so in its own way.
        if error.code == NSURLErrorCancelled || error.code == 102 { return }
        happened(.failed("The page did not load. \(error.localizedDescription)"))
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        happened(.failed("The page stopped. Reload starts it again."))
    }

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, let served, let from = message.frameInfo.request.url?.absoluteString,
              PrototypeSite.mayGo(from, served.start), let text = message.body as? String, let said = PrototypeSaid(text) else { return }
        happened(.said(said))
    }

    /// Without the browser's own menu, which can download and open windows.
    private final class PageView: WKWebView {
        override func willOpenMenu(_ menu: NSMenu, with event: NSEvent) { menu.removeAllItems() }
    }

    /// What runs in every document before its own scripts: errors, comment mode, pins, and the values of
    /// Adjust. The other apps have the same script (`linux/src/page.js`, `PageScript` in `PrototypeWeb.cs`):
    /// change them together.
    private static let script = #"""
(() => {
  "use strict";
  const handler = window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.tavlane;
  const bridge = handler && { postMessage: message => handler.postMessage(JSON.stringify(message)) };
  // A request is refused by the app one at a time; these are not requests, so they are taken away.
  for (const name of ["WebSocket", "WebTransport", "RTCPeerConnection", "webkitRTCPeerConnection"]) {
    try { Object.defineProperty(window, name, { value: undefined, writable: false, configurable: false }); } catch (error) {}
  }
  if (!bridge || window.top !== window) return;
  const post = message => { try { bridge.postMessage(message); } catch (error) {} };

  // Errors of this run, for the "1 error" marker and for the agent that cannot see the page:
  // a script's error, a promise nobody caught, and a file that did not load.
  let errors = 0;
  const report = text => { if (errors++ < 20) post({ kind: "error", message: String(text).slice(0, 500) }); };
  window.addEventListener("error", event => {
    if (event.message) report(event.message + (event.filename ? " (" + event.filename.split("/").pop() + ":" + event.lineno + ")" : ""));
    else if (event.target && event.target !== window) report("Could not load " + (event.target.src || event.target.href || event.target.localName));
  }, true);
  window.addEventListener("unhandledrejection", event =>
    report("Unhandled promise rejection: " + (event.reason && event.reason.message || event.reason)));

  // What the page's own policy stopped: an address outside its files.
  window.addEventListener("securitypolicyviolation", event => post({ kind: "refused", message: String(event.blockedURI).slice(0, 500) }));

  // The app's own layer over the page: the pins of the comments, and a line a screen reader
  // hears. Its parts are in a closed shadow root and styled one by one, so the page's styles
  // don't reach them and a page that forbids inline styles still shows them.
  let layer = null, live = null, pins = [], look = {}, gone = null, timer = 0;
  const overlay = () => {
    if (layer) return;
    layer = document.createElement("tavlane-pins");
    Object.assign(layer.style, { all: "initial", position: "fixed", inset: "0", overflow: "hidden", pointerEvents: "none", zIndex: "2147483647" });
    live = document.createElement("div");
    live.setAttribute("aria-live", "polite");
    Object.assign(live.style, { position: "absolute", width: "1px", height: "1px", overflow: "hidden", clipPath: "inset(50%)" });
    layer.attachShadow({ mode: "closed" }).append(live);
    layer.parts = live.parentNode;
    document.documentElement.append(layer);
  };
  // A pin's corner is on the point of the element that was clicked, wherever that is now.
  const place = () => {
    const missing = [];
    for (const pin of pins) {
      let element = null;
      try { element = document.querySelector(pin.selector); } catch (error) {}
      if (!element) missing.push(pin.number);
      const box = element && element.getBoundingClientRect();
      const seen = box && (box.width || box.height);
      pin.mark.style.display = seen ? "block" : "none";
      if (seen) pin.mark.style.transform = "translate(" + (box.left + Math.min(pin.dx, box.width)) + "px," + (box.top + Math.min(pin.dy, box.height)) + "px)";
    }
    const says = missing.join();
    if (pins.length && says !== gone) { gone = says; post({ kind: "gone", numbers: missing }); }
  };
  let placing = 0;
  const placeSoon = () => { if (pins.length && !placing) placing = requestAnimationFrame(() => { placing = 0; place(); }); };
  window.addEventListener("scroll", placeSoon, true);
  window.addEventListener("resize", placeSoon);
  const size = (pin, large) => { pin.size.style.transform = "scale(" + (large ? 1.2 : 1) / look.scale + ")"; };
  const showPins = message => {
    if (pins.length || message.pins.length) overlay();
    const before = new Set(pins.map(pin => pin.key));
    for (const pin of pins) pin.mark.remove();
    look = { tint: String(message.tint), ink: String(message.ink), scale: Number(message.scale) || 1, motion: message.motion === true };
    pins = message.pins.map(item => {
      let at = {};
      try { at = JSON.parse(item.place) || {}; } catch (error) {}
      const [mark, scaled, face] = [0, 0, 0].map(() => document.createElement("div"));
      const pin = { number: item.number, key: item.number + item.selector, selector: item.selector, dx: Number(at.dx) || 0, dy: Number(at.dy) || 24, mark, size: scaled };
      Object.assign(mark.style, { position: "absolute", left: "0", top: "0", width: "0", height: "0" });
      Object.assign(scaled.style, { position: "absolute", left: "0", bottom: "0", transformOrigin: "0 100%", transition: look.motion ? "transform .12s" : "none" });
      Object.assign(face.style, {
        boxSizing: "border-box", width: "24px", height: "24px", borderRadius: "12px 12px 12px 3px", background: look.tint, color: look.ink,
        font: "700 12px/24px sans-serif", textAlign: "center", boxShadow: "0 2px 8px rgba(0,0,0,.25)",
        cursor: "default", userSelect: "none", pointerEvents: commenting ? "none" : "auto",
      });
      face.textContent = String(item.number);
      face.addEventListener("pointerenter", () => { size(pin, true); post({ kind: "hover", number: item.number }); });
      face.addEventListener("pointerleave", () => { size(pin, false); post({ kind: "hover", number: 0 }); });
      pin.face = face;
      scaled.append(face);
      mark.append(scaled);
      size(pin, false);
      layer.parts.append(mark);
      // A new pin drops into place.
      if (item.drop === true && look.motion && !before.has(pin.key)) {
        face.animate([{ opacity: 0, transform: "translateY(-8px) scale(.6)" }, { opacity: 1, transform: "none" }], { duration: 200, easing: "cubic-bezier(.16,1,.3,1)" });
      }
      return pin;
    });
    gone = null;
    place();
    // Elements move without a scroll too (another screen, a font, a tweak).
    clearInterval(timer);
    if (pins.length) timer = setInterval(place, 250);
  };

  // Comment mode: a click marks the element under it and tells the app, and presses nothing.
  let commenting = false, marked = null, outline = "";
  const unmark = () => { if (marked) { marked.style.outline = outline; marked = null; } };
  const mark = element => {
    unmark();
    if (!(element instanceof Element) || !element.style || element === layer) return;
    marked = element;
    outline = element.style.outline;
    element.style.outline = 2 / (look.scale || 1) + "px solid " + (look.tint || "#2563eb");
  };
  const selectorOf = element => {
    const parts = [];
    for (let at = element; at && at.nodeType === 1 && at !== document.documentElement; at = at.parentElement) {
      if (at.id) { parts.unshift("#" + CSS.escape(at.id)); break; }
      let index = 1;
      for (let before = at.previousElementSibling; before; before = before.previousElementSibling) if (before.localName === at.localName) index++;
      parts.unshift(at.localName + ":nth-of-type(" + index + ")");
    }
    return parts.join(" > ").slice(0, 500) || "html";
  };
  const textOf = element => String(element.innerText || element.getAttribute("aria-label") || element.getAttribute("alt") || element.value || "")
    .trim().replace(/\s+/g, " ").slice(0, 200);
  const pick = (element, x, y) => {
    if (element === layer) return;
    mark(element);
    const box = element.getBoundingClientRect();
    post({
      kind: "picked", selector: selectorOf(element), text: textOf(element),
      place: {
        x: Math.round(box.left + window.scrollX), y: Math.round(box.top + window.scrollY), width: Math.round(box.width), height: Math.round(box.height),
        dx: Math.max(0, Math.round(x === undefined ? 0 : x - box.left)), dy: Math.max(1, Math.round(y === undefined ? Math.min(24, box.height) : y - box.top)),
      },
    });
  };
  // What Tab goes through in comment mode: everything seen that says something, not only controls.
  const step = back => {
    const all = [...document.body.querySelectorAll("*")].filter(element => {
      const box = element.getBoundingClientRect();
      return box.width && box.height && (/^(a|button|input|select|textarea|img|svg|video|canvas)$/.test(element.localName)
        || [...element.childNodes].some(node => node.nodeType === 3 && node.data.trim()));
    });
    if (all.length === 0) return;
    const at = all.indexOf(marked);
    const next = all[at < 0 ? (back ? all.length - 1 : 0) : (at + (back ? all.length - 1 : 1)) % all.length];
    next.scrollIntoView({ block: "nearest" });
    mark(next);
    overlay();
    live.textContent = textOf(next) || next.localName;
  };
  const stop = event => { if (commenting) { event.preventDefault(); event.stopImmediatePropagation(); } };
  for (const type of ["pointerdown", "pointerup", "mousedown", "mouseup", "dblclick", "auxclick", "contextmenu", "submit", "touchstart", "touchend"]) {
    window.addEventListener(type, stop, true);
  }
  window.addEventListener("mouseover", event => { if (commenting) mark(event.target); }, true);
  window.addEventListener("click", event => {
    if (!commenting) return;
    stop(event);
    if (event.target instanceof Element) pick(event.target, event.clientX, event.clientY);
  }, true);
  window.addEventListener("keydown", event => {
    // Esc that the page did not use itself gives the keyboard back to the app's toolbar.
    if (event.key === "Escape" && !event.defaultPrevented) post({ kind: "escape" });
    // With the keyboard: Tab to an element, then Return or Space places the pin.
    else if (commenting && event.key === "Tab") {
      stop(event);
      step(event.shiftKey);
    } else if (commenting && (event.key === "Enter" || event.key === " ") && marked) {
      stop(event);
      pick(marked);
    }
  }, true);
  // C, where nothing is typed and the page has no use for it: comment on something.
  window.addEventListener("keydown", event => {
    const at = event.target;
    if (event.key.toLowerCase() !== "c" || event.ctrlKey || event.altKey || event.metaKey || event.repeat) return;
    if (at instanceof Element && (at.isContentEditable || at.closest("input, textarea, select"))) return;
    setTimeout(() => { if (!event.defaultPrevented) post({ kind: "comment" }); });
  });

  // From the app: comment mode on or off, and "show me the element this comment is about".
  window.addEventListener("tavlane-app", event => {
    const message = event.detail;
    if (!message || typeof message !== "object") return;
    if (message.kind === "mode") {
      commenting = message.comment === true;
      document.documentElement.style.cursor = commenting ? "crosshair" : "";
      for (const pin of pins) pin.face.style.pointerEvents = commenting ? "none" : "auto";
      if (!commenting) unmark();
    } else if (message.kind === "pins" && Array.isArray(message.pins)) {
      showPins(message);
    } else if (message.kind === "hover") {
      for (const pin of pins) size(pin, pin.number === message.number);
    } else if (message.kind === "show" && typeof message.selector === "string") {
      let element = null;
      try { element = document.querySelector(message.selector); } catch (error) {}
      if (!element) return;
      element.scrollIntoView({ block: "center" });
      mark(element);
      if (!commenting) setTimeout(unmark, 1600);
    } else if (message.kind === "tweaks" && message.values && typeof message.values === "object") {
      // The knobs' values: CSS variables on the page's root, and nothing else.
      for (const [name, value] of Object.entries(message.values)) {
        if (name.startsWith("--") && typeof value === "string") document.documentElement.style.setProperty(name, value);
      }
      placeSoon();
    }
  });
})();
"""#
}
