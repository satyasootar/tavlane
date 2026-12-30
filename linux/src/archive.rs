//! The Archive: everything put away, over the page it was opened from. One list from the core (`archive`),
//! archived projects first, then the open project's things, then the others'. A click opens an item for
//! reading in the list's place; Ctrl or Shift with a click, or Space, chooses rows for the bar at the
//! bottom. Restore works at once and has Undo; only Delete for ever asks.

use std::cell::{Cell, RefCell};
use std::collections::{BTreeSet, HashMap};
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use serde_json::json;
use tavlane_core::{ArchivedItem, ArchivedKind, ArchivedRef, Priority, TaskItem, TaskStatus};

use crate::history::counted;
use crate::ui::{self, Glyph};
use crate::{
    A, Over, canvas_edit, diagram, dialogs, handoff, layer, markdown, motion, picks, pictures, states, toasts, wrap,
};

/// The search field is there from this many items on.
const SEARCH_FROM: usize = 21;
const WIDTH: i32 = 880;

#[derive(Clone, Copy, PartialEq, Default, Debug)]
pub enum Show {
    #[default]
    Everything,
    Projects,
    Tasks,
    Designs,
}

const SHOWS: [(Show, &str, Option<&str>); 4] = [
    (Show::Everything, "Everything", None),
    (Show::Projects, "Projects", Some("folder")),
    (Show::Tasks, "Tasks", Some("tasks")),
    (Show::Designs, "Designs", Some("canvas")),
];

#[derive(Clone, PartialEq)]
enum Line {
    /// What the page is, above the list.
    About,
    Others,
    Item(Rc<ArchivedItem>),
}

pub struct Page {
    view: gtk::ListView,
    model: gio::ListStore,
    lines: RefCell<Vec<Line>>,
    /// The rows that exist now, by the item's id.
    rows: RefCell<HashMap<String, gtk::Box>>,
    total: Cell<usize>,
    show: Cell<Show>,
    chosen: RefCell<BTreeSet<String>>,
    /// The row that had the keyboard last.
    last: RefCell<String>,
    /// Where a choice with Shift begins.
    anchor: RefCell<String>,
    search: gtk::SearchEntry,
    filter: gtk::Label,
    stack: gtk::Stack,
    nothing: gtk::Box,
    reader: gtk::Box,
    reading: RefCell<Option<Rc<ArchivedItem>>>,
    bulk: gtk::Box,
    says: gtk::Label,
    leaving: Cell<bool>,
    id_chars: Cell<i32>,
}

pub fn open(app: &A, show: Show) {
    app.archive_show.set(show);
    app.open_over(Over::Archive);
    app.archive.borrow().as_ref().inspect(|page| page.show.set(show));
}

/// Shows the page, or brings the open one to what the store has.
pub fn build(app: &A) {
    let page = app.archive.borrow().clone();
    let page = page.unwrap_or_else(|| {
        let page = make(app);
        app.archive.replace(Some(page.clone()));
        page
    });
    page.read(app);
}

pub fn focus(app: &A) {
    app.archive.borrow().as_ref().inspect(|page| {
        let last = page.last.borrow().clone();
        let there = page.items().iter().any(|item| item.id == last);
        page.focus(if there { Some(last) } else { page.first() }, "");
    });
}

/// One step out: the item that is read, the chosen rows, the search. False when none was left.
pub fn back(app: &A) -> bool {
    let Some(page) = app.archive.borrow().clone() else { return false };
    if let Some(was) = page.reading.take() {
        app.let_go(&page.reader);
        page.shows();
        page.focus(Some(was.id.clone()), "");
    } else if !page.chosen.borrow().is_empty() {
        page.chosen.borrow_mut().clear();
        page.dress();
    } else if !page.search.text().is_empty() {
        page.search.set_text("");
    } else {
        return false;
    }
    true
}

// ---- words ----

fn called(item: &ArchivedItem) -> &str {
    if item.kind == ArchivedKind::Project { &item.name } else { &item.key }
}

/// `Project, 14 tasks, Nov 30`, `Prototype, Dec 9`, `Dec 18`.
fn fact(item: &ArchivedItem, day: &str) -> String {
    let kind = match item.kind {
        ArchivedKind::Project => format!("Project, {}", counted(item.tasks, "task")),
        ArchivedKind::Canvas => "Design page".into(),
        ArchivedKind::Prototype => "Prototype".into(),
        ArchivedKind::Task => String::new(),
    };
    let of = if item.elsewhere { item.project_name.as_str() } else { "" };
    [&kind, of, day].into_iter().filter(|part| !part.is_empty()).collect::<Vec<_>>().join(", ")
}

