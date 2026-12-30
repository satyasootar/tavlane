//! The pictures of a task: read off the main thread at the size they are shown in, pasted, dropped, or
//! chosen, and one shown large. Where the files are and which are taken is the core's (`attachments.rs`).

use std::collections::HashMap;
use std::path::PathBuf;

use gtk::prelude::*;
use gtk::{gdk, gdk_pixbuf, gio, glib};
use gtk4 as gtk;
use tavlane_core::Attachment;

use crate::{A, dialogs, ui};

/// The most a picture is read at: twice what a text shows, for a screen at 200 percent.
const READ: i32 = 1280;

fn read(path: &str) -> Option<gdk::Texture> {
    let (_, w, h) = gdk_pixbuf::Pixbuf::file_info(path)?;
    let pixels = if w > READ || h > READ {
        gdk_pixbuf::Pixbuf::from_file_at_scale(path, READ, READ, true)
    } else {
        gdk_pixbuf::Pixbuf::from_file(path)
    };
    let pixels = pixels.ok()?;
    let kind = if pixels.has_alpha() { gdk::MemoryFormat::R8g8b8a8 } else { gdk::MemoryFormat::R8g8b8 };
    let (w, h, line) = (pixels.width(), pixels.height(), pixels.rowstride() as usize);
    Some(gdk::MemoryTexture::new(w, h, kind, &pixels.read_pixel_bytes(), line).upcast())
}

pub fn of(app: &A, id: &str) -> Vec<Attachment> {
    app.store.attachments(id.to_string()).unwrap_or_default()
}

/// Reads pictures, then hands them over by name. One that can't be read is left out.
pub fn load(files: Vec<Attachment>, then: impl FnOnce(HashMap<String, gdk::Texture>) + 'static) {
    glib::spawn_future_local(async move {
        let all = move || files.into_iter().filter_map(|file| Some((file.name, read(&file.path)?))).collect();
        if let Ok(pictures) = gio::spawn_blocking(all).await {
            then(pictures);
        }
    });
}

/// Attaches a file to a task: its name there, or a message that says why not.
pub fn attach(app: &A, id: &str, path: &str) -> Option<String> {
    app.act(app.store.add_attachment(id.to_string(), path.to_string())).map(|picture| picture.name)
}

/// Asks for pictures; `then` gets each one's path.
pub fn choose(app: &A, then: impl Fn(&str) + 'static) {
    let filter = gtk::FileFilter::new();
    filter.set_name(Some("Pictures"));
    for kind in ["image/png", "image/jpeg", "image/webp", "image/gif"] {
        filter.add_mime_type(kind);
    }
    let dialog = gtk::FileDialog::builder().title("Attach a picture").default_filter(&filter).build();
    dialog.open_multiple(Some(&app.win), gio::Cancellable::NONE, move |files| {
        let Ok(files) = files else { return };
        for path in files.iter::<gio::File>().flatten().filter_map(|file| file.path()) {
            then(&path.to_string_lossy());
        }
    });
}

/// Takes pictures dropped or pasted anywhere on `on`: `then` gets the path of each one. A pasted one is a
/// file only while `then` runs.
pub fn take(app: &A, on: &impl IsA<gtk::Widget>, then: impl Fn(&str) + 'static) {
    let then = std::rc::Rc::new(then);
    let drop = gtk::DropTarget::new(gdk::FileList::static_type(), gdk::DragAction::COPY);
    let add = then.clone();
    drop.connect_drop(move |_, value, _, _| {
        let Ok(files) = value.get::<gdk::FileList>() else { return false };
        files.files().iter().filter_map(|file| file.path()).for_each(|path| add(&path.to_string_lossy()));
        true
    });
    on.add_controller(drop);

    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let a = app.clone();
    keys.connect_key_pressed(move |_, key, _, mods| {
        let clipboard = a.win.clipboard();
        let formats = clipboard.formats();
        let picture = formats.contains_type(gdk::Texture::static_type()) && !formats.contains_type(glib::Type::STRING);
        if key.to_lower() != gdk::Key::v || !mods.contains(gdk::ModifierType::CONTROL_MASK) || !picture {
            return glib::Propagation::Proceed;
        }
        let then = then.clone();
        glib::spawn_future_local(async move { pasted(&clipboard, move |path| then(path)).await });
        glib::Propagation::Stop
    });
    on.add_controller(keys);
}

