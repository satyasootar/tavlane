//! New project: one column of 460 px over the page it was opened from, or the whole window while there is
//! no project yet. The page is kept when it is left, with what was written, until Create saves it. Create
//! is never disabled: it goes to the first field that needs something and says why under it.

use std::cell::{Cell, RefCell};
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{NewProject, Priority, Project, ProjectStore, TaskItem, TaskKind, TaskStatus, ThemeMode};

use crate::history::counted;
use crate::project_settings::{in_field, labelled, lines, theme_dot};
use crate::{A, Over, View, assets, dialogs, overview, pickers, toasts, ui, wrap};

/// How many characters of a README are taken.
const README: usize = 600;

// ---- what is read from a folder, without a widget ----

/// `~/code/notes`, as the page writes it, with the home folder's own path.
fn full(folder: &str) -> String {
    let folder = folder.trim();
    match folder.strip_prefix("~/") {
        Some(rest) => glib::home_dir().join(rest).to_string_lossy().into_owned(),
        None => folder.into(),
    }
}

/// `/home/ada/field-notes` is "Field notes".
fn name_of(folder: &str) -> String {
    let last = folder.trim_end_matches('/').rsplit('/').next().unwrap_or_default();
    let words: Vec<&str> =
        last.split(|c: char| c.is_whitespace() || "-_.".contains(c)).filter(|word| !word.is_empty()).collect();
    let words = words.join(" ");
    let mut letters = words.chars();
    letters.next().map_or(String::new(), |first| first.to_uppercase().chain(letters).collect())
}

/// Whether a line of a README says nothing by itself: a title, a badge, a picture, a rule, or code.
fn skipped(line: &str) -> bool {
    let line = line.trim_start();
    let rest = line.trim_start_matches('#');
    let marks = line.len() - rest.len();
    let title = (1..=6).contains(&marks) && (rest.is_empty() || rest.starts_with(char::is_whitespace));
    title
        || ["<", "![", "[![", "---", "===", "***", "```"].iter().any(|mark| line.starts_with(mark))
        || (line.starts_with('[') && line.contains("]:"))
}

/// The first paragraph of a README that says something.
fn first_lines(readme: &str) -> String {
    let quiet = |line: &&str| line.trim().is_empty() || skipped(line);
    let said: Vec<&str> = readme.lines().skip_while(quiet).take_while(|line| !quiet(line)).map(str::trim).collect();
    let text = said.join("\n");
    let Some((end, _)) = text.char_indices().nth(README) else { return text };
    format!("{}…", &text[..text[..end].rfind(' ').unwrap_or(end)])
}

/// What the core says about a folder: the project linked to it already, or why it can't be linked.
#[derive(Clone, Default)]
struct Look {
    problem: String,
    linked: Option<String>,
    readme: bool,
}

fn look(store: &ProjectStore, folder: &str) -> Look {
    match store.check_project_folder(folder.into()) {
        Ok(found) => {
            let readme = Path::new(folder).join("README.md").is_file();
            Look { problem: String::new(), linked: found.linked_to, readme }
        }
        Err(error) => Look { problem: error.to_string(), ..Look::default() },
    }
}

/// The file to start from, read and checked but not brought in yet.
#[derive(Clone)]
struct Chosen {
    says: String,
    content: String,
    projects: u32,
    tasks: u32,
}

fn chosen(store: &ProjectStore, path: &Path) -> Result<Chosen, String> {
    let content = std::fs::read_to_string(path).map_err(|error| format!("Couldn't read it: {error}"))?;
    let has = store.check_import_file(content.clone()).map_err(|error| error.to_string())?;
    let name = path.file_name().unwrap_or_default().to_string_lossy();
    let projects = match has.projects {
        0 => String::new(),
        count => format!("{} and ", counted(count.into(), "project")),
    };
    let says = format!("{name}, {projects}{}", counted(has.tasks.into(), "task"));
    Ok(Chosen { says, content, projects: has.projects, tasks: has.tasks })
}

