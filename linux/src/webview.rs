//! The web view a prototype runs in. A prototype is a stranger's page, so it gets nothing but its own files:
//! they are served under an address of their own (`Kit::serve`), its policy and a content filter stop every
//! other request, the network session keeps nothing on disk and has only a proxy that isn't there, and
//! windows, downloads, permissions, and other addresses are refused.
//!
//! WebKitGTK is large and many computers don't have it, so the program is not linked to it: it is loaded as
//! the first prototype opens (`Kit::load`), and its objects are used by the names of their properties and
//! signals. `page.js` runs in every document and says what happens there (`Said`, a stranger's text too).

use std::cell::{Cell, RefCell};
use std::ffi::{CStr, CString, c_char, c_int, c_void};
use std::path::{Component, Path, PathBuf};
use std::ptr::null_mut;
use std::rc::Rc;

use gtk::glib::translate::*;
use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use serde_json::{Value, json};

const SCHEME: &str = "tavlane-prototype";
const PAGE: &str = include_str!("page.js");
/// The proxy every request that got through would go to: nothing listens there, and no name is looked up.
const NOWHERE: &CStr = c"http://127.0.0.1:9";

// Addresses

/// The address of a prototype's pages. Each has its own, so what one keeps is not another's.
pub fn start(id: &str) -> Option<String> {
    let fits = (1..=60).contains(&id.len()) && id.chars().all(|c| c.is_ascii_alphanumeric() || c == '-');
    (fits && !id.starts_with('-') && !id.ends_with('-'))
        .then(|| format!("{SCHEME}://{}/index.html", id.to_ascii_lowercase()))
}

/// What is after the address of the prototype `start` is of: the path of one of its files.
fn own<'a>(uri: &'a str, start: &str) -> Option<&'a str> {
    uri.strip_prefix(start.strip_suffix("index.html")?)
}

/// Whether the page, or a frame in it, may go to an address.
fn may_go(uri: &str, start: &str) -> bool {
    own(uri, start).is_some() || matches!(uri, "about:blank" | "about:srcdoc")
}

/// The file an address asks for; none when it is not one of the folder.
fn file_of(uri: &str, start: &str, folder: &Path) -> Option<PathBuf> {
    let path = own(uri, start)?.split(['?', '#']).next()?;
    let path = glib::Uri::unescape_string(path, None::<&str>)?;
    let path = Path::new(if path.is_empty() { "index.html" } else { path.as_str() });
    let plain = path.components().all(|part| matches!(part, Component::Normal(_)));
    let file = folder.join(path).canonicalize().ok().filter(|_| plain)?;
    (file.starts_with(folder.canonicalize().ok()?) && file.is_file()).then_some(file)
}

fn kind_of(file: &Path) -> &'static CStr {
    match file.extension().and_then(|end| end.to_str()).unwrap_or("").to_ascii_lowercase().as_str() {
        "html" => c"text/html",
        "css" => c"text/css",
        "js" => c"text/javascript",
        "json" => c"application/json",
        "svg" => c"image/svg+xml",
        "png" => c"image/png",
        "jpg" | "jpeg" => c"image/jpeg",
        "webp" => c"image/webp",
        "gif" => c"image/gif",
        "woff2" => c"font/woff2",
        _ => c"application/octet-stream",
    }
}

/// What a page's own policy lets it load: its files, and what it made itself.
fn policy(start: &str) -> String {
    let own = start.trim_end_matches("/index.html");
    let all = format!("{own} data: blob:");
    format!(
        "default-src {all} 'unsafe-inline' 'unsafe-eval'; connect-src {all}; frame-src {all}; form-action {own}; base-uri {own}; object-src 'none'"
    )
}

// What the page says

/// An element picked in comment mode: how to find it, its own words, and where it is (JSON).
#[derive(Clone, Debug, PartialEq)]
pub struct Picked {
    pub selector: String,
    pub text: String,
    pub place: String,
}

/// What a page told the app. Anything that runs in it can say these, so each is read as a stranger's text:
/// cut to size, and never more than the few kinds here.
#[derive(Debug, PartialEq)]
pub enum Said {
    /// Escape that the page did not use.
    Escape,
    /// The C key, which the page did not use.
    Comment,
    Error(String),
    Refused(String),
    Picked(Picked),
    /// The pointer is on the pin of this comment; 0 when it left.
    Hover(i64),
    /// The comments whose element is not in the page as it is now.
    Gone(Vec<i64>),
}

