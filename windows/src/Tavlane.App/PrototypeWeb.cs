using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// The one web view prototypes run in (WebView2). It is made the first time a prototype is opened,
/// never at launch or for the list, reused for every prototype after that by sending it to the next
/// address, suspended while no prototype is on screen, and closed a minute after the prototype page
/// was left (<see cref="WebViewLifetime"/> decides; this only does what it says).
///
/// A prototype is a page written by an agent, so it is run as a stranger's page:
/// - It is served from its own folder at its own address (<see cref="PrototypeSite"/>), so the web
///   view keeps its stored data apart from every other prototype's.
/// - Everything it asks for that is not one of its own files is refused before it leaves the app
///   (<c>WebResourceRequested</c> on every request), and so is going anywhere else, a new window, a
///   download, any permission (camera, location, clipboard, …), and handing an address to another
///   program. The browser is also started unable to look any name up, which covers what is not a
///   request (a web socket).
/// - The app gives the page nothing of its own: no host objects, no developer tools, no browser
///   menu or shortcuts (they offer Save as, Print, View source, Inspect). What the page sends the
///   app (<c>WebMessageReceived</c>) is read as a stranger's text.
/// </summary>
public sealed class PrototypeWeb
{
    /// How much a prototype's pages may keep in the web view's storage.
    private const long StorageQuota = 5 * 1024 * 1024;

    /// What the browser is started with: no name is ever looked up, so nothing reaches a server by
    /// name whatever asks (the addresses of prototypes are served from their folders and need no
    /// lookup); the cache for web files is one megabyte, since local files gain nothing from it;
    /// compiled shaders are not kept on disk.
    private const string BrowserArguments =
        "--host-resolver-rules=\"MAP * ~NOTFOUND\" --disk-cache-size=1048576 --disable-gpu-shader-disk-cache";

    /// Runs in every document before its own scripts.
    private const string PageScript = """
        (() => {
          "use strict";
          const bridge = window.chrome && window.chrome.webview;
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
                font: "700 12px/24px 'Segoe UI Variable Text', 'Segoe UI', sans-serif", textAlign: "center", boxShadow: "0 2px 8px rgba(0,0,0,.25)",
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
          bridge.addEventListener("message", event => {
            const message = event.data;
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
        """;

    private static CoreWebView2Environment? environment;

    private readonly MainWindow shell;
    private readonly Grid host = new();
    private readonly WebViewLifetime lifetime = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private WebView2? view;
    private Task<WebView2?>? making;
    private string? mappedHost;
    private PrototypeFit fit = new(PrototypeFit.Desktop, 800, 1);
    /// Counts the loads asked for: an older one's late answer is dropped.
    private int loads;

    public PrototypeWeb(MainWindow shell)
    {
        this.shell = shell;
        host.Id("prototype-web-host", "Prototype page");
        clock.Tick += (_, _) => Tick();
        errorsSettle.Tick += (_, _) =>
        {
            errorsSettle.Stop();
            if (IsLoaded) ErrorsSettled?.Invoke(errors.ToList());
        };
    }

    /// The kept panel the web view sits in. The web view is added to it when it is made and taken
    /// out when it is closed, and is never moved anywhere else.
    public FrameworkElement Element => host;

    /// What is loaded, or being loaded: the prototype, its version and variant.
    public (string Id, long Version, string Variant)? Shown { get; private set; }
    public bool IsLoaded { get; private set; }
    /// Why the page isn't showing, in words for the user; null while all is well.
    public string? Problem { get; private set; }
    /// The requests refused in this load, and the first of them.
    public int Refused { get; private set; }
    public string? FirstRefused { get; private set; }