// ---- the page ----

pub struct Page {
    root: gtk::Widget,
    /// Its icon, colours, and theme; the texts are in the fields.
    draft: RefCell<Project>,
    icon: gtk::Button,
    name: gtk::Entry,
    key: gtk::Entry,
    theme: gtk::Button,
    folder: gtk::Entry,
    notes: gtk::TextView,
    readme: gtk::Button,
    empty: gtk::Button,
    import: gtk::Button,
    file: gtk::Box,
    file_name: gtk::Label,
    choose: gtk::Button,
    /// What is under the name, the folder, and the file.
    name_says: gtk::Box,
    folder_says: gtk::Box,
    file_says: gtk::Box,
    brand: gtk::Box,
    cancel: gtk::Button,
    create: gtk::Button,
    /// The key was written by hand: it no longer follows the name.
    own_key: Cell<bool>,
    writing: Cell<bool>,
    imports: Cell<bool>,
    chosen: RefCell<Option<Chosen>>,
    pause: RefCell<Option<glib::SourceId>>,
    creating: Cell<bool>,
}

pub fn open(app: &A) {
    app.open_over(Over::NewProject);
}

/// Shows the page: the kept one, or a new one.
pub fn build(app: &A) {
    let kept = app.new_project.borrow().clone();
    let page = kept.unwrap_or_else(|| {
        let page = make(app);
        app.new_project.replace(Some(page.clone()));
        page
    });
    if page.root.parent().is_none() {
        app.over_page.append(&page.root);
        page.previews(app);
    }
    let first = app.st.borrow().projects.is_empty();
    page.brand.set_visible(first);
    page.cancel.set_visible(!first);
}

pub fn focus(app: &A) {
    app.new_project.borrow().as_ref().inspect(|page| {
        page.name.grab_focus();
        page.name.set_position(-1);
    });
}

fn tall(name: &str, hint: &str) -> gtk::Entry {
    let field = gtk::Entry::new();
    field.set_placeholder_text(Some(hint));
    field.add_css_class("ob-tall");
    field.set_widget_name(name);
    field
}

fn card(title: &str, says: &str, name: &str) -> gtk::Button {
    let words = ui::vbox(2);
    words.append(&ui::lbl(title, "strong"));
    words.append(&ui::lbl(says, "dim small"));
    let card = gtk::Button::new();
    card.set_child(Some(&words));
    card.set_css_classes(&["ob-start"]);
    card.set_widget_name(name);
    card.set_hexpand(true);
    card
}