impl Said {
    fn read(text: &str) -> Option<Said> {
        if text.len() > 16 * 1024 {
            return None;
        }
        let said: Value = serde_json::from_str(text).ok()?;
        // One line without control characters, at most so long.
        let words = |name: &str, most: usize| -> String {
            let line = said[name].as_str().unwrap_or("").chars().map(|c| if c.is_control() { ' ' } else { c });
            line.collect::<String>().trim().chars().take(most).collect()
        };
        let number = |value: &Value| value.as_i64().filter(|number| (0..=1_000_000).contains(number));
        let some = |text: String| Some(text).filter(|text| !text.is_empty());
        Some(match said["kind"].as_str()? {
            "escape" => Said::Escape,
            "comment" => Said::Comment,
            "error" => Said::Error(some(words("message", 500))?),
            "refused" => Said::Refused(some(words("message", 120))?),
            "hover" => Said::Hover(number(&said["number"])?),
            "gone" => Said::Gone(said["numbers"].as_array()?.iter().take(500).filter_map(number).collect()),
            "picked" => Said::Picked(Picked {
                selector: some(words("selector", 500))?,
                text: words("text", 200),
                place: place_of(&said["place"]).unwrap_or_default(),
            }),
            _ => return None,
        })
    }
}

/// The element's box and where in it the click was, as whole numbers written again here.
fn place_of(place: &Value) -> Option<String> {
    let mut numbers = serde_json::Map::new();
    for name in ["x", "y", "width", "height", "dx", "dy"] {
        if name.starts_with('d') && place[name].is_null() {
            continue;
        }
        let number = place[name].as_f64().filter(|number| number.abs() <= 10_000_000.0)?;
        numbers.insert(name.into(), json!(number.round() as i64));
    }
    Some(Value::Object(numbers).to_string())
}

// The library

type P = *mut c_void;
type Text = *const c_char;
type Serve = unsafe extern "C" fn(P, P);
type Done = unsafe extern "C" fn(P, P, P);

#[link(name = "dl")]
unsafe extern "C" {
    fn dlopen(name: Text, flags: c_int) -> P;
    fn dlsym(library: P, name: Text) -> P;
}

macro_rules! kit {
    ($($name:ident($($arg:ty),*) $(-> $out:ty)?;)*) => {
        /// The functions of WebKitGTK that are used, and two of the libraries it brings along.
        struct Kit { $($name: unsafe extern "C" fn($($arg),*) $(-> $out)?,)* }

        impl Kit {
            fn load() -> Option<Kit> {
                // 2 is RTLD_NOW. The library is never closed: its types stay registered.
                let library = unsafe { dlopen(c"libwebkitgtk-6.0.so.4".as_ptr(), 2) };
                if library.is_null() {
                    return None;
                }
                Some(Kit {
                    $($name: {
                        let at = unsafe { dlsym(library, concat!(stringify!($name), "\0").as_ptr().cast()) };
                        if at.is_null() {
                            return None;
                        }
                        // Its shape is the one in WebKitGTK's own headers.
                        unsafe { std::mem::transmute::<P, unsafe extern "C" fn($($arg),*) $(-> $out)?>(at) }
                    },)*
                })
            }
        }
    };
}