    /// The load's state changed (loaded, failed, something refused): the page's toolbar redraws.
    public event Action? Changed;
    /// Esc in the page, not used by the page.
    public event Action? Escaped;
    /// In comment mode an element of the page was picked.
    public event Action<PageMessage>? Picked;
    /// C in the page, not used by the page.
    public event Action? CommentKey;
    /// The pointer is on this comment's pin; 0 when it left.
    public event Action<long>? Hovered;
    /// The comments whose element the page doesn't have as it is now.
    public event Action<IReadOnlyList<long>>? Gone;
    /// The errors of this run so far, a moment after the page loaded or the last of them came.
    public event Action<IReadOnlyList<string>>? ErrorsSettled;

    private readonly List<string> errors = new();
    private readonly DispatcherTimer errorsSettle = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool commenting;

    /// Comment mode: a click in the page marks an element and presses nothing.
    public bool Commenting
    {
        get => commenting;
        set
        {
            commenting = value;
            Post(new { kind = "mode", comment = value });
        }
    }

    /// Scrolls the page to the element a comment is about and outlines it. The selector was the
    /// page's own answer once; the page looks it up and nothing else is done with it.
    public void Point(string selector) => Post(new { kind = "show", selector });

    /// A comment's pin in the page: on the element it is about, where that was clicked. `Drop` is a
    /// pin just placed, which falls into its place.
    public sealed record Pin(long Number, string Selector, string Place, bool Drop = false);

    private IReadOnlyList<Pin> pins = Array.Empty<Pin>();
    private string pinsStamp = "";

    /// The pins the page shows. They are drawn in the page, so they scroll with it and are never under it.
    public void SetPins(IReadOnlyList<Pin> wanted)
    {
        pins = wanted;
        var stamp = $"{string.Join('|', wanted)}|{fit.Scale}|{Ui.ToHex(Theme.Accent.Color)}|{Ui.ToHex(Theme.Page.Color)}|{Motion.Enabled}";
        if (stamp == pinsStamp) return;
        pinsStamp = stamp;
        PostPins();
    }

    /// The page makes the pin of the comment under the pointer larger; 0 is none.
    public void Hover(long number) => Post(new { kind = "hover", number });

    private void PostPins() => Post(new
    {
        kind = "pins",
        tint = Ui.ToHex(Theme.Accent.Color),
        ink = Ui.ToHex(Theme.Page.Color),
        scale = fit.Scale,
        motion = Motion.Enabled,
        pins = pins.Select(pin => new { number = pin.Number, selector = pin.Selector, place = pin.Place, drop = pin.Drop }),
    });

    private IReadOnlyDictionary<string, string> variables = new Dictionary<string, string>();

    /// The CSS variables the page's tweaks are at (<see cref="PrototypeTweaks.Variables"/>). The
    /// page gets them when they change, and every new document gets them as it starts.
    public void SetVariables(IReadOnlyDictionary<string, string> values)
    {
        if (values.Count == variables.Count && values.All(value => variables.TryGetValue(value.Key, out var now) && now == value.Value)) return;
        variables = values;
        if (values.Count > 0) Post(new { kind = "tweaks", values });
    }

    /// What every new document is told: it starts out of comment mode and at the file's own values.
    private void Resend()
    {
        // First: the pins bring the accent the mark in comment mode is drawn in.
        PostPins();
        if (commenting) Post(new { kind = "mode", comment = true });
        if (variables.Count > 0) Post(new { kind = "tweaks", values = variables });
    }

    private void Post(object message)
    {
        if (mappedHost is null || view?.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception error) when (IsBrowserError(error)) { }
    }