/// What a restored item's message says.
fn is_back(items: &[Rc<ArchivedItem>], lane: &str) -> String {
    match items {
        [one] => match one.kind {
            ArchivedKind::Project => format!("{} is back", one.name),
            ArchivedKind::Task => format!("{} is back in {lane}", one.key),
            _ => format!("{} is back in Design", one.key),
        },
        _ => format!("{} items are back", items.len()),
    }
}

fn day(item: &ArchivedItem) -> String {
    let day = glib::DateTime::from_unix_local(item.archived_at / 1000).and_then(|day| day.format("%Y-%m-%d"));
    ui::due_text(&day.unwrap_or_default())
}

fn icon(item: &ArchivedItem) -> gtk::DrawingArea {
    match item.kind {
        ArchivedKind::Project => ui::icon("folder"),
        ArchivedKind::Task => ui::glyph(Glyph::Status(item.status.unwrap_or(TaskStatus::Backlog), false), 16),
        ArchivedKind::Canvas => ui::icon("canvas"),
        ArchivedKind::Prototype => ui::icon("prototypes"),
    }
}

// ---- the page ----

fn make(app: &A) -> Rc<Page> {
    let bar = ui::hbox(8);
    bar.add_css_class("ob-page-head");
    let title = ui::lbl("Archive", "strong");
    title.set_hexpand(true);
    bar.append(&title);
    let search = gtk::SearchEntry::builder().placeholder_text("Search the archive").width_request(220).build();
    search.set_widget_name("archive-search");
    search.set_valign(gtk::Align::Center);
    bar.append(&search);
    let filter = ui::lbl("", "");
    let inside = ui::hbox(4);
    inside.append(&filter);
    inside.append(&ui::glyph(Glyph::Icon("chevron-down"), 12));
    let choose = ui::button(&inside, "bare", "What the list shows", || {});
    choose.set_widget_name("archive-filter");
    choose.set_valign(gtk::Align::Center);
    let a = app.clone();
    choose.connect_clicked(move |button| {
        let items = SHOWS.map(|(show, name, _)| {
            let a = a.clone();
            ui::item(name, move || {
                let Some(page) = a.archive.borrow().clone() else { return };
                page.show.set(show);
                page.chosen.borrow_mut().clear();
                page.read(&a);
            })
        });
        let menu = ui::menu(items.into());
        ui::show_at(&a, &menu, button, button.width(), button.height() + 4, gtk::PositionType::Bottom);
        menu.set_halign(gtk::Align::End);
    });
    bar.append(&choose);

    let model = gio::ListStore::new::<glib::BoxedAnyObject>();
    let factory = gtk::SignalListItemFactory::new();
    let view = gtk::ListView::new(Some(gtk::NoSelection::new(Some(model.clone()))), None::<gtk::ListItemFactory>);
    view.set_css_classes(&["ob-list", "ob-archive"]);
    view.set_tab_behavior(gtk::ListTabBehavior::Item);
    view.set_widget_name("archived-items");
    let scroller =
        gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).vexpand(true).child(&view).build();
    let (nothing, reader) = (ui::vbox(0), ui::vbox(0));
    let read = gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).child(&reader).build();
    let stack = gtk::Stack::new();
    stack.set_vexpand(true);
    stack.add_named(&scroller, Some("list"));
    stack.add_named(&nothing, Some("nothing"));
    stack.add_named(&read, Some("read"));

    let bulk = ui::hbox(4);
    bulk.add_css_class("ob-toast");
    bulk.set_widget_name("archive-bulk");
    bulk.set_halign(gtk::Align::Center);
    bulk.set_valign(gtk::Align::End);
    bulk.set_margin_bottom(20);
    let says = ui::lbl("", "strong13");
    says.set_margin_end(10);
    bulk.append(&says);
    let act = |text: &str, run: fn(&Rc<Page>, &A, Vec<Rc<ArchivedItem>>)| {
        let a = app.clone();
        bulk.append(&ui::text_button(text, "bare", move || {
            let page = a.archive.borrow().clone();
            page.inspect(|page| run(page, &a, page.chosen()));
        }));
    };
    act("Restore", Page::restore);
    act("Delete for ever", Page::delete);
    let a = app.clone();
    bulk.append(&ui::button(&ui::icon("close"), "bare", "Clear the choice (Esc)", move || {
        a.archive.borrow().as_ref().inspect(|page| {
            page.chosen.borrow_mut().clear();
            page.dress();
        });
    }));
    let over = gtk::Overlay::new();
    over.set_child(Some(&stack));
    over.add_overlay(&bulk);
    let root = ui::vbox(0);
    root.set_css_classes(&["ob-page", "ob-enter"]);
    root.append(&bar);
    root.append(&over);
    app.over_page.append(&root);

    let page = Rc::new(Page {
        view,
        model,
        lines: RefCell::default(),
        rows: RefCell::default(),
        total: Cell::new(0),
        show: Cell::new(app.archive_show.get()),
        chosen: RefCell::default(),
        last: RefCell::default(),
        anchor: RefCell::default(),
        search,
        filter,
        stack,
        nothing,
        reader,
        reading: RefCell::default(),
        bulk,
        says,
        leaving: Cell::new(false),
        id_chars: Cell::new(6),
    });
    let line_of = |item: &glib::Object| {
        let item = item.downcast_ref::<gtk::ListItem>()?;
        let line = item.item().and_downcast::<glib::BoxedAnyObject>()?.borrow::<Line>().clone();
        Some((item.clone(), line))
    };
    let (a, own) = (app.clone(), Rc::downgrade(&page));
    factory.connect_bind(move |_, item| {
        let (Some(page), Some((item, line))) = (own.upgrade(), line_of(item)) else { return };
        for set in [gtk::ListItem::set_focusable, gtk::ListItem::set_activatable, gtk::ListItem::set_selectable] {
            set(&item, false);
        }
        item.set_child(Some(&wrap::column(&page.line(&a, &line), WIDTH)));
    });
    let own = Rc::downgrade(&page);
    factory.connect_unbind(move |_, item| {
        let (Some(page), Some((item, line))) = (own.upgrade(), line_of(item)) else { return };
        if let Line::Item(gone) = line {
            page.rows.borrow_mut().remove(&gone.id);
        }
        item.set_child(gtk::Widget::NONE);
    });
    page.view.set_factory(Some(&factory));

    let a = app.clone();
    page.search.connect_search_changed(move |_| {
        // After this event: the page may be the one that clears the field.
        let a = a.clone();
        glib::idle_add_local_once(move || {
            a.archive.borrow().clone().inspect(|page| {
                page.chosen.borrow_mut().clear();
                page.read(&a);
            });
        });
    });
    let a = app.clone();
    page.search.connect_stop_search(move |_| {
        if !back(&a) {
            a.close_over();
        }
    });
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, own) = (app.clone(), Rc::downgrade(&page));
    keys.connect_key_pressed(move |_, key, _, mods| {
        own.upgrade().map_or(glib::Propagation::Proceed, |page| page.on_key(&a, key, mods))
    });
    page.view.add_controller(keys);
    page
}