kit! {
    webkit_web_view_get_type() -> usize;
    webkit_web_view_get_settings(P) -> P;
    webkit_web_context_new() -> P;
    webkit_web_context_register_uri_scheme(P, Text, Serve, P, P);
    webkit_web_context_get_security_manager(P) -> P;
    webkit_security_manager_register_uri_scheme_as_secure(P, Text);
    webkit_security_manager_register_uri_scheme_as_cors_enabled(P, Text);
    webkit_network_session_new_ephemeral() -> P;
    webkit_network_session_set_proxy_settings(P, c_int, P);
    webkit_network_proxy_settings_new(Text, P) -> P;
    webkit_network_proxy_settings_free(P);
    webkit_user_content_manager_new() -> P;
    webkit_user_content_manager_register_script_message_handler(P, Text, Text) -> c_int;
    webkit_user_content_manager_add_script(P, P);
    webkit_user_content_manager_add_filter(P, P);
    webkit_user_script_new(Text, c_int, c_int, P, P) -> P;
    webkit_user_script_unref(P);
    webkit_user_content_filter_store_new(Text) -> P;
    webkit_user_content_filter_store_save(P, Text, P, P, Done, P);
    webkit_user_content_filter_store_save_finish(P, P, P) -> P;
    webkit_user_content_filter_unref(P);
    webkit_uri_scheme_request_get_uri(P) -> Text;
    webkit_uri_scheme_request_finish_with_response(P, P);
    webkit_uri_scheme_response_new(P, i64) -> P;
    webkit_uri_scheme_response_set_status(P, u32, Text);
    webkit_uri_scheme_response_set_content_type(P, Text);
    webkit_uri_scheme_response_set_http_headers(P, P);
    soup_message_headers_new(c_int) -> P;
    soup_message_headers_append(P, Text, Text);
    webkit_web_view_load_uri(P, Text);
    webkit_web_view_get_uri(P) -> Text;
    webkit_web_view_evaluate_javascript(P, Text, isize, Text, Text, P, P, P);
    webkit_web_view_get_snapshot(P, c_int, u32, P, Done, P);
    webkit_web_view_get_snapshot_finish(P, P, P) -> P;
    webkit_web_view_terminate_web_process(P);
    webkit_navigation_policy_decision_get_navigation_action(P) -> P;
    webkit_navigation_action_get_request(P) -> P;
    webkit_uri_request_get_uri(P) -> Text;
    webkit_response_policy_decision_is_mime_type_supported(P) -> c_int;
    webkit_policy_decision_use(P);
    webkit_policy_decision_ignore(P);
    webkit_permission_request_deny(P);
    webkit_download_cancel(P);
    jsc_value_is_string(P) -> c_int;
    jsc_value_to_string(P) -> *mut c_char;
}

thread_local! {
    static KIT: Option<Kit> = Kit::load();
    /// The one prototype that is served, by its first address, and the folder its files are in.
    static SERVED: RefCell<Option<(String, PathBuf)>> = const { RefCell::new(None) };
}

fn with<T>(run: impl FnOnce(&Kit) -> T) -> Option<T> {
    KIT.with(|kit| kit.as_ref().map(run))
}

unsafe fn text_of(text: Text) -> String {
    if text.is_null() { String::new() } else { unsafe { CStr::from_ptr(text) }.to_string_lossy().into_owned() }
}

fn c(text: &str) -> CString {
    CString::new(text.replace('\0', " ")).unwrap_or_default()
}

fn pointer(object: &impl IsA<glib::Object>) -> P {
    object.as_ref().as_ptr().cast()
}

/// An object the library just made for us.
unsafe fn object(made: P) -> glib::Object {
    unsafe { from_glib_full(made.cast::<glib::gobject_ffi::GObject>()) }
}

/// Answers a request of a page: a file of the one prototype that is served, else a refusal.
unsafe extern "C" fn serve(request: P, _: P) {
    with(|kit| unsafe {
        let uri = text_of((kit.webkit_uri_scheme_request_get_uri)(request));
        let served = SERVED.with_borrow(|served| {
            let (start, folder) = served.as_ref()?;
            let file = file_of(&uri, start, folder)?;
            Some((std::fs::read(&file).ok()?, kind_of(&file), policy(start)))
        });
        let (status, says) = if served.is_some() { (200, c"OK") } else { (404, c"Not Found") };
        let (bytes, kind, policy) = served.unwrap_or((Vec::new(), c"text/plain", "default-src 'none'".into()));
        let length = bytes.len() as i64;
        let stream = gio::MemoryInputStream::from_bytes(&glib::Bytes::from_owned(bytes));
        let response = (kit.webkit_uri_scheme_response_new)(pointer(&stream), length);
        (kit.webkit_uri_scheme_response_set_status)(response, status, says.as_ptr());
        (kit.webkit_uri_scheme_response_set_content_type)(response, kind.as_ptr());
        // 1 is SOUP_MESSAGE_HEADERS_RESPONSE; the response takes them.
        let headers = (kit.soup_message_headers_new)(1);
        let policy = c(&policy);
        for (name, value) in [
            (c"Content-Security-Policy", policy.as_c_str()),
            // Where "nosniff" looks for it.
            (c"Content-Type", kind),
            (c"X-DNS-Prefetch-Control", c"off"),
            (c"X-Content-Type-Options", c"nosniff"),
            (c"Referrer-Policy", c"no-referrer"),
            // Another version has the same addresses.
            (c"Cache-Control", c"no-store"),
        ] {
            (kit.soup_message_headers_append)(headers, name.as_ptr(), value.as_ptr());
        }
        (kit.webkit_uri_scheme_response_set_http_headers)(response, headers);
        (kit.webkit_uri_scheme_request_finish_with_response)(request, response);
        drop(object(response));
    });
}