fn make(app: &A) -> Rc<Page> {
    let count = app.st.borrow().projects.len();
    let draft = Project {
        id: String::new(),
        name: String::new(),
        notes: String::new(),
        archived: false,
        sort_order: 0,
        created_at: 0,
        key: String::new(),
        icon: "folder".into(),
        color: ui::TOKENS[count % ui::TOKENS.len()].into(),
        theme_colors: Vec::new(),
        theme_mode: ThemeMode::Auto,
        theme_intensity: 50,
        theme_grain: 0,
    };
    let column = ui::vbox(22);
    column.add_css_class("ob-new-project");

    // The first start: whose window this is. The logo stands nowhere else in it.
    let brand = ui::hbox(10);
    let logo = assets::ICONS.iter().find(|(name, _)| *name == assets::DEFAULT_ICON);
    let logo = logo.and_then(|(_, png)| gdk::Texture::from_bytes(&glib::Bytes::from_static(png)).ok());
    let mark = gtk::Image::from_paintable(logo.as_ref());
    mark.set_pixel_size(32);
    brand.append(&mark);
    brand.append(&ui::lbl("tavlane", "h2"));
    column.append(&brand);

    let head = ui::vbox(6);
    head.append(&ui::lbl("Start a project", "h1"));
    let says = "Point it at a folder and any AI you use there can read and update the same tasks.";
    head.append(&ui::wrapped(says, "dim reading", 1));
    column.append(&head);

    let icon = gtk::Button::new();
    icon.set_css_classes(&["ob-pill", "ob-tall", "ob-square"]);
    icon.set_tooltip_text(Some("Choose an icon"));
    icon.set_widget_name("new-project-icon");
    icon.set_valign(gtk::Align::End);
    let name = tall("new-project-name", "Field Notes");
    let key = tall("new-project-key", "");
    key.add_css_class("ob-key");
    key.set_max_length(5);
    key.set_width_chars(7);
    key.set_max_width_chars(7);
    let theme = gtk::Button::new();
    theme.set_css_classes(&["ob-pill", "ob-tall"]);
    theme.set_widget_name("new-project-theme");
    theme.set_valign(gtk::Align::End);
    let line = ui::hbox(10);
    line.append(&icon);
    let named = labelled("Name", &name);
    named.set_hexpand(true);
    line.append(&named);
    line.append(&labelled("Key", &key));
    line.append(&theme);
    let name_says = ui::vbox(4);
    let group = |parts: &[&gtk::Widget]| {
        let group = ui::vbox(6);
        parts.iter().for_each(|part| group.append(*part));
        column.append(&group);
    };
    group(&[line.upcast_ref(), name_says.upcast_ref()]);

    let folder = tall("new-project-folder", "Optional");
    folder.add_css_class("ob-mono");
    folder.set_hexpand(true);
    let browse = ui::text_button("Browse", "bare", || {});
    browse.set_widget_name("new-project-browse");
    browse.set_halign(gtk::Align::End);
    browse.set_valign(gtk::Align::Center);
    browse.set_margin_end(5);
    let over = gtk::Overlay::new();
    over.set_child(Some(&folder));
    over.add_overlay(&browse);
    let folder_says = ui::vbox(4);
    let named = labelled("Folder", &over);
    folder.update_property(&[gtk::accessible::Property::Label("Folder")]);
    group(&[named.upcast_ref(), folder_says.upcast_ref()]);

    let notes = lines(84);
    notes.set_widget_name("new-project-notes");
    let readme = ui::text_button("Use the first lines of README.md", "bare out", || {});
    readme.set_widget_name("new-project-readme");
    readme.set_halign(gtk::Align::Start);
    readme.set_visible(false);
    let what = labelled("What is it for?", &in_field(&notes));
    what.append(&ui::wrapped("One or two sentences. Every AI reads this first.", "dim small", 1));
    group(&[what.upcast_ref(), readme.upcast_ref()]);

    let empty = card("Empty board", "Five columns, no tasks", "new-project-empty");
    let import = card("Import a file", "Tavlane or CSV", "new-project-import");
    let both = ui::hbox(8);
    both.set_homogeneous(true);
    both.append(&empty);
    both.append(&import);
    let file = ui::hbox(8);
    file.set_css_classes(&["ob-lines-frame", "ob-file-row"]);
    let file_name = crate::layer::cut("", "");
    file_name.set_hexpand(true);
    file.append(&file_name);
    let choose = ui::text_button("Choose", "bare", || {});
    choose.set_widget_name("new-project-choose");
    choose.set_valign(gtk::Align::Center);
    file.append(&choose);
    let file_says = ui::vbox(4);
    let start = ui::vbox(8);
    start.append(&ui::lbl("Start with", "medium"));
    for part in [&both, &file, &file_says] {
        start.append(part);
    }
    column.append(&start);

    let foot = ui::hbox(8);
    let later = ui::lbl("You can change all of this later.", "dim small");
    later.set_hexpand(true);
    foot.append(&later);
    let a = app.clone();
    let cancel = ui::text_button("Cancel", "bare", move || a.close_over());
    cancel.set_widget_name("new-project-cancel");
    foot.append(&cancel);
    let create = ui::text_button("Create project", "pill primary", || {});
    create.set_widget_name("new-project-create");
    foot.append(&create);
    column.append(&foot);

    let root = ui::vbox(0);
    root.set_css_classes(&["ob-page", "ob-enter"]);
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vexpand(true)
        .child(&wrap::column(&column, 460))
        .build();
    root.append(&scroller);
    let page = Rc::new(Page {
        root: root.upcast(),
        draft: RefCell::new(draft),
        icon,
        name,
        key,
        theme,
        folder,
        notes,
        readme,
        empty,
        import,
        file,
        file_name,
        choose,
        name_says,
        folder_says,
        file_says,
        brand,
        cancel,
        create,
        own_key: Cell::new(false),
        writing: Cell::new(false),
        imports: Cell::new(false),
        chosen: RefCell::default(),
        pause: RefCell::default(),
        creating: Cell::new(false),
    });
    page.listen(app, &browse);
    page.looks();
    page.shows_start();
    page
}