/// A row and its buttons, by what their names begin with; Left and Right go between them.
const PARTS: [&str; 3] = ["archived-row-", "archived-restore-", "archived-more-"];

impl Page {
    fn read(self: &Rc<Self>, app: &A) {
        let kinds = match self.show.get() {
            Show::Everything => vec![],
            Show::Projects => vec![ArchivedKind::Project],
            Show::Tasks => vec![ArchivedKind::Task],
            Show::Designs => vec![ArchivedKind::Canvas, ArchivedKind::Prototype],
        };
        let asked = self.search.text().trim().to_string();
        let pid = Some(app.st.borrow().pid.clone()).filter(|pid| !pid.is_empty());
        // Whole: the core reads every item for one page of them too, and only the rows in view are made.
        let list = match app.store.archive(pid, kinds, asked.clone(), usize::MAX, 0) {
            Ok(list) => list,
            Err(error) => return app.fail(error),
        };
        self.total.set(list.total);
        let items: Vec<Rc<ArchivedItem>> = list.items.into_iter().map(Rc::new).collect();
        self.chosen.borrow_mut().retain(|id| items.iter().any(|item| item.id == *id));
        self.id_chars.set(items.iter().map(|item| item.key.chars().count()).max().unwrap_or(0).max(6) as i32);
        // It was restored or deleted elsewhere.
        if self.reading.borrow().as_ref().is_some_and(|open| items.iter().all(|item| item.id != open.id)) {
            app.let_go(&self.reader);
            self.reading.take();
        }
        let shown = SHOWS.iter().find(|(show, ..)| *show == self.show.get()).map_or("", |(_, name, _)| name);
        self.filter.set_text(shown);
        let typing = !asked.is_empty() || self.search.focus_child().is_some();
        self.search.set_visible(typing || self.total.get() >= SEARCH_FROM);

        let mut new = vec![Line::About];
        for item in items {
            if item.elsewhere && matches!(new.last(), Some(Line::Item(before)) if !before.elsewhere) {
                new.push(Line::Others);
            }
            new.push(Line::Item(item));
        }
        let old = self.lines.replace(new.clone());
        let same = old.iter().zip(&new).take_while(|(a, b)| a == b).count();
        let tail = old[same..].iter().rev().zip(new[same..].iter().rev()).take_while(|(a, b)| a == b).count();
        let had = self.focused(app);
        if same < old.len().max(new.len()) {
            if had.is_some() {
                app.let_go(&self.view);
            }
            let come: Vec<_> =
                new[same..new.len() - tail].iter().map(|line| glib::BoxedAnyObject::new(line.clone())).collect();
            self.model.splice(same as u32, (old.len() - same - tail) as u32, &come);
            if let Some((part, id)) = had {
                let there = new.iter().any(|line| matches!(line, Line::Item(item) if item.id == id));
                self.focus(if there { Some(id) } else { self.near(&old, &id) }, PARTS[part]);
            }
        }
        ui::clear(&self.nothing);
        if self.total.get() == 0 {
            let empty = if asked.is_empty() {
                let help = "Archive a task or project and it waits here until you want it back.";
                states::empty("archive", "Nothing here", help, &[])
            } else {
                let line = format!("Nothing in the archive matches “{asked}”");
                states::empty("search", &line, "Try another word, or fewer of them.", &[])
            };
            empty.set_vexpand(true);
            self.nothing.append(&empty);
        }
        self.shows();
    }