type Then = Box<dyn FnOnce(P, P)>;

/// The end of a call that takes its time: `data` is the `Then` it was started with.
unsafe extern "C" fn done(source: P, result: P, data: P) {
    let then = unsafe { Box::from_raw(data.cast::<Then>()) };
    then(source, result);
}

fn waits(then: impl FnOnce(P, P) + 'static) -> P {
    Box::into_raw(Box::new(Box::new(then) as Then)).cast()
}

/// Everything is blocked but the page's own files and what it holds itself.
fn rules() -> String {
    let mut rules = vec![json!({ "trigger": { "url-filter": ".*" }, "action": { "type": "block" } })];
    for own in [SCHEME, "data", "blob", "about"] {
        rules.push(json!({
            "trigger": { "url-filter": format!("^{own}:"), "url-filter-is-case-sensitive": true },
            "action": { "type": "ignore-previous-rules" }
        }));
    }
    Value::Array(rules).to_string()
}

// The web view

pub enum Event {
    Loaded,
    /// The page can't be shown, in words.
    Failed(String),
    /// It asked for an address that is not its own.
    Refused(String),
    Said(Said),
}

pub struct Web {
    pub view: gtk::Widget,
    /// Kept as long as the view: what it runs in.
    _held: [glib::Object; 3],
    /// The filter is in place; before that nothing is loaded.
    ready: Cell<bool>,
    wanted: RefCell<Option<String>>,
    on: Rc<dyn Fn(Event)>,
}

impl Drop for Web {
    fn drop(&mut self) {
        SERVED.set(None);
        with(|kit| unsafe { (kit.webkit_web_view_terminate_web_process)(pointer(&self.view)) });
    }
}