/// Hands over the picture on the clipboard as a file, which is there only while `then` runs.
pub async fn pasted(clipboard: &gdk::Clipboard, then: impl FnOnce(&str)) {
    let Ok(Some(texture)) = clipboard.read_texture_future().await else { return };
    let path = folder().join(format!("{}.png", new_name()));
    let to = path.clone();
    if gio::spawn_blocking(move || texture.save_to_png(to)).await.is_ok_and(|saved| saved.is_ok()) {
        then(&path.to_string_lossy());
    }
    let _ = std::fs::remove_file(path);
}

/// Where pictures wait for a task that isn't made yet, for this run of the app.
fn folder() -> PathBuf {
    let folder = std::env::temp_dir().join(format!("tavlane-{}", std::process::id()));
    let _ = std::fs::create_dir_all(&folder);
    folder
}

fn new_name() -> String {
    glib::uuid_string_random().replace('-', "")
}

/// Keeps a copy of a picture for a task that isn't made yet, named as the core names them, or says why not.
pub fn keep(app: &A, path: &str) -> Option<Attachment> {
    let answer = tavlane_core::ffi::call(&app.store, "check_attachment", &serde_json::json!({ "path": path }));
    let Some(end) = answer["ok"].as_str() else {
        app.error(answer["error"]["message"].as_str().unwrap_or("This picture can't be added."));
        return None;
    };
    let name = format!("{}.{end}", new_name());
    let to = folder().join(&name);
    let size = std::fs::copy(path, &to).ok()?;
    Some(Attachment { name, path: to.to_string_lossy().into_owned(), size, media_type: format!("image/{end}") })
}

/// Takes the folder of `keep` away as the app closes.
pub fn forget() {
    let _ = std::fs::remove_dir_all(std::env::temp_dir().join(format!("tavlane-{}", std::process::id())));
}

/// A picture in a window of its own, with Delete.
pub fn large(app: &A, id: &str, name: &str) {
    let Some(file) = of(app, id).into_iter().find(|file| file.name == name) else { return };
    let (window, body) = dialogs::modal(app, "Picture", -1);
    window.set_resizable(true);
    window.set_default_size(960, 680);
    let shown = gtk::Picture::for_filename(&file.path);
    shown.set_vexpand(true);
    shown.set_content_fit(gtk::ContentFit::ScaleDown);
    body.append(&shown);
    let row = ui::hbox(8);
    row.append(&ui::spacer());
    let (a, id, weak) = (app.clone(), id.to_string(), window.downgrade());
    row.append(&ui::text_button("Delete…", "pill", move || {
        // The question is in the window under this one.
        if let Some(window) = weak.upgrade() {
            window.close();
        }
        let (a, id, name) = (a.clone(), id.clone(), file.name.clone());
        dialogs::confirm(&a.clone(), "Delete this picture?", "This cannot be undone.", "Delete", move || {
            let bare = |text: &str| {
                let lines = text.split('\n').filter(|line| crate::markdown::picture(line) != Some(&name));
                lines.collect::<Vec<_>>().join("\n")
            };
            a.edit_task(&id, |task| (task.notes, task.how_to_test) = (bare(&task.notes), bare(&task.how_to_test)));
            a.act(a.store.remove_attachment(id.clone(), name.clone()));
        });
    }));
    let weak = window.downgrade();
    row.append(&ui::text_button("Close", "pill", move || {
        if let Some(window) = weak.upgrade() {
            window.close();
        }
    }));
    body.append(&row);
    window.present();
}