    fn shows(&self) {
        let name = match (self.reading.borrow().is_some(), self.total.get()) {
            (true, _) => "read",
            (_, 0) => "nothing",
            _ => "list",
        };
        self.stack.set_visible_child_name(name);
        self.dress();
    }

    fn dress(&self) {
        let chosen = self.chosen.borrow();
        for (id, row) in self.rows.borrow().iter() {
            let on = chosen.contains(id);
            if on {
                row.add_css_class("ob-sel")
            } else {
                row.remove_css_class("ob-sel")
            }
            row.update_state(&[gtk::accessible::State::Selected(Some(on))]);
        }
        self.says.set_text(&format!("{} selected", chosen.len()));
        self.bulk.set_visible(!chosen.is_empty() && self.reading.borrow().is_none());
    }

    fn items(&self) -> Vec<Rc<ArchivedItem>> {
        let of = |line: &Line| if let Line::Item(item) = line { Some(item.clone()) } else { None };
        self.lines.borrow().iter().filter_map(of).collect()
    }

    fn chosen(&self) -> Vec<Rc<ArchivedItem>> {
        let chosen = self.chosen.borrow();
        self.items().into_iter().filter(|item| chosen.contains(&item.id)).collect()
    }

    fn choose(&self, id: &str, range: bool) {
        let items = self.items();
        let at = |id: &str| items.iter().position(|item| item.id == id);
        let from = at(&self.anchor.borrow()).filter(|_| range);
        {
            let mut chosen = self.chosen.borrow_mut();
            if let (Some(from), Some(to)) = (from, at(id)) {
                chosen.extend(items[from.min(to)..=from.max(to)].iter().map(|item| item.id.clone()));
            } else {
                if !chosen.remove(id) {
                    chosen.insert(id.into());
                }
                self.anchor.replace(id.into());
            }
        }
        self.dress();
    }

    // ---- rows ----

    fn line(self: &Rc<Self>, app: &A, line: &Line) -> gtk::Widget {
        let item = match line {
            Line::About => {
                let says = "Hidden from every view. Agents see it only when they ask for the archive.";
                let says = ui::wrapped(says, "dim archive-about", 1);
                return says.upcast();
            }
            Line::Others => return ui::lbl("Other projects", "strong archive-others").upcast(),
            Line::Item(item) => item,
        };
        let row =
            gtk::Box::builder().spacing(12).focusable(true).accessible_role(gtk::AccessibleRole::ListItem).build();
        row.add_css_class("ob-lrow");
        row.set_widget_name(&format!("{}{}", PARTS[0], item.id));
        let says = fact(item, &day(item));
        row.update_property(&[gtk::accessible::Property::Label(&format!("{} {}, {says}", item.key, item.name))]);
        row.append(&icon(item));
        let id = ui::lbl(&item.key, "faint small");
        id.set_width_chars(self.id_chars.get());
        id.set_xalign(0.0);
        row.append(&id);
        let name = layer::cut(&item.name, "");
        name.set_hexpand(true);
        row.append(&name);
        row.append(&ui::lbl(&says, "faint small"));
        let (a, own, one) = (app.clone(), Rc::downgrade(self), item.clone());
        let restore = ui::text_button("Restore", "bare", move || {
            own.upgrade().inspect(|page| page.restore(&a, vec![one.clone()]));
        });
        restore.update_property(&[gtk::accessible::Property::Label(&format!("Restore {}", called(item)))]);
        let more = ui::button(&ui::icon("dots"), "bare ghost", "More", || {});
        let (a, own, one) = (app.clone(), Rc::downgrade(self), item.clone());
        more.connect_clicked(move |more| {
            own.upgrade().inspect(|page| page.menu(&a, more, 0.0, f64::from(more.height()), &one));
        });
        for (button, part) in [(&restore, PARTS[1]), (&more, PARTS[2])] {
            button.set_valign(gtk::Align::Center);
            button.set_widget_name(&format!("{part}{}", item.id));
            row.append(button);
        }
        let click = gtk::GestureClick::new();
        let (a, own, one) = (app.clone(), Rc::downgrade(self), item.clone());
        click.connect_released(move |click, _, _, _| {
            let Some(page) = own.upgrade() else { return };
            let mods = click.current_event_state();
            if mods.intersects(gdk::ModifierType::SHIFT_MASK | gdk::ModifierType::CONTROL_MASK) {
                page.choose(&one.id, mods.contains(gdk::ModifierType::SHIFT_MASK));
            } else {
                page.open(&a, &one);
            }
        });
        row.add_controller(click);
        let (a, own, one, target) = (app.clone(), Rc::downgrade(self), item.clone(), row.downgrade());
        ui::on_right_click(&row, move |x, y| {
            if let (Some(page), Some(row)) = (own.upgrade(), target.upgrade()) {
                page.menu(&a, &row, x, y, &one);
            }
        });
        if self.chosen.borrow().contains(&item.id) {
            row.add_css_class("ob-sel");
        }
        self.rows.borrow_mut().insert(item.id.clone(), row.clone());
        row.upcast()
    }