impl Web {
    /// Makes a web view that can load nothing yet; none when WebKitGTK is not on this computer.
    pub fn new(on: impl Fn(Event) + 'static) -> Option<Rc<Web>> {
        let on: Rc<dyn Fn(Event)> = Rc::new(on);
        with(|kit| unsafe {
            let name = c(SCHEME);
            let context = object((kit.webkit_web_context_new)());
            (kit.webkit_web_context_register_uri_scheme)(
                pointer(&context),
                name.as_ptr(),
                serve,
                null_mut(),
                null_mut(),
            );
            let safety = (kit.webkit_web_context_get_security_manager)(pointer(&context));
            (kit.webkit_security_manager_register_uri_scheme_as_secure)(safety, name.as_ptr());
            (kit.webkit_security_manager_register_uri_scheme_as_cors_enabled)(safety, name.as_ptr());

            let session = object((kit.webkit_network_session_new_ephemeral)());
            let proxy = (kit.webkit_network_proxy_settings_new)(NOWHERE.as_ptr(), null_mut());
            // 2 is WEBKIT_NETWORK_PROXY_MODE_CUSTOM.
            (kit.webkit_network_session_set_proxy_settings)(pointer(&session), 2, proxy);
            (kit.webkit_network_proxy_settings_free)(proxy);

            let manager = object((kit.webkit_user_content_manager_new)());
            (kit.webkit_user_content_manager_register_script_message_handler)(
                pointer(&manager),
                c"tavlane".as_ptr(),
                std::ptr::null(),
            );
            // In every frame, before the page's own scripts.
            let source = c(PAGE);
            let script = (kit.webkit_user_script_new)(source.as_ptr(), 0, 0, null_mut(), null_mut());
            (kit.webkit_user_content_manager_add_script)(pointer(&manager), script);
            (kit.webkit_user_script_unref)(script);

            let kind: glib::Type = from_glib((kit.webkit_web_view_get_type)());
            let view = glib::Object::builder_with_type(kind)
                .property("web-context", &context)
                .property("network-session", &session)
                .property("user-content-manager", &manager)
                .build();
            let settings = (kit.webkit_web_view_get_settings)(pointer(&view));
            let settings: glib::Object = from_glib_none(settings.cast::<glib::gobject_ffi::GObject>());
            for off in [
                "enable-developer-extras",
                "enable-webrtc",
                "enable-media-stream",
                "enable-back-forward-navigation-gestures",
                "enable-page-cache",
                "javascript-can-open-windows-automatically",
                "allow-file-access-from-file-urls",
                "allow-universal-access-from-file-urls",
            ] {
                if settings.find_property(off).is_some() {
                    settings.set_property(off, false);
                }
            }
            // A file that doesn't say its encoding: an answer of ours can't.
            settings.set_property("default-charset", "utf-8");
            // The app draws without the GPU, so the page does too.
            let policy = settings.find_property("hardware-acceleration-policy");
            let never = policy.and_then(|policy| glib::EnumClass::with_type(policy.value_type()));
            if let Some(never) = never.and_then(|class| class.to_value_by_nick("never")) {
                settings.set_property_from_value("hardware-acceleration-policy", &never);
            }
            let view = view.downcast::<gtk::Widget>().ok()?;
            guard(&view, &session, &on);
            let own = view.downgrade();
            let says = on.clone();
            manager.connect_local("script-message-received::tavlane", false, move |values| {
                let said = values[1].get::<glib::Object>().ok()?;
                let view = own.upgrade()?;
                with(|kit| {
                    // Only from the prototype's own address.
                    if !SERVED.with_borrow(|s| s.as_ref().is_some_and(|(start, _)| own_page(kit, &view, start))) {
                        return;
                    }
                    if (kit.jsc_value_is_string)(pointer(&said)) == 0 {
                        return;
                    }
                    let text: glib::GString = from_glib_full((kit.jsc_value_to_string)(pointer(&said)));
                    // Not in this call: what is done about it may close the view.
                    if let Some(said) = Said::read(&text) {
                        let says = says.clone();
                        glib::idle_add_local_once(move || says(Event::Said(said)));
                    }
                });
                None
            });
            let web = Rc::new(Web {
                view,
                _held: [context, session, manager.clone()],
                ready: Cell::new(false),
                wanted: RefCell::default(),
                on,
            });

            let folder = glib::user_cache_dir().join("Tavlane/WebFilter");
            let _ = std::fs::create_dir_all(&folder);
            let store = object((kit.webkit_user_content_filter_store_new)(c(&folder.to_string_lossy()).as_ptr()));
            let rules = glib::Bytes::from_owned(rules().into_bytes());
            let own = Rc::downgrade(&web);
            let then = waits(move |store, result| {
                let filter = with(|kit| (kit.webkit_user_content_filter_store_save_finish)(store, result, null_mut()));
                let (Some(filter), Some(web)) = (filter, own.upgrade()) else { return };
                if filter.is_null() {
                    return (web.on)(Event::Failed("The page could not be shown safely, so it was not loaded.".into()));
                }
                with(|kit| {
                    (kit.webkit_user_content_manager_add_filter)(pointer(&manager), filter);
                    (kit.webkit_user_content_filter_unref)(filter);
                });
                web.ready.set(true);
                let wanted = web.wanted.take();
                wanted.inspect(|start| web.go(start));
            });
            let (id, bytes) = (c"tavlane", rules.to_glib_none());
            let bytes: *mut glib::ffi::GBytes = bytes.0;
            (kit.webkit_user_content_filter_store_save)(
                pointer(&store),
                id.as_ptr(),
                bytes.cast(),
                null_mut(),
                done,
                then,
            );
            Some(web)
        })
        .flatten()
    }

    /// Shows a prototype from the first page of a folder.
    pub fn load(&self, id: &str, folder: &str) {
        let Some(start) = start(id) else {
            return (self.on)(Event::Failed("This prototype's id can't be an address.".into()));
        };
        SERVED.set(Some((start.clone(), PathBuf::from(folder))));
        if self.ready.get() {
            self.go(&start);
        } else {
            self.wanted.replace(Some(start));
        }
    }

    fn go(&self, start: &str) {
        with(|kit| unsafe { (kit.webkit_web_view_load_uri)(pointer(&self.view), c(start).as_ptr()) });
    }