/// What stands under a field: a reason in the late colour, and a note.
fn say(under: &gtk::Box, problem: &str, note: &str) {
    ui::clear(under);
    for (text, class, name) in [(problem, "late small", "new-project-problem"), (note, "dim small", "new-project-note")]
    {
        if !text.is_empty() {
            let line = ui::wrapped(text, class, 1);
            line.set_widget_name(name);
            line.set_accessible_role(gtk::AccessibleRole::Status);
            under.append(&line);
        }
    }
    under.set_visible(under.first_child().is_some());
}

impl Page {
    fn listen(self: &Rc<Self>, app: &A, browse: &gtk::Button) {
        // The page holds its widgets, and they hold it only weakly.
        let weak = Rc::downgrade(self);
        let with = move |f: fn(&A, &Rc<Page>)| {
            let (a, own) = (app.clone(), weak.clone());
            move || {
                own.upgrade().inspect(|page| f(&a, page));
            }
        };
        let run = with(|app, page| {
            let (own, icon) = (Rc::downgrade(page), page.draft.borrow().icon.clone());
            let _ = app;
            pickers::icon_picker(&page.icon, gtk::PositionType::Bottom, &icon, move |icon| {
                own.upgrade().inspect(|page| {
                    page.draft.borrow_mut().icon = icon.into();
                    page.looks();
                });
            });
        });
        self.icon.connect_clicked(move |_| run());
        let run = with(|app, page| page.edit_theme(app));
        self.theme.connect_clicked(move |_| run());
        let run = with(|app, page| {
            say(&page.name_says, "", "");
            if !page.own_key.get() {
                page.follow_key(app);
            }
        });
        self.name.connect_changed(move |_| run());
        let run = with(|app, page| {
            if page.writing.get() {
                return;
            }
            // Emptied, it follows the name again.
            page.own_key.set(!page.key.text().is_empty());
            say(&page.name_says, "", "");
            page.soon(app, |app, page| {
                let problem = page.key_problem(app);
                say(&page.name_says, &problem.unwrap_or_default(), "");
            });
        });
        self.key.connect_changed(move |_| run());
        let run = with(|app, page| {
            say(&page.folder_says, "", "");
            page.readme.set_visible(false);
            page.soon(app, |app, page| {
                let (app, page) = (app.clone(), page.clone());
                glib::spawn_future_local(async move { page.look_at_folder(&app).await });
            });
        });
        self.folder.connect_changed(move |_| run());
        let run = with(|app, page| page.folders(app));
        let at = browse.clone();
        at.connect_clicked(move |_| run());
        let run = with(|_, page| page.use_readme());
        self.readme.connect_clicked(move |_| run());
        for (card, imports) in [(&self.empty, false), (&self.import, true)] {
            let own = Rc::downgrade(self);
            card.connect_clicked(move |_| {
                own.upgrade().inspect(|page| {
                    page.imports.set(imports);
                    page.shows_start();
                });
            });
        }
        let run = with(|app, page| page.choose_file(app));
        self.choose.connect_clicked(move |_| run());
        let create = |app: &A, page: &Rc<Page>| {
            let (app, page) = (app.clone(), page.clone());
            glib::spawn_future_local(async move { page.creates(&app).await });
        };
        for field in [&self.name, &self.key, &self.folder] {
            let run = with(create);
            field.connect_activate(move |_| run());
        }
        let run = with(create);
        self.create.connect_clicked(move |_| run());
    }