    fn menu(self: &Rc<Self>, app: &A, at: &impl IsA<gtk::Widget>, x: f64, y: f64, item: &Rc<ArchivedItem>) {
        let act = |text: &str, run: fn(&Rc<Page>, &A, &Rc<ArchivedItem>)| {
            let (a, own, one) = (app.clone(), self.clone(), item.clone());
            ui::item(text, move || run(&own, &a, &one))
        };
        let items = vec![
            act("Open", |page, a, one| page.open(a, one)),
            act("Restore", |page, a, one| page.restore(a, vec![one.clone()])),
            act("Delete for ever", |page, a, one| page.delete(a, vec![one.clone()])),
        ];
        ui::context_menu(at, x, y, items);
    }

    // ---- the keyboard ----

    /// Which part of which row has the keyboard.
    fn focused(&self, app: &A) -> Option<(usize, String)> {
        let now = gtk::prelude::RootExt::focus(&app.win).filter(|now| now.is_ancestor(&self.view))?;
        let name = now.widget_name();
        PARTS.iter().enumerate().find_map(|(at, part)| Some((at, name.strip_prefix(part)?.to_string())))
    }

    fn first(&self) -> Option<String> {
        self.items().first().map(|item| item.id.clone())
    }

    /// The row after one that left, or the last one.
    fn near(&self, old: &[Line], gone: &str) -> Option<String> {
        let at = old.iter().position(|line| matches!(line, Line::Item(item) if item.id == gone))?;
        let now = self.items();
        let after = old[at..].iter().find_map(|line| match line {
            Line::Item(item) => now.iter().find(|one| one.id == item.id),
            _ => None,
        });
        after.or(now.last()).map(|item| item.id.clone())
    }

    fn focus(&self, id: Option<String>, part: &str) {
        let at = id.as_ref().and_then(|id| {
            let lines = self.lines.borrow();
            lines.iter().position(|line| matches!(line, Line::Item(item) if item.id == *id))
        });
        let (Some(id), Some(at)) = (id, at) else { return };
        self.last.replace(id.clone());
        // The first row brings the line above it.
        self.view.scroll_to(if at == 1 { 0 } else { at as u32 }, gtk::ListScrollFlags::NONE, None);
        let (view, name) = (self.view.clone(), format!("{}{id}", if part.is_empty() { PARTS[0] } else { part }));
        glib::idle_add_local_once(move || {
            ui::focus_named(view.upcast_ref(), &name);
        });
    }

    fn on_key(self: &Rc<Self>, app: &A, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        let Some((part, id)) = self.focused(app) else { return glib::Propagation::Proceed };
        if mods.intersects(gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::ALT_MASK) {
            return glib::Propagation::Proceed;
        }
        let items = self.items();
        let Some(at) = items.iter().position(|item| item.id == id) else { return glib::Propagation::Proceed };
        let shift = mods.contains(gdk::ModifierType::SHIFT_MASK);
        match key {
            Key::Up | Key::Down => {
                let to = if key == Key::Up { at.checked_sub(1) } else { Some(at + 1) };
                if let Some(to) = to.and_then(|to| items.get(to)) {
                    self.focus(Some(to.id.clone()), PARTS[part]);
                    if shift {
                        if self.chosen.borrow().is_empty() {
                            self.choose(&id, false);
                        }
                        self.choose(&to.id, true);
                    }
                }
            }
            Key::Left if part > 0 => self.focus(Some(id), PARTS[part - 1]),
            Key::Right if part + 1 < PARTS.len() => self.focus(Some(id), PARTS[part + 1]),
            Key::space if part == 0 => self.choose(&id, shift),
            Key::Return | Key::KP_Enter if part == 0 => self.open(app, &items[at]),
            Key::Delete => {
                let chosen = self.chosen.borrow().contains(&id);
                self.delete(app, if chosen { self.chosen() } else { vec![items[at].clone()] });
            }
            _ => return glib::Propagation::Proceed,
        }
        glib::Propagation::Stop
    }