    /// How large the page is drawn: at half, it is laid out twice as wide as the view.
    pub fn scale(&self, scale: f64) {
        self.view.set_property("zoom-level", scale);
    }

    /// Tells `page.js` something.
    pub fn tell(&self, message: &Value) {
        let script = c(&format!("window.dispatchEvent(new CustomEvent('tavlane-app', {{ detail: {message} }}))"));
        with(|kit| unsafe {
            let (none, view) = (std::ptr::null(), pointer(&self.view));
            (kit.webkit_web_view_evaluate_javascript)(
                view,
                script.as_ptr(),
                -1,
                none,
                none,
                null_mut(),
                null_mut(),
                null_mut(),
            );
        });
    }

    /// A picture of what the page shows now.
    pub fn picture(&self, then: impl FnOnce(gdk::Texture) + 'static) {
        let then = waits(move |view, result| {
            let made = with(|kit| unsafe { (kit.webkit_web_view_get_snapshot_finish)(view, result, null_mut()) });
            if let Some(made) = made.filter(|made| !made.is_null()) {
                then(unsafe { from_glib_full(made.cast::<gdk::ffi::GdkTexture>()) });
            }
        });
        with(|kit| unsafe { (kit.webkit_web_view_get_snapshot)(pointer(&self.view), 0, 0, null_mut(), done, then) });
    }
}

fn own_page(kit: &Kit, view: &gtk::Widget, start: &str) -> bool {
    own(&unsafe { text_of((kit.webkit_web_view_get_uri)(pointer(view))) }, start).is_some()
}

/// The number of an enumeration's value: its type is the library's, which this program has no name for.
fn number(value: &glib::Value) -> c_int {
    unsafe { glib::gobject_ffi::g_value_get_enum(value.to_glib_none().0) }
}