    /// Runs `f` 200 ms after the last key.
    fn soon(self: &Rc<Self>, app: &A, f: fn(&A, &Rc<Page>)) {
        let (a, own) = (app.clone(), Rc::downgrade(self));
        let next = glib::timeout_add_local_once(Duration::from_millis(200), move || {
            own.upgrade().inspect(|page| {
                page.pause.take();
                f(&a, page);
            });
        });
        if let Some(before) = self.pause.replace(Some(next)) {
            before.remove();
        }
    }

    fn follow_key(&self, app: &A) {
        let name = self.name.text();
        let key =
            if name.trim().is_empty() { String::new() } else { app.store.first_key(name.into()).unwrap_or_default() };
        self.writing.set(true);
        self.key.set_text(&key);
        self.writing.set(false);
    }

    /// Why the key written by hand can't be used, in the core's words.
    fn key_problem(&self, app: &A) -> Option<String> {
        let key = self.key.text().to_uppercase();
        let checked = self.own_key.get().then(|| app.store.check_project_key(key));
        checked?.err().map(|error| error.to_string())
    }

    /// The icon and the theme's colours as the draft has them.
    fn looks(&self) {
        let draft = self.draft.borrow();
        self.icon.set_child(Some(&ui::project_icon(&draft.icon, 20)));
        let inside = ui::hbox(8);
        inside.append(&theme_dot(ui::theme_colors(&draft)));
        inside.append(&ui::lbl("Theme", ""));
        self.theme.set_child(Some(&inside));
    }

    /// The window shows the draft's theme once it has colours of its own.
    fn previews(&self, app: &A) {
        let draft = self.draft.borrow().clone();
        app.preview.replace(Some(draft).filter(|draft| !draft.theme_colors.is_empty()));
        app.restyle();
    }

    fn edit_theme(self: &Rc<Self>, app: &A) {
        let (a, own) = (app.clone(), Rc::downgrade(self));
        let changed = move |edited: &Project| {
            own.upgrade().inspect(|page| {
                page.draft.replace(edited.clone());
                page.looks();
                page.previews(&a);
            });
        };
        let draft = self.draft.borrow().clone();
        pickers::theme_editor(&self.theme, gtk::PositionType::Right, draft, None, changed, |_| {});
    }

    // ---- the folder ----

    /// The folders other projects have, whose neighbours are a likely place; the system's window while
    /// there are none.
    fn folders(self: &Rc<Self>, app: &A) {
        let own = Rc::downgrade(self);
        let take = Rc::new(move |path: &str| {
            own.upgrade().inspect(|page| page.folder.set_text(path));
        });
        let home = glib::home_dir().to_string_lossy().into_owned();
        let picked = take.clone();
        let short = move |path: &str| overview::short_path(path, &home);
        let shows = short.clone();
        let a = app.clone();
        let browse = move || {
            let (picked, shows) = (picked.clone(), shows.clone());
            overview::pick_folder(&a, move |path| picked(&shows(&path)));
        };
        let ids: Vec<String> = app.st.borrow().projects.iter().map(|project| project.id.clone()).collect();
        let used: Vec<String> =
            ids.into_iter().filter_map(|id| app.store.project_repository(id).ok()?).take(5).collect();
        if used.is_empty() && self.folder.text().is_empty() {
            return browse();
        }
        let mut items = Vec::new();
        for path in used {
            let (take, path) = (take.clone(), short(&path));
            items.push(ui::item(&path.clone(), move || take(&path)));
        }
        items.push(ui::item("Choose a folder", browse));
        if !self.folder.text().is_empty() {
            items.push(ui::item("No folder", move || take("")));
        }
        let (at, menu) = (&self.folder, ui::menu(items));
        ui::show_at(app, &menu, at, at.width(), at.height() + 4, gtk::PositionType::Bottom);
        menu.set_halign(gtk::Align::End);
    }