    /// The page's own size, and how much smaller it is drawn. Its layout is done once per call, at the
    /// real width; drawing it smaller is the compositor's.
    public void Place(PrototypeFit wanted)
    {
        if (wanted == fit && !double.IsNaN(host.Width)) return;
        fit = wanted;
        host.Width = fit.Width;
        host.Height = fit.Height;
        host.CornerRadius = new CornerRadius(8 / fit.Scale);
        host.RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = fit.Scale, ScaleY = fit.Scale };
        // A pin keeps its size however small the page is drawn.
        SetPins(pins);
    }

    /// Loads a version of a prototype from its first page: opening it, Reload, another version.
    /// <param name="picture">Where to keep a picture of the page for its card; null takes none.</param>
    public async Task Show(Prototype prototype, long version, string variant, string? picture = null, string? largePicture = null)
    {
        var load = ++loads;
        pictureFile = picture;
        largePictureFile = largePicture;
        var watch = Stopwatch.StartNew();
        Shown = (prototype.Id, version, variant);
        IsLoaded = false;
        Problem = null;
        Refused = 0;
        FirstRefused = null;
        errors.Clear();
        errorsSettle.Stop();
        Changed?.Invoke();

        string folder;
        if (PrototypeSite.Host(prototype.Id) is not { } name)
        {
            Fail("This prototype's id can't be an address.");
            return;
        }
        try
        {
            // Asked for before every load: the core keeps one run folder per prototype and makes it again when it is gone.
            folder = shell.Model.Store.PrototypeFolder(prototype.Id, version, variant);
        }
        catch (CoreException error)
        {
            Fail(error.UserMessage);
            return;
        }

        var first = lifetime.Open();
        if (first || making is null) making = Make();
        clock.Start();
        var web = await making;
        if (load != loads) return;
        if (web is null)
        {
            Changed?.Invoke();
            return;
        }
        try
        {
            var core = web.CoreWebView2;
            // One address is served at a time: the one before goes, so its files can't be asked for by this page.
            if (mappedHost is { } before) core.ClearVirtualHostNameToFolderMapping(before);
            // Deny: no other origin may read this folder's files, not even as an image or a script.
            // The page's own requests are same-origin and are not held back by it.
            core.SetVirtualHostNameToFolderMapping(name, folder, CoreWebView2HostResourceAccessKind.Deny);
            mappedHost = name;
            // A new version has the same addresses: nothing kept from the one before may answer for it.
            await Protocol(core, "Network.clearBrowserCache", "{}");
            await Protocol(core, "Storage.overrideQuotaForOrigin",
                JsonSerializer.Serialize(new { origin = PrototypeSite.Origin(name), quotaSize = StorageQuota }));
            if (load != loads) return;
            started = (watch, first);
            core.Navigate(PrototypeSite.Start(name));
        }
        catch (Exception error) when (IsBrowserError(error))
        {
            Fail("The page could not be shown. " + error.Message);
        }
    }

    /// Removes what the shown prototype's pages kept (local storage, databases, caches) and loads it again.
    public async Task ClearStoredData(Prototype prototype)
    {
        if (view?.CoreWebView2 is not { } core || PrototypeSite.Host(prototype.Id) is not { } name || Shown is not { } shown) return;
        await Protocol(core, "Storage.clearDataForOrigin", JsonSerializer.Serialize(new { origin = PrototypeSite.Origin(name), storageTypes = "all" }));
        await Show(prototype, shown.Version, shown.Variant);
    }

    public void Focus()
    {
        if (view is not null && IsLoaded) view.Focus(FocusState.Programmatic);
    }

    private (Stopwatch Watch, bool First)? started;

    private async Task<WebView2?> Make()
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var data = PrototypeSite.DataFolder(shell.Launch.StorePath, shell.Launch.IsTest,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            Directory.CreateDirectory(data);
            // An unpackaged app names the folder itself; left alone, WebView2 would put it beside the executable.
            environment ??= await CoreWebView2Environment.CreateWithOptionsAsync("", data,
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = BrowserArguments, ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay });
            var made = new WebView2().Id("prototype-web", "Prototype");
            view = made;
            host.Children.Add(made);
            await made.EnsureCoreWebView2Async(environment);
            Guard(made.CoreWebView2);
            FollowTheme();
            await made.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PageScript);
            Program.Log($"PROTOTYPE web view made in {watch.ElapsedMilliseconds} ms");
            return made;
        }
        catch (Exception error) when (IsBrowserError(error))
        {
            Close();
            Problem = "Prototypes run in Microsoft Edge WebView2, which could not be started on this PC. " + error.Message;
            return null;
        }
    }

    /// A page that has a dark look shows it with the app's, not with Windows'.
    public void FollowTheme()
    {
        if (view?.CoreWebView2 is { } core) core.Profile.PreferredColorScheme = Ui.IsDark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    /// Everything the page may not do. Each handler refuses; none of them answers a request itself.
    private void Guard(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.AreHostObjectsAllowed = false;
        // The app shows the files (Code) and records the errors; the browser's own tools would add
        // a second window that can open files and addresses.
        settings.AreDevToolsEnabled = false;
        // The browser's menu and shortcuts: Save as, Print, View source, Inspect, Back, Refresh, Find.
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        // The page's own alert and confirm boxes stay: they are part of a prototype.
        settings.IsWebMessageEnabled = true;

        // Every request, from the page, its frames, and its workers. One of its own files passes
        // untouched to the folder the address is mapped to; anything else gets an answer here, so
        // it never reaches the network or the disk.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (mappedHost is { } own && PrototypeSite.Allows(e.Request.Uri, own)) return;
            e.Response = environment!.CreateWebResourceResponse(null, 403, "Refused", "");
            Refused++;
            FirstRefused ??= Cut(e.Request.Uri);
            Changed?.Invoke();
        };
        core.NavigationStarting += (_, e) =>
        {
            if (mappedHost is not { } own || !PrototypeSite.AllowsNavigation(e.Uri, own, frame: false)) e.Cancel = Refuse(e.Uri);
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (mappedHost is not { } own || !PrototypeSite.AllowsNavigation(e.Uri, own, frame: true)) e.Cancel = Refuse(e.Uri);
        };
        // Handled with no window given: none opens.
        core.NewWindowRequested += (_, e) => e.Handled = Refuse(e.Uri);
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = Refuse(e.DownloadOperation.Uri);
        };
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        // mailto:, ms-settings:, and the like would start another program.
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = Refuse(e.Uri);
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                Fail($"The page did not load ({e.WebErrorStatus}).");
                return;
            }
            IsLoaded = true;
            Resend();
            errorsSettle.Stop();
            errorsSettle.Start();
            if (started is { } load)
            {
                started = null;
                Program.Log($"PROTOTYPE opened in {load.Watch.ElapsedMilliseconds} ms{(load.First ? " (first open, with the web view's start)" : "")}");
                // Of the first screen only, not of each page gone to after it.
                TakePictureSoon();
            }
            Changed?.Invoke();
        };
        // As soon as the page's own markup is there, so it isn't drawn at other values first.
        core.DOMContentLoaded += (_, _) => Resend();
        core.ProcessFailed += (_, e) =>
        {
            // Without its browser the web view is gone; the next load makes a new one. Any other
            // process (the page's own) is started again by the next load.
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) Close();
            Fail("The page stopped. Reload starts it again.");
        };
        core.WebMessageReceived += (_, e) =>
        {
            // Whatever runs in the page can send these. Each is read as a stranger's text, from the
            // prototype's own address only, and can do no more than the few things named here.
            if (mappedHost is not { } own || !PrototypeSite.Allows(e.Source, own)) return;
            PageMessage? message;
            try
            {
                message = PageMessage.Read(e.WebMessageAsJson);
            }
            catch (Exception error) when (IsBrowserError(error))
            {
                return;
            }
            switch (message?.Kind)
            {
                case PageMessage.Escape:
                    Escaped?.Invoke();
                    break;
                case PageMessage.Error:
                    // The core keeps 20; the same message twice says nothing more.
                    if (errors.Count >= 20 || errors.Contains(message.Text)) break;
                    errors.Add(message.Text);
                    errorsSettle.Stop();
                    errorsSettle.Start();
                    break;
                case PageMessage.Picked:
                    // Only while the app itself is in comment mode: a page can't open the comment box.
                    if (commenting) Picked?.Invoke(message);
                    break;
                case PageMessage.Comment:
                    CommentKey?.Invoke();
                    break;
                case PageMessage.Hover:
                    Hovered?.Invoke(message.Number);
                    break;
                case PageMessage.Gone:
                    Gone?.Invoke(message.Numbers);
                    break;
            }
        };
    }

    private bool Refuse(string address)
    {
        Refused++;
        FirstRefused ??= Cut(address);
        Changed?.Invoke();
        return true;
    }

    private static string Cut(string address) => address.Length > 120 ? address[..120] + "\u2026" : address;

    private void Fail(string problem)
    {
        Problem = problem;
        IsLoaded = false;
        Changed?.Invoke();
    }

    private void Tick()
    {
        var minimized = shell.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        // Behind Code it is suspended as in a minimized window: it goes on where it was, and isn't closed.
        switch (lifetime.Next(shell.Model.ShowsPrototype, shell.AppWindow.IsVisible && !minimized && host.Visibility == Visibility.Visible))
        {
            case WebViewStep.Suspend:
                _ = Suspend();
                break;
            case WebViewStep.Close:
                Close();
                // Nothing is loaded any more: the next prototype opened, the same one included, starts fresh.
                Shown = null;
                Program.Log("PROTOTYPE web view closed");
                break;
        }
    }

    private async Task Suspend()
    {
        try
        {
            if (view?.CoreWebView2 is { } core) await core.TrySuspendAsync();
        }
        catch (Exception error) when (IsBrowserError(error))
        {
            // Still on screen, or closing: it stays as it is until it is closed.
        }
    }

    /// Closes the web view and gives its memory back. The next load makes a new one.
    public void Close()
    {
        clock.Stop();
        lifetime.Closed();
        if (view is { } old)
        {
            host.Children.Remove(old);
            try { old.Close(); }
            catch (Exception error) when (IsBrowserError(error)) { }
        }
        view = null;
        making = null;
        mappedHost = null;
        started = null;
        IsLoaded = false;
        errorsSettle.Stop();
    }

    private string? pictureFile;
    private string? largePictureFile;

    private void TakePictureSoon() => _ = TakePicture(loads);

    private async Task TakePicture(int load)
    {
        if (pictureFile is not { } file) return;
        // Once the page has drawn itself.
        await Task.Delay(700);
        if (load != loads || !IsLoaded || commenting || host.Visibility != Visibility.Visible
            || view is not { IsLoaded: true, CoreWebView2: { } core }) return;
        try
        {
            // The canvas shows it the next time the page is drawn.
            await PrototypePictures.Save(core, file, largePictureFile);
        }
        catch (Exception error) when (IsBrowserError(error))
        {
            // No picture this time: the card keeps the one it had.
        }
    }

    /// Settings › Clear prototype data, while a web view is there: everything every page kept and
    /// the browser's cache. False when there is no web view, and the folder itself can go.
    public async Task<bool> ClearAllData()
    {
        if (view?.CoreWebView2 is not { } core) return false;
        await core.Profile.ClearBrowsingDataAsync();
        return true;
    }

    private static async Task Protocol(CoreWebView2 core, string method, string parameters)
    {
        try
        {
            await core.CallDevToolsProtocolMethodAsync(method, parameters);
        }
        catch (Exception error) when (IsBrowserError(error))
        {
            // A browser without this method: the page still runs, without that one extra.
        }
    }

    /// WebView2's calls come through COM and fail with whatever the browser's state turns into (a
    /// COMException, an invalid cast on a closed object, a missing file for a missing runtime). A
    /// failure of the embedded browser must never close the app, so all of them are caught here.
    private static bool IsBrowserError(Exception error) => error is not OutOfMemoryException;
}