    // ---- restore and delete ----

    /// The rows fade, then the change is made.
    fn leave(
        self: &Rc<Self>,
        app: &A,
        gone: Vec<Rc<ArchivedItem>>,
        change: impl FnOnce(&A, &[Rc<ArchivedItem>]) + 'static,
    ) {
        if gone.is_empty() || self.leaving.replace(true) {
            return;
        }
        for item in &gone {
            self.rows.borrow().get(&item.id).inspect(|row| row.add_css_class("ob-gone"));
        }
        let (a, own) = (app.clone(), self.clone());
        let wait = if motion::enabled() && self.reading.borrow().is_none() { 120 } else { 0 };
        glib::timeout_add_local_once(Duration::from_millis(wait), move || {
            own.leaving.set(false);
            for item in &gone {
                own.rows.borrow().get(&item.id).inspect(|row| row.remove_css_class("ob-gone"));
            }
            change(&a, &gone);
        });
    }

    fn restore(self: &Rc<Self>, app: &A, items: Vec<Rc<ArchivedItem>>) {
        self.leave(app, items, restore);
    }

    fn delete(self: &Rc<Self>, app: &A, items: Vec<Rc<ArchivedItem>>) {
        let project = items.iter().find(|item| item.kind == ArchivedKind::Project);
        if let Some(project) = project {
            if items.len() > 1 {
                return app.error("Delete a project by itself: it asks for the project's key.");
            }
            let all = app.store.projects(true).unwrap_or_default();
            all.iter().find(|one| one.id == project.id).inspect(|one| dialogs::delete_project(app, one));
            return;
        }
        let (title, lost) = match items.as_slice() {
            [] => return,
            [one] => (format!("Delete {} for ever?", one.key), String::new()),
            all => {
                let names: Vec<&str> = all.iter().take(6).map(|item| item.key.as_str()).collect();
                let more = if all.len() > 6 { format!(" and {} more", all.len() - 6) } else { String::new() };
                (format!("Delete {} items for ever?", all.len()), format!("{}{more}. ", names.join(", ")))
            }
        };
        let its = if items.len() == 1 { "Its" } else { "Their" };
        let says = format!("{lost}{its} history and files go too. This cannot be undone.");
        let (a, own) = (app.clone(), self.clone());
        dialogs::confirm(app, &title, &says, "Delete for ever", move || {
            own.leave(&a, items.clone(), |app, gone| {
                if app.act(app.store.delete_archived(refs(gone))).is_some() {
                    let says = match gone {
                        [one] => format!("{} is deleted", one.key),
                        _ => format!("{} items are deleted", gone.len()),
                    };
                    toasts::show(app, &says, None);
                }
            });
        });
    }

    // ---- reading ----

    fn open(self: &Rc<Self>, app: &A, item: &Rc<ArchivedItem>) {
        app.let_go(&self.view);
        self.reading.replace(Some(item.clone()));
        ui::clear(&self.reader);
        let column = ui::vbox(8);
        column.add_css_class("ob-reader");
        let head = ui::hbox(8);
        head.add_css_class("ob-reader-head");
        let a = app.clone();
        let out = ui::button(&ui::icon("back"), "bare", "Back to the archive (Esc)", move || {
            back(&a);
        });
        head.append(&out);
        let day = day(item);
        let since = match day.as_str() {
            "Today" | "Yesterday" => format!("Archived {}", day.to_lowercase()),
            _ => format!("Archived on {day}"),
        };
        let since = ui::lbl(&since, "dim");
        since.set_hexpand(true);
        head.append(&since);
        let (a, own, one) = (app.clone(), Rc::downgrade(self), item.clone());
        head.append(&ui::text_button("Restore", "pill primary", move || {
            own.upgrade().inspect(|page| page.restore(&a, vec![one.clone()]));
        }));
        column.append(&head);
        let project = item.kind == ArchivedKind::Project;
        let of = if project { item.key.clone() } else { format!("{}, {}", item.key, item.project_name) };
        column.append(&ui::lbl(&of, "faint small"));
        column.append(&ui::wrapped(&item.name, "h1", 1));
        match item.kind {
            ArchivedKind::Task => {
                if let Ok(Some(task)) = app.store.task(item.id.clone()) {
                    read_task(app, &column, &task);
                }
            }
            ArchivedKind::Prototype => read_prototype(app, &column, item),
            // ponytail: a design page is read as its outline, tables, and comments, as on Windows.
            ArchivedKind::Canvas | ArchivedKind::Project => {
                let without = BTreeSet::from([if project { "repo" } else { "brief" }.to_string()]);
                let answer = handoff::read(app, &item.key, &without, !project, None);
                let text = answer["markdown"].as_str().unwrap_or_default();
                // Its own first heading is the title above it.
                let body: Vec<&str> = text.lines().skip_while(|line| line.starts_with("# ")).collect();
                text_of(app, &column, body.join("\n").trim());
            }
        }
        self.reader.append(&wrap::column(&column, 640));
        self.shows();
        out.grab_focus();
    }
}