    /// Asks the core about the folder on another thread. An answer to a path that changed meanwhile is
    /// dropped.
    async fn look_at_folder(self: &Rc<Self>, app: &A) -> Option<Look> {
        let written = self.folder.text();
        let folder = full(&written);
        if folder.is_empty() {
            return Some(Look::default());
        }
        let (store, path) = (app.store.clone(), folder.clone());
        let found = gio::spawn_blocking(move || look(&store, &path)).await.ok()?;
        if self.folder.text() != written {
            return None;
        }
        let linked = found.linked.as_ref().map(|other| format!("{other} is linked to this folder already."));
        say(&self.folder_says, &found.problem, &linked.unwrap_or_default());
        self.readme.set_visible(found.readme);
        if found.problem.is_empty() && self.name.text().trim().is_empty() {
            self.name.set_text(&name_of(&folder));
        }
        Some(found)
    }

    fn use_readme(&self) {
        let path = PathBuf::from(full(&self.folder.text())).join("README.md");
        let text = std::fs::read(path).unwrap_or_default();
        let taken = first_lines(&String::from_utf8_lossy(&text[..text.len().min(64 * 1024)]));
        if taken.is_empty() {
            return say(&self.folder_says, "", "README.md has no text to take.");
        }
        let had = self.notes();
        let text = if had.is_empty() { taken } else { format!("{had}\n\n{taken}") };
        self.notes.buffer().set_text(&text);
        self.notes.grab_focus();
    }

    fn notes(&self) -> String {
        let buffer = self.notes.buffer();
        buffer.text(&buffer.start_iter(), &buffer.end_iter(), false).trim().to_string()
    }

    // ---- a file to start with ----

    fn shows_start(&self) {
        for (card, on) in [(&self.empty, !self.imports.get()), (&self.import, self.imports.get())] {
            if on {
                card.add_css_class("ob-on")
            } else {
                card.remove_css_class("ob-on")
            }
            card.update_state(&[gtk::accessible::State::Selected(Some(on))]);
        }
        self.file.set_visible(self.imports.get());
        let chosen = self.chosen.borrow();
        self.file_name.set_text(chosen.as_ref().map_or("No file chosen", |file| file.says.as_str()));
        self.choose.set_label(if chosen.is_some() { "Change" } else { "Choose" });
        let whole = self.imports.get() && chosen.as_ref().is_some_and(|file| file.projects > 0);
        say(&self.file_says, "", if whole { "Its projects keep their own names and keys." } else { "" });
    }

    fn choose_file(self: &Rc<Self>, app: &A) {
        let dialog = gtk::FileDialog::builder().title("Import").build();
        let (a, page) = (app.clone(), self.clone());
        dialog.open(Some(&app.win), gio::Cancellable::NONE, move |file| {
            let Some(path) = file.ok().and_then(|file| file.path()) else { return };
            match chosen(&a.store, &path) {
                Ok(file) => {
                    let list = file.projects == 0;
                    page.chosen.replace(Some(file));
                    page.shows_start();
                    if list && page.name.text().trim().is_empty() {
                        page.name.set_text(&name_of(&path.with_extension("").to_string_lossy()));
                    }
                }
                Err(why) => {
                    page.chosen.take();
                    page.shows_start();
                    say(&page.file_says, &why, "");
                }
            }
        });
    }

    // ---- create ----

    async fn creates(self: &Rc<Self>, app: &A) {
        if self.creating.replace(true) {
            return;
        }
        if let Some(pause) = self.pause.take() {
            pause.remove();
        }
        let (own, done) = (self.clone(), Rc::new(Cell::new(false)));
        let ends = done.clone();
        glib::timeout_add_local_once(Duration::from_millis(300), move || {
            if !ends.get() {
                let ring = gtk::Spinner::new();
                ring.start();
                own.create.set_width_request(own.create.width());
                own.create.set_child(Some(&ring));
            }
        });
        self.try_create(app).await;
        done.set(true);
        self.create.set_child(Some(&ui::lbl("Create project", "")));
        self.creating.set(false);
    }