/// Everything the page may not do.
fn guard(view: &gtk::Widget, session: &glib::Object, on: &Rc<dyn Fn(Event)>) {
    let says = on.clone();
    view.connect_local("decide-policy", false, move |values| {
        let decision = values[1].get::<glib::Object>().ok()?;
        with(|kit| unsafe {
            let at = pointer(&decision);
            let kind = number(&values[2]);
            // 0 is a page or a frame going somewhere, 1 a new window, 2 an answer that came.
            let uri = if kind == 2 {
                String::new()
            } else {
                let action = (kit.webkit_navigation_policy_decision_get_navigation_action)(at);
                text_of((kit.webkit_uri_request_get_uri)((kit.webkit_navigation_action_get_request)(action)))
            };
            let fine = match kind {
                0 => SERVED.with_borrow(|served| served.as_ref().is_some_and(|(start, _)| may_go(&uri, start))),
                // What can't be shown would be a download.
                2 => (kit.webkit_response_policy_decision_is_mime_type_supported)(at) != 0,
                _ => false,
            };
            if fine {
                (kit.webkit_policy_decision_use)(at);
            } else {
                (kit.webkit_policy_decision_ignore)(at);
                says(Event::Refused(if uri.is_empty() {
                    "a download".into()
                } else {
                    uri.chars().take(120).collect()
                }));
            }
        });
        Some(true.to_value())
    });
    session.connect_local("download-started", false, |values| {
        let download = values[1].get::<glib::Object>().ok()?;
        with(|kit| unsafe { (kit.webkit_download_cancel)(pointer(&download)) });
        None
    });
    view.connect_local("permission-request", false, |values| {
        let request = values[1].get::<glib::Object>().ok()?;
        with(|kit| unsafe { (kit.webkit_permission_request_deny)(pointer(&request)) });
        Some(true.to_value())
    });
    // The browser's own menu, its print window, and the whole screen.
    for signal in ["context-menu", "print", "enter-fullscreen"] {
        view.connect_local(signal, false, |_| Some(true.to_value()));
    }
    let says = on.clone();
    view.connect_local("load-changed", false, move |values| {
        // 3 is WEBKIT_LOAD_FINISHED.
        if number(&values[1]) == 3 {
            says(Event::Loaded);
        }
        None
    });
    let says = on.clone();
    view.connect_local("load-failed", false, move |values| {
        let why = values[3].get::<glib::Error>().map(|why| why.to_string()).unwrap_or_default();
        // A page that was sent elsewhere, or that was refused, says so in its own way.
        if !why.contains("cancelled") && !why.contains("interrupted") {
            says(Event::Failed(format!("The page did not load. {why}")));
        }
        Some(true.to_value())
    });
    let says = on.clone();
    view.connect_local("web-process-terminated", false, move |_| {
        says(Event::Failed("The page stopped. Reload starts it again.".into()));
        None
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_page_has_only_its_own_address() {
        let site = start("AB-12").unwrap();
        assert_eq!(site, "tavlane-prototype://ab-12/index.html");
        assert_eq!((start(""), start("-a"), start("a/b"), start("a.b")), (None, None, None, None));
        assert!(may_go("tavlane-prototype://ab-12/two.html?x#y", &site) && may_go("about:blank", &site));
        for other in [
            "https://example.com/",
            "tavlane-prototype://ab-123/index.html",
            "tavlane-prototype://ab-12.example/",
            "file:///etc/passwd",
            "data:text/html,x",
            "javascript:1",
            "mailto:a@b.example",
            "about:config",
        ] {
            assert!(!may_go(other, &site), "{other}");
        }
    }

    #[test]
    fn only_files_of_its_folder_are_served() {
        let around = std::env::temp_dir().join(format!("tavlane-serve-{}", std::process::id()));
        let folder = around.join("run");
        std::fs::create_dir_all(folder.join("css")).unwrap();
        std::fs::write(folder.join("index.html"), "x").unwrap();
        std::fs::write(folder.join("css/a b.css"), "x").unwrap();
        std::fs::write(around.join("secret"), "x").unwrap();
        #[cfg(unix)]
        std::os::unix::fs::symlink(around.join("secret"), folder.join("way.html")).unwrap();
        let site = start("a").unwrap();
        let has = |path: &str| file_of(&format!("tavlane-prototype://a/{path}"), &site, &folder).is_some();
        assert!(has("") && has("index.html?v=1#top") && has("css/a%20b.css"));
        for bad in ["../secret", "%2e%2e/secret", "..%2Fsecret", "/etc/passwd", "css", "none.html", "way.html"] {
            assert!(!has(bad), "{bad}");
        }
        assert!(file_of("tavlane-prototype://b/index.html", &site, &folder).is_none());
        std::fs::remove_dir_all(around).unwrap();
    }

    #[test]
    fn what_a_page_says_is_a_strangers_text() {
        assert_eq!(Said::read(r#"{"kind":"escape"}"#), Some(Said::Escape));
        assert_eq!(Said::read(r#"{"kind":"error","message":" a\nb "}"#), Some(Said::Error("a b".into())));
        assert_eq!(Said::read(r#"{"kind":"hover","number":3}"#), Some(Said::Hover(3)));
        assert_eq!(Said::read(r#"{"kind":"gone","numbers":[1,-2,"x",4]}"#), Some(Said::Gone(vec![1, 4])));
        let picked = r##"{"kind":"picked","selector":"#a","text":"Save","place":{"x":1.6,"y":2,"width":3,"height":4,"dx":5,"more":"x"}}"##;
        let place = json!({ "x": 2, "y": 2, "width": 3, "height": 4, "dx": 5 }).to_string();
        let wanted = Picked { selector: "#a".into(), text: "Save".into(), place };
        assert_eq!(Said::read(picked), Some(Said::Picked(wanted)));
        for bad in ["", "[]", "3", r#"{"kind":"run"}"#, r#"{"kind":"error"}"#, r#"{"kind":"picked","text":"x"}"#] {
            assert_eq!(Said::read(bad), None, "{bad}");
        }
        assert_eq!(Said::read(&format!(r#"{{"kind":"error","message":"{}"}}"#, "x".repeat(20_000))), None);
        let long = Said::read(&format!(r#"{{"kind":"error","message":"{}"}}"#, "\u{e9}".repeat(600)));
        assert!(matches!(long, Some(Said::Error(text)) if text.chars().count() == 500));
    }

    #[test]
    fn the_policy_names_no_other_address() {
        let policy = policy(&start("a").unwrap());
        assert!(policy.starts_with("default-src tavlane-prototype://a data: blob:"));
        assert!(!policy.contains("http") && !policy.contains('*') && !policy.contains("index.html"));
    }
}