fn refs(items: &[Rc<ArchivedItem>]) -> Vec<ArchivedRef> {
    items.iter().map(|item| ArchivedRef { kind: item.kind, id: item.id.clone() }).collect()
}

/// Brings items back, all or none, and says where they are, with Open and Undo.
fn restore(app: &A, items: &[Rc<ArchivedItem>]) {
    let Some(restored) = app.act(app.store.restore_archived(refs(items))) else { return };
    let says = is_back(items, restored.first().map_or("", |one| one.lane.as_str()));
    // Back in a project that is put away itself: nobody sees it until the project is back too.
    let shown = app.store.projects(false).unwrap_or_default();
    let mut hidden: Vec<&Rc<ArchivedItem>> = items
        .iter()
        .filter(|item| item.kind != ArchivedKind::Project && shown.iter().all(|one| one.id != item.project_id))
        .collect();
    hidden.dedup_by(|a, b| a.project_id == b.project_id);
    let mut actions: Vec<(String, Box<dyn Fn()>)> = Vec::new();
    let mut text = says;
    match (hidden.as_slice(), items) {
        ([], [one]) => {
            let (a, one) = (app.clone(), one.clone());
            actions.push(("Open".into(), Box::new(move || open_restored(&a, &one))));
        }
        ([], _) => {}
        ([one], _) => {
            text += &format!(". {} is archived too, so it doesn't show yet.", one.project_name);
            let project = ArchivedItem {
                kind: ArchivedKind::Project,
                id: one.project_id.clone(),
                name: one.project_name.clone(),
                ..(***one).clone()
            };
            let (a, project) = (app.clone(), Rc::new(project));
            let restores = Box::new(move || restore(&a, std::slice::from_ref(&project)));
            actions.push((format!("Restore {}", one.project_name), restores));
        }
        _ => text += ". Some are in projects that are archived too, so they don't show yet.",
    }
    let (a, own) = (app.clone(), items.to_vec());
    actions.push(("Undo".into(), Box::new(move || put_away(&a, &own))));
    let stays = if hidden.is_empty() { 5 } else { 10 };
    toasts::say(app, toasts::Toast { id: "archive-restored", text, actions, stays, ..Default::default() });
}

/// The Undo of a restore.
fn put_away(app: &A, items: &[Rc<ArchivedItem>]) {
    let tasks: Vec<&str> = items.iter().filter(|i| i.kind == ArchivedKind::Task).map(|i| i.id.as_str()).collect();
    if !tasks.is_empty() {
        picks::call(app, "set_tasks_archived", &json!({ "ids": tasks, "archived": true }));
    }
    for item in items {
        match item.kind {
            ArchivedKind::Task => {}
            ArchivedKind::Project => drop(app.act(app.store.set_project_archived(item.id.clone(), true))),
            ArchivedKind::Prototype => drop(app.act(app.store.set_prototype_archived(item.id.clone(), true))),
            ArchivedKind::Canvas => {
                match canvas_edit::call(&app.store, "archive_canvas", json!({ "canvas": item.key })) {
                    Ok(_) => app.refresh(),
                    Err(why) => app.error(&why),
                }
            }
        }
    }
}

fn open_restored(app: &A, item: &ArchivedItem) {
    match item.kind {
        ArchivedKind::Project => app.open_project(&item.id),
        ArchivedKind::Task => {
            if let Ok(Some(task)) = app.store.task(item.id.clone()) {
                app.open_task(&task);
            }
        }
        ArchivedKind::Canvas | ArchivedKind::Prototype => app.open_design(&item.key),
    }
}

/// Markdown as it shows, for reading only.
fn text_of(app: &A, column: &gtk::Box, text: &str) -> Option<markdown::Notes> {
    if text.trim().is_empty() {
        return None;
    }
    let field = markdown::field(app);
    field.set_editable(false);
    field.set_cursor_visible(false);
    // No keyboard and no pointer: a line would show its marks, and a box could be ticked.
    field.set_focusable(false);
    field.set_can_target(false);
    field.buffer().set_text(text.trim());
    field.set_margin_top(8);
    column.append(&field);
    Some(field)
}