    async fn try_create(self: &Rc<Self>, app: &A) {
        let file = self.chosen.borrow().clone().filter(|_| self.imports.get());
        if self.imports.get() && file.is_none() {
            say(&self.file_says, "Choose the file to import first.", "");
            self.choose.grab_focus();
            return;
        }
        // An export has projects of its own: they come in, and the first new one opens.
        if let Some(file) = file.as_ref().filter(|file| file.projects > 0) {
            let before: Vec<String> = app.st.borrow().projects.iter().map(|project| project.id.clone()).collect();
            let a = app.clone();
            return dialogs::bring_in(app, file.content.clone(), move || {
                let all = a.store.projects(false).unwrap_or_default();
                let new = all.iter().find(|project| !before.contains(&project.id)).or(all.first());
                new.inspect(|project| started(&a, &project.id, View::Overview));
            });
        }
        let look = self.look_at_folder(app).await;
        let name = self.name.text().trim().to_string();
        if name.is_empty() {
            say(&self.name_says, "Give the project a name.", "");
            self.name.grab_focus();
            return;
        }
        if let Some(why) = self.key_problem(app) {
            say(&self.name_says, &why, "");
            self.key.grab_focus();
            return;
        }
        if look.is_none_or(|look| !look.problem.is_empty()) {
            self.folder.grab_focus();
            return;
        }
        let draft = self.draft.borrow().clone();
        let new = NewProject {
            name,
            key: if self.own_key.get() { self.key.text().to_uppercase() } else { String::new() },
            icon: draft.icon,
            color: draft.color,
            theme_colors: draft.theme_colors,
            theme_mode: draft.theme_mode,
            theme_intensity: draft.theme_intensity,
            theme_grain: draft.theme_grain,
        };
        let (store, notes, folder) = (app.store.clone(), self.notes(), full(&self.folder.text()));
        let tasks = file.as_ref().map(|file| file.tasks);
        let made = gio::spawn_blocking(move || {
            let project = store.start_project(new, notes, folder)?;
            if let Some(file) = file
                && let Err(error) = store.import_external(project.id.clone(), file.content)
            {
                store.delete_project(project.id)?;
                return Err(error);
            }
            Ok(project)
        });
        match made.await {
            Ok(Ok(project)) => {
                app.st.borrow_mut().access_card = project.id.clone();
                started(app, &project.id, View::Overview);
                if let Some(tasks) = tasks {
                    toasts::show(app, &format!("Imported {}", counted(tasks.into(), "task")), None);
                }
            }
            Ok(Err(error)) => app.error(&error.to_string()),
            Err(_) => app.error("The project could not be made."),
        }
    }
}

/// Leaves the page for a project that is there now, and forgets what was written.
fn started(app: &A, pid: &str, view: View) {
    app.new_project.take();
    app.open_project(pid);
    {
        let mut s = app.st.borrow_mut();
        s.view = view;
        s.arrived = pid.into();
    }
    app.save_settings();
    app.refresh();
}

/// A project to look around in, for someone who has none yet. It is deleted like any other.
pub fn sample(app: &A) {
    if let Some(project) = app.act(fill_sample(&app.store)) {
        started(app, &project.id, View::Items);
    }
}

/// A sample task: its lane, title, priority, days until it is due, label, module, and kind.
type Seed = (usize, &'static str, Priority, Option<i32>, &'static str, &'static str, TaskKind);

const SEEDS: [Seed; 9] = [
    (0, "Dark mode for the blog", Priority::NoPriority, None, "Design", "Blog", TaskKind::Feature),
    (0, "Newsletter sign-up form", Priority::Low, None, "", "Blog", TaskKind::Feature),
    (0, "Write a post about the move to Rust", Priority::NoPriority, Some(12), "Content", "Blog", TaskKind::Task),
    (1, "Fix the HTTPS redirect loop", Priority::Urgent, Some(-2), "Bug", "Launch", TaskKind::Bug),
    (
        1,
        "Draft three case studies for the portfolio",
        Priority::Medium,
        Some(5),
        "Content",
        "Portfolio",
        TaskKind::Task,
    ),
    (1, "Compress hero images", Priority::Low, None, "", "Launch", TaskKind::Improvement),
    (2, "Write the About page", Priority::High, Some(0), "Content", "Launch", TaskKind::Task),
    (4, "Pick a font pairing", Priority::NoPriority, None, "Design", "Launch", TaskKind::Task),
    (4, "Sketch the homepage layout", Priority::NoPriority, None, "Design", "Launch", TaskKind::Feature),
];

/// The Windows app's sample project (`SeedData.Sample`).
fn fill_sample(store: &ProjectStore) -> Result<Project, tavlane_core::CoreError> {
    let new = NewProject {
        name: "Sample".into(),
        key: String::new(),
        icon: "globe".into(),
        color: "blue".into(),
        theme_colors: Vec::new(),
        theme_mode: ThemeMode::Auto,
        theme_intensity: 50,
        theme_grain: 0,
    };
    let notes = "A project to look around in. Change anything, and delete it when you have seen enough.";
    let project = store.start_project(new, notes.into(), String::new())?;
    let id = || project.id.clone();
    let mut labels = Vec::new();
    for (name, color) in [("Design", "pink"), ("Bug", "red"), ("Content", "teal")] {
        labels.push(store.create_label(id(), name.into(), color.into())?);
    }
    let mut modules = Vec::new();
    for (name, about) in [
        ("Launch", "Everything the site needs before it goes public."),
        ("Portfolio", "Case studies and project pages."),
        ("Blog", "Posts, RSS, and the newsletter."),
    ] {
        modules.push(store.create_module(id(), name.into(), about.into())?);
    }
    // Backlog, To Do, In Progress, Review, Done.
    let lanes = store.lanes(id())?;
    for (lane, title, priority, due, label, module, kind) in SEEDS {
        let task = store.create_task(lanes[lane].id.clone(), title.into(), false)?;
        let task = store.update_task(TaskItem {
            priority,
            kind,
            due_date: due.map(ui::day_from_today),
            module_id: modules.iter().find(|one| one.name == module).map(|one| one.id.clone()),
            ..task
        })?;
        if let Some(label) = labels.iter().find(|one| one.name == label) {
            store.set_task_labels(task.id, vec![label.id.clone()])?;
        }
    }
    debug_assert!(lanes.last().is_some_and(|lane| lane.status == TaskStatus::Done));
    Ok(project)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_new_project_takes_its_name_from_the_folder() {
        for (folder, name) in [
            ("/home/ada/code/field-notes", "Field notes"),
            ("/srv/my_app/", "My app"),
            ("/home/ada/Tavlane", "Tavlane"),
            ("/", ""),
        ] {
            assert_eq!(name_of(folder), name, "{folder}");
        }
    }

    #[test]
    fn a_readme_gives_its_first_paragraph() {
        let readme = "# Field notes\n\n[![build](x)](y)\n<p align=center>\n\nNotes from the garden,\nkept in one place.\n\n## Install";
        assert_eq!(first_lines(readme), "Notes from the garden,\nkept in one place.");
        assert_eq!(first_lines("# Only a title\n"), "");
        let cut = first_lines(&"wörd ".repeat(400));
        assert!(cut.ends_with("wörd…") && cut.chars().count() <= README + 1);
    }

    #[test]
    fn the_sample_has_a_task_in_every_state() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = fill_sample(&store).unwrap();
        let tasks = store.tasks(project.id).unwrap();
        assert_eq!(tasks.len(), SEEDS.len());
        assert!(
            tasks.iter().any(|task| task.status == TaskStatus::Done) && tasks.iter().any(|t| t.module_id.is_some())
        );
    }
}