fn read_task(app: &A, column: &gtk::Box, task: &TaskItem) {
    let lanes = app.store.lanes(task.project_id.clone()).unwrap_or_default();
    let labels = app.store.labels(task.project_id.clone()).unwrap_or_default();
    let modules = app.store.modules(task.project_id.clone()).unwrap_or_default();
    let mut facts: Vec<String> = Vec::new();
    facts.extend(lanes.iter().find(|lane| lane.id == task.lane_id).map(|lane| lane.name.clone()));
    if task.priority != Priority::NoPriority {
        facts.push(format!("{} priority", ui::prio_title(task.priority)));
    }
    facts.extend(task.due_date.as_ref().map(|day| format!("due {}", ui::due_text(day))));
    facts.extend(modules.iter().find(|one| Some(&one.id) == task.module_id.as_ref()).map(|one| one.name.clone()));
    facts.extend(labels.iter().filter(|one| task.label_ids.contains(&one.id)).map(|one| one.name.clone()));
    let line = ui::hbox(8);
    line.append(&ui::glyph(Glyph::Status(task.status, false), 16));
    let words = ui::wrapped(&facts.join(", "), "dim", 1);
    words.set_hexpand(true);
    line.append(&words);
    column.append(&line);
    let notes = text_of(app, column, &task.notes);
    let loose = ui::vbox(12);
    column.append(&loose);
    if !task.how_to_test.trim().is_empty() {
        let heading = ui::lbl("How to test", "strong");
        heading.set_margin_top(16);
        column.append(&heading);
    }
    let how = text_of(app, column, &task.how_to_test);
    let texts = format!("{}\n{}", task.notes, task.how_to_test);
    let named: Vec<String> = texts.lines().filter_map(markdown::picture).map(String::from).collect();
    pictures::load(pictures::of(app, &task.id), move |read| {
        for picture in read.iter().filter(|(name, _)| !named.contains(name)).map(|(_, picture)| picture) {
            loose.append(&shown(picture));
        }
        [notes, how].into_iter().flatten().for_each(|field| field.set_pictures(read.clone()));
    });
}

fn shown(picture: &gdk::Texture) -> gtk::Picture {
    let shown = gtk::Picture::for_paintable(picture);
    shown.set_content_fit(gtk::ContentFit::ScaleDown);
    shown.set_halign(gtk::Align::Start);
    shown.set_size_request(-1, picture.height().min(420));
    shown
}

fn read_prototype(app: &A, column: &gtk::Box, item: &ArchivedItem) {
    let all = app.store.prototypes(item.project_id.clone(), true).unwrap_or_default();
    let Some(prototype) = all.iter().find(|one| one.id == item.id) else { return };
    column.append(&ui::lbl(&format!("Version {}", prototype.version), "dim"));
    if let Ok(picture) = gdk::Texture::from_filename(diagram::picture_file(&item.id)) {
        column.append(&shown(&picture));
    }
    text_of(app, column, &prototype.description);
}

/// Opens the first task, for a picture of a test run.
pub fn test_open(app: &A) {
    let Some(page) = app.archive.borrow().clone() else { return };
    page.items().iter().find(|item| item.kind == ArchivedKind::Task).inspect(|item| page.open(app, item));
}

#[cfg(test)]
mod tests {
    use super::*;

    fn item(kind: ArchivedKind, elsewhere: bool) -> ArchivedItem {
        ArchivedItem {
            kind,
            id: "1".into(),
            key: "WEB-12".into(),
            name: "Fonts".into(),
            project_id: "p".into(),
            project_name: "Site".into(),
            project_archived: false,
            archived_at: 0,
            status: None,
            tasks: 14,
            elsewhere,
        }
    }

    #[test]
    fn a_row_says_what_it_is_and_when_it_was_put_away() {
        assert_eq!(fact(&item(ArchivedKind::Project, false), "Nov 30"), "Project, 14 tasks, Nov 30");
        assert_eq!(fact(&item(ArchivedKind::Task, false), "Dec 18"), "Dec 18");
        assert_eq!(fact(&item(ArchivedKind::Prototype, true), "Dec 9"), "Prototype, Site, Dec 9");
    }

    #[test]
    fn a_restored_item_says_where_it_is() {
        let one = |kind| vec![Rc::new(item(kind, false))];
        assert_eq!(is_back(&one(ArchivedKind::Task), "Backlog"), "WEB-12 is back in Backlog");
        assert_eq!(is_back(&one(ArchivedKind::Canvas), ""), "WEB-12 is back in Design");
        assert_eq!(is_back(&one(ArchivedKind::Project), ""), "Fonts is back");
        let two = [one(ArchivedKind::Task), one(ArchivedKind::Project)].concat();
        assert_eq!(is_back(&two, "Backlog"), "2 items are back");
    }
}
