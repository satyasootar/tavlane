//! Modules: each part of the project as a small plan, with what it is for, how far it is, and its next
//! open tasks. The page is kept while it shows, and its cards are made again only when what they show
//! differs: a module may be written on it (`Form`).

use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use serde_json::json;
use tavlane_core::{Lane, Module, PinKind, Priority, TaskItem, TaskStatus};

use crate::ui::{self, Glyph, Item};
use crate::{A, Filter, State, View, board, dialogs, home, motion, new_task, pages, picks, wrap};

/// How many open tasks a card shows.
const SHOWN: usize = 5;

/// One module as the page shows it, or with no module the tasks without one: its open tasks in the order
/// to do them, and how many are done.
pub struct Plan<'a> {
    pub module: Option<&'a Module>,
    pub open: Vec<&'a TaskItem>,
    pub done: usize,
}

impl Plan<'_> {
    fn name(&self) -> &str {
        self.module.map_or("No module", |module| &module.name)
    }

    fn id(&self) -> &str {
        self.module.map_or("", |module| &module.id)
    }

    fn total(&self) -> usize {
        self.open.len() + self.done
    }

    fn finished(&self) -> bool {
        self.module.is_some() && self.done > 0 && self.open.is_empty()
    }

    /// A module has no date of its own: the first due date of its open tasks.
    fn next_due(&self) -> Option<&str> {
        self.open.iter().filter_map(|task| task.due_date.as_deref()).min()
    }
}

/// Every module in its order, then the tasks without one, when some are open. The rules and the tests are
/// those of `ModulePlan` in the Windows app: change both.
pub fn plans<'a>(modules: &'a [Module], tasks: &'a [TaskItem], lanes: &[Lane], today: &str) -> Vec<Plan<'a>> {
    // Late first, the longest late at the top; then what is being worked on; then board order.
    let order = |task: &TaskItem| match task.due_date.as_deref() {
        Some(due) if due < today => (0, due.to_string(), 0),
        _ => {
            let place = lanes.iter().filter(|lane| lane.status != TaskStatus::Backlog);
            let place = place.into_iter().position(|lane| lane.id == task.lane_id).unwrap_or(lanes.len());
            (if task.status == TaskStatus::Doing { 1 } else { 2 }, String::new(), place)
        }
    };
    let plan = |module: Option<&'a Module>| {
        let own = module.map(|module| &module.id);
        let (done, mut open): (Vec<_>, Vec<_>) = tasks
            .iter()
            .filter(|task| task.module_id.as_ref() == own)
            .partition(|task| task.status == TaskStatus::Done);
        open.sort_by_cached_key(|task| order(task));
        Plan { module, open, done: done.len() }
    };
    let mut plans: Vec<Plan> = modules.iter().map(|module| plan(Some(module))).collect();
    plans.extend(Some(plan(None)).filter(|loose| !loose.open.is_empty()));
    plans
}

/// What is in the air over the page.
#[derive(Clone)]
enum Held {
    Task(String),
    Module(String),
}

/// The card that writes a module: a new one when `of` is empty.
struct Form {
    of: String,
    card: gtk::Box,
}

pub struct Modules {
    /// The form and the cards, and under them the finished modules, the list, or the words that there are none.
    cards: gtk::Box,
    rest: gtk::Box,
    stamp: RefCell<String>,
    /// How far each line was when it was last drawn; it goes on from there.
    fractions: RefCell<HashMap<String, f64>>,
    held: RefCell<Option<Held>>,
    form: RefCell<Option<Form>>,
    /// What has the keyboard once the page shows what was written.
    next: RefCell<Option<String>>,
}

/// New module: an empty card first on the page.
pub fn new(app: &A) {
    write(app, "");
}

fn write(app: &A, id: &str) {
    if app.st.borrow().view != View::Modules || app.st.borrow().full {
        app.go(View::Modules);
    }
    app.st.borrow_mut().module_form = Some(id.to_string());
    app.refresh();
}

pub fn bar(app: &A, s: &State) -> gtk::Box {
    let bar = ui::hbox(6);
    bar.add_css_class("ob-page-head");
    let title = ui::lbl("Modules", "strong");
    title.set_margin_start(12);
    bar.append(&title);
    bar.append(&ui::spacer());
    for (list, icon, title) in [(false, "grid", "Cards"), (true, "list", "List")] {
        let a = app.clone();
        let one = pages::choice(icon, title, s.modules_list == list, s.compact, move || a.set_modules_list(list));
        one.set_widget_name(&format!("modules-view-{icon}"));
        bar.append(&one);
    }
    let inside = ui::hbox(6);
    inside.append(&ui::icon("plus"));
    inside.append(&ui::lbl("New module", ""));
    let a = app.clone();
    let add = ui::button(&inside, "pill primary", "", move || new(&a));
    add.set_widget_name("modules-new");
    add.set_margin_start(6);
    bar.append(&add);
    bar
}

pub fn build() -> (gtk::Box, Rc<Modules>) {
    let (cards, rest) = (wrap::columns(), ui::vbox(12));
    let body = ui::vbox(0);
    body.add_css_class("ob-modules");
    body.append(&cards);
    body.append(&rest);
    let page = Modules {
        cards,
        rest,
        stamp: RefCell::default(),
        fractions: RefCell::default(),
        held: RefCell::default(),
        form: RefCell::default(),
        next: RefCell::default(),
    };
    (body, Rc::new(page))
}

pub fn fill(app: &A, s: &State, page: &Rc<Modules>) {
    // A card taken away ends a drag that began on it.
    if page.held.borrow().is_some() {
        return;
    }
    page.sync_form(app, s);
    let plans = plans(&s.modules, &s.tasks, &s.lanes, &ui::today());
    let mut stamp = format!("{:?}{:?}{:?}", s.lanes, s.selected, s.module_form);
    for plan in &plans {
        stamp += &format!("{:?}{}{:?}", plan.module, plan.done, plan.next_due());
        stamp += &format!("{}{:?}", plan.open.len(), &plan.open[..plan.open.len().min(SHOWN)]);
    }
    if page.stamp.replace(stamp.clone()) == stamp {
        return;
    }
    let form = page.form.borrow().as_ref().map(|form| (form.of.clone(), form.card.clone()));
    let mut focused = page.next.take();
    if let Some(now) = gtk::prelude::RootExt::focus(&app.win)
        && (now.is_ancestor(&page.cards) || now.is_ancestor(&page.rest))
        && !form.as_ref().is_some_and(|(_, card)| now.is_ancestor(card))
    {
        focused = focused.or(Some(now.widget_name().to_string()));
        gtk::prelude::GtkWindowExt::set_focus(&app.win, gtk::Widget::NONE);
    }
    // The form stays where it is, or its field would lose the caret.
    let is_form = |widget: &gtk::Widget| form.as_ref().is_some_and(|(_, card)| card == widget);
    let mut child = page.cards.first_child();
    while let Some(one) = child {
        child = one.next_sibling();
        if !is_form(&one) {
            page.cards.remove(&one);
        }
    }
    ui::clear(&page.rest);

    let last = std::cell::RefCell::new(None::<gtk::Widget>);
    let put = |widget: gtk::Widget| {
        if widget.parent().is_none() {
            page.cards.insert_child_after(&widget, last.borrow().as_ref());
        }
        last.replace(Some(widget));
    };
    let (finished, working): (Vec<&Plan>, Vec<&Plan>) = plans.iter().partition(|plan| plan.finished());
    let written = form.as_ref().map_or("", |(of, _)| of.as_str());
    let writes = |plan: &Plan| !written.is_empty() && plan.id() == written;
    let in_place = !s.modules_list && working.iter().any(|plan| writes(plan));
    if let Some((_, card)) = form.as_ref().filter(|_| !in_place) {
        put(card.clone().upcast());
    }
    wrap::first_apart(&page.cards, form.is_some() && written.is_empty());
    if s.modules.is_empty() && form.is_none() {
        page.rest.append(&none(app));
    } else if s.modules_list && !s.modules.is_empty() {
        let list = ui::vbox(2);
        list.set_margin_top(if form.is_some() { 12 } else { 0 });
        for plan in working.iter().chain(&finished).filter(|plan| !writes(plan)) {
            list.append(&line(app, page, plan));
        }
        page.rest.append(&list);
    } else if !s.modules.is_empty() {
        // ponytail: every card is made at once; make them as they come into view if a project has hundreds.
        for plan in working {
            match &form {
                Some((_, own)) if writes(plan) => put(own.clone().upcast()),
                _ => put(card(app, s, page, plan).upcast()),
            }
        }
        if !finished.is_empty() {
            let title = ui::lbl("Finished", "strong");
            title.set_margin_top(28);
            page.rest.append(&title);
            let folded = wrap::columns();
            for plan in finished.iter().filter(|plan| !writes(plan)) {
                folded.append(&card(app, s, page, plan));
            }
            page.rest.append(&folded);
        }
    }
    if let Some(name) = focused.filter(|name| !name.is_empty()) {
        let _ = ui::focus_named(page.cards.upcast_ref(), &name) || ui::focus_named(page.rest.upcast_ref(), &name);
    }
}

fn none(app: &A) -> gtk::Box {
    let body = ui::vbox(8);
    body.set_halign(gtk::Align::Center);
    body.set_margin_top(96);
    for (text, class) in
        [("No modules yet", "strong"), ("A module is a part of the project you want to finish, such as Launch.", "dim")]
    {
        let words = ui::wrapped(text, class, 60);
        words.set_halign(gtk::Align::Center);
        body.append(&words);
    }
    let a = app.clone();
    let add = ui::text_button("New module", "pill primary", move || new(&a));
    add.set_widget_name("modules-empty-new");
    add.set_halign(gtk::Align::Center);
    add.set_margin_top(6);
    body.append(&add);
    body
}

// ---- a card ----

fn card(app: &A, s: &State, page: &Rc<Modules>, plan: &Plan) -> gtk::Box {
    let card = gtk::Box::builder()
        .orientation(gtk::Orientation::Vertical)
        .spacing(12)
        .accessible_role(gtk::AccessibleRole::Group)
        .build();
    card.add_css_class("ob-block");
    card.add_css_class("ob-module");
    card.update_property(&[gtk::accessible::Property::Label(&says(plan))]);

    let head = ui::hbox(6);
    head.append(&mark(plan));
    let name = shows(app, plan);
    name.child().inspect(|words| words.add_css_class("ob-module-name"));
    head.append(&name);
    head.append(&ui::spacer());
    head.append(&due(plan));
    if let Some(module) = plan.module {
        head.append(&dots(app, module));
        drags(app, page, &head, Held::Module(module.id.clone()));
    }
    card.append(&head);
    if let Some(module) = plan.module.filter(|_| !plan.finished()) {
        if !module.description.is_empty() {
            let about = ui::lbl(&module.description.replace('\n', " "), "dim");
            about.set_tooltip_text(Some(&module.description));
            card.append(&about);
        }
        let row = ui::hbox(12);
        let line = progress(page, plan);
        line.set_hexpand(true);
        row.append(&line);
        row.append(&ui::lbl(&format!("{} of {}", plan.done, plan.total()), "dim small"));
        card.append(&row);
    }
    let rows = ui::vbox(0);
    for task in plan.open.iter().take(SHOWN) {
        rows.append(&task_row(app, s, page, task));
    }
    let quiet = |icon: Option<&'static str>, text: &str, name: String, run: Box<dyn Fn()>| {
        let inside = ui::hbox(10);
        icon.inspect(|icon| inside.append(&ui::icon(icon)));
        inside.append(&ui::lbl(text, ""));
        let button = ui::button(&inside, "bare out quiet-row", "", run);
        button.set_widget_name(&name);
        button.set_halign(gtk::Align::Start);
        button
    };
    let filter = filter(plan);
    if plan.open.len() > SHOWN {
        let (a, more) = (app.clone(), plan.open.len() - SHOWN);
        let show = Box::new(move || a.show_items(filter.clone()));
        rows.append(&quiet(None, &format!("{more} more"), format!("module-more-{}", plan.name()), show));
    }
    if let Some(module) = plan.module.filter(|_| !plan.finished()) {
        let (a, id) = (app.clone(), module.id.clone());
        let add = Box::new(move || {
            new_task::in_module(&a, &id).inspect(|draft| new_task::begin(&a, draft.clone()));
        });
        let name = format!("module-new-task-{}", module.name);
        rows.append(&quiet(Some("plus"), &format!("New task in {}", module.name), name, add));
    }
    if rows.first_child().is_some() {
        card.append(&rows);
    }
    takes(app, page, &card, plan);
    menu_on(app, &card, plan);
    card
}

fn says(plan: &Plan) -> String {
    format!("{}, {} of {} done", plan.name(), plan.done, plan.total())
}

fn filter(plan: &Plan) -> Filter {
    Filter::module(plan.id())
}

fn mark(plan: &Plan) -> gtk::DrawingArea {
    if plan.finished() { ui::glyph(Glyph::Status(TaskStatus::Done, false), 16) } else { ui::icon("layers") }
}

/// The module's name, which shows its tasks.
fn shows(app: &A, plan: &Plan) -> gtk::Button {
    let (a, filter) = (app.clone(), filter(plan));
    let name = ui::button(&ui::lbl(plan.name(), ""), "bare", plan.name(), move || a.show_items(filter.clone()));
    name.set_widget_name(&format!("module-view-{}", plan.name()));
    name.update_property(&[gtk::accessible::Property::Label(&format!("Show the tasks of {}", plan.name()))]);
    name
}

fn due(plan: &Plan) -> gtk::Label {
    let next = plan.next_due().map(|day| format!("Next due {}", ui::due_text(day)));
    ui::lbl(&next.unwrap_or_default(), "dim small")
}

/// The 4 px line. It grows from the left as the page opens, and goes on from where it was when the count
/// changes.
fn progress(page: &Modules, plan: &Plan) -> gtk::ProgressBar {
    let line = pages::progress(plan.done, plan.total());
    line.add_css_class("ob-quiet");
    let to = line.fraction();
    let from = page.fractions.borrow_mut().insert(plan.id().to_string(), to).unwrap_or(0.0);
    if from != to {
        let own = line.downgrade();
        motion::run(&line, 400, move |left| {
            own.upgrade().inspect(|line| line.set_fraction(to + (from - to) * left));
            true
        });
    }
    line
}

fn task_row(app: &A, s: &State, page: &Rc<Modules>, task: &TaskItem) -> gtk::Box {
    let key = s.projects.iter().find(|project| project.id == s.pid).map_or("", |project| project.key.as_str());
    // Named as a card is, so the commands on a task work here too.
    let mut row = home::Row::task(format!("card-{}", task.id), pages::task_id(key, task), task, &s.lanes);
    row.prio = Priority::NoPriority;
    row.trailing = task.due_date.as_deref().map(ui::due_text).unwrap_or_default();
    row.class = pages::due_class(task);
    row.tip = task.title.clone();
    let (a, id) = (app.clone(), task.id.clone());
    let row = row.build(app, Some(task), move || a.select(Some(id.clone())));
    row.add_css_class("ob-low");
    if s.selected.as_ref() == Some(&task.id) {
        row.add_css_class("ob-sel");
    }
    let (a, id, target) = (app.clone(), task.id.clone(), row.downgrade());
    ui::on_right_click(&row, move |x, y| {
        if let Some((row, task)) = target.upgrade().zip(a.task(&id)) {
            ui::context_menu(&row, x, y, pages::task_items(&a, &task));
        }
    });
    drags(app, page, &row, Held::Task(task.id.clone()));
    row
}

// ---- the menu ----

fn dots(app: &A, module: &Module) -> gtk::Button {
    let dots = ui::button(&ui::icon("dots"), "bare", "More", || {});
    dots.set_widget_name(&format!("module-menu-{}", module.name));
    dots.update_property(&[gtk::accessible::Property::Label(&format!("More for {}", module.name))]);
    let (a, id) = (app.clone(), module.id.clone());
    dots.connect_clicked(move |dots| {
        let pop = ui::menu(items(&a, &id));
        ui::show_at(&a, &pop, dots, dots.width(), dots.height() + 4, gtk::PositionType::Bottom);
        pop.set_halign(gtk::Align::End);
    });
    dots
}

fn menu_on(app: &A, at: &gtk::Box, plan: &Plan) {
    let Some(module) = plan.module else { return };
    let (a, id, target) = (app.clone(), module.id.clone(), at.downgrade());
    ui::on_right_click(at, move |x, y| {
        // A task's row has a menu of its own.
        let Some(at) = target.upgrade() else { return };
        let on_task = at
            .pick(x, y, gtk::PickFlags::DEFAULT)
            .and_then(|hit| std::iter::successors(Some(hit), |w| w.parent()).find(|w| w.has_css_class("ob-task-row")));
        if on_task.is_none() {
            ui::context_menu(&at, x, y, items(&a, &id));
        }
    });
}

pub fn items(app: &A, id: &str) -> Vec<Item> {
    let s = app.st.borrow();
    let Some(at) = s.modules.iter().position(|module| module.id == id) else { return Vec::new() };
    let module = s.modules[at].clone();
    let pinned = s.pins.iter().any(|pin| pin.kind == PinKind::Module && pin.item_id == id);
    let mut items = Vec::new();
    let (a, own) = (app.clone(), id.to_string());
    items.push(ui::item("Show its tasks", move || a.show_items(Filter::module(&own))));
    let (a, own) = (app.clone(), id.to_string());
    items.push(ui::item("Edit", move || write(&a, &own)));
    let mut step = |title: &str, to: usize| {
        let (a, own) = (app.clone(), id.to_string());
        items.push(ui::item(title, move || drop(a.act(a.store.move_module(own.clone(), to as u32)))));
    };
    if at > 0 {
        step("Move up", at - 1);
    }
    if at + 1 < s.modules.len() {
        step("Move down", at + 1);
    }
    let (a, own) = (app.clone(), id.to_string());
    let pin = if pinned { "Unpin" } else { "Pin to sidebar" };
    items.push(ui::item(pin, move || a.toggle_pin(PinKind::Module, &own, pinned)));
    let a = app.clone();
    items.push(ui::item("Delete…", move || {
        let (b, id) = (a.clone(), module.id.clone());
        let title = format!("Delete the module “{}”?", module.name);
        dialogs::confirm(&a, &title, "Its tasks stay, without a module.", "Delete", move || {
            b.act(b.store.delete_module(id.clone()));
        });
    }));
    items
}

// ---- dragging ----

fn drags(app: &A, page: &Rc<Modules>, widget: &gtk::Box, held: Held) {
    let (begun, ended) = (Rc::downgrade(page), Rc::downgrade(page));
    let (a, own) = (app.clone(), held.clone());
    let id = match &held {
        Held::Task(id) | Held::Module(id) => id.clone(),
    };
    board::drags(
        widget,
        0.0,
        move || Some(id.clone()),
        move || drop(begun.upgrade().inspect(|page| drop(page.held.replace(Some(own.clone()))))),
        move || {
            ended.upgrade().inspect(|page| drop(page.held.take()));
            a.refresh();
        },
    );
}

/// A card or a line takes a task, which changes its module, and another module, which changes the order.
fn takes(app: &A, page: &Rc<Modules>, widget: &gtk::Box, plan: &Plan) {
    let drop_on = gtk::DropTarget::new(glib::types::Type::STRING, gdk::DragAction::MOVE);
    let (a, own, to) = (app.clone(), Rc::downgrade(page), plan.id().to_string());
    let wanted = Rc::new(move || {
        let held = own.upgrade()?.held.borrow().clone()?;
        let other = match &held {
            Held::Task(id) => a.task(id)?.module_id.unwrap_or_default() != to,
            Held::Module(id) => !to.is_empty() && *id != to,
        };
        other.then_some(held)
    });
    let (over, target) = (wanted.clone(), widget.downgrade());
    let look = move || {
        if over().is_none() {
            return gdk::DragAction::empty();
        }
        target.upgrade().inspect(|widget| widget.add_css_class("ob-taking"));
        gdk::DragAction::MOVE
    };
    let enter = look.clone();
    drop_on.connect_enter(move |_, _, _| enter());
    drop_on.connect_motion(move |_, _, _| look());
    let target = widget.downgrade();
    drop_on.connect_leave(move |_| drop(target.upgrade().inspect(|widget| widget.remove_css_class("ob-taking"))));
    let (a, to, name) = (app.clone(), plan.id().to_string(), plan.name().to_string());
    drop_on.connect_drop(move |_, _, _, _| match wanted() {
        Some(Held::Task(id)) => {
            let Some(task) = a.task(&id) else { return false };
            let (had, number) = {
                let s = a.st.borrow();
                let had = s.modules.iter().find(|module| Some(&module.id) == task.module_id.as_ref());
                let key = s.projects.iter().find(|project| project.id == s.pid).map_or("", |p| p.key.as_str());
                (had.map_or(String::new(), |module| module.name.clone()), pages::task_id(key, &task))
            };
            let (new, says) = if to.is_empty() {
                (String::new(), format!("{number} has no module now"))
            } else {
                (name.clone(), format!("{number} moved to {name}"))
            };
            picks::save(&a, vec![(id, json!({ "module": new }), json!({ "module": had }))], Some(says))
        }
        Some(Held::Module(id)) => {
            let at = a.st.borrow().modules.iter().position(|module| module.id == to);
            at.is_some_and(|at| a.act(a.store.move_module(id, at as u32)).is_some())
        }
        None => false,
    });
    widget.add_controller(drop_on);
}

// ---- the list ----

/// A module as one line of 44 px, for a project with many.
fn line(app: &A, page: &Rc<Modules>, plan: &Plan) -> gtk::Box {
    let row = ui::hbox(10);
    row.add_css_class("ob-task-row");
    row.add_css_class("ob-module-line");
    row.set_widget_name(&format!("module-row-{}", plan.name()));
    row.append(&mark(plan));
    let name = shows(app, plan);
    name.set_size_request(150, -1);
    name.child().and_downcast::<gtk::Label>().inspect(|words| {
        words.set_max_width_chars(18);
        words.set_width_chars(18);
        words.add_css_class("ob-module-name");
    });
    row.append(&name);
    let text = plan.module.map_or(String::new(), |module| module.description.replace('\n', " "));
    let about = ui::lbl(&text, "dim");
    about.set_hexpand(true);
    row.append(&about);
    row.append(&due(plan));
    if plan.module.is_some() {
        let line = progress(page, plan);
        line.set_size_request(120, -1);
        row.append(&line);
    }
    let count = ui::lbl(&format!("{} of {}", plan.done, plan.total()), "dim small");
    count.set_size_request(52, -1);
    count.set_xalign(1.0);
    row.append(&count);
    match plan.module {
        Some(module) => {
            row.append(&dots(app, module));
            drags(app, page, &row, Held::Module(module.id.clone()));
        }
        None => {
            let room = ui::hbox(0);
            room.set_size_request(30, -1);
            row.append(&room);
        }
    }
    // The name is the button; the rest of the line does the same for the pointer.
    let (a, filter) = (app.clone(), filter(plan));
    let click = gtk::GestureClick::new();
    click.connect_released(move |_, _, _, _| a.show_items(filter.clone()));
    row.add_controller(click);
    takes(app, page, &row, plan);
    menu_on(app, &row, plan);
    row
}

// ---- writing a module ----

impl Modules {
    /// Makes the card that `State::module_form` asks for, or takes it away.
    fn sync_form(&self, app: &A, s: &State) {
        let has = self.form.borrow().as_ref().map(|form| form.of.clone());
        if has == s.module_form {
            return;
        }
        if let Some(old) = self.form.take() {
            app.let_go(&old.card);
            self.cards.remove(&old.card);
        }
        let Some(of) = s.module_form.clone() else { return };
        let module = s.modules.iter().find(|module| module.id == of);
        let card = self::form(app, module);
        self.form.replace(Some(Form { of, card }));
    }
}

fn close(app: &A, next: String) {
    app.st.borrow_mut().module_form = None;
    app.modules.borrow().as_ref().inspect(|page| drop(page.next.replace(Some(next))));
    app.refresh();
}

/// Return goes to the description, Ctrl+Return saves, Escape puts it back.
fn form(app: &A, module: Option<&Module>) -> gtk::Box {
    let card = ui::vbox(10);
    card.add_css_class("ob-block");
    card.add_css_class("ob-module");
    card.add_css_class("ob-writing");
    card.set_widget_name("module-form");
    let name = gtk::Entry::new();
    name.set_placeholder_text(Some("Name, such as Launch"));
    name.set_text(module.map_or("", |module| &module.name));
    name.set_widget_name("module-name");
    name.update_property(&[gtk::accessible::Property::Label("Module name")]);
    let missing = ui::lbl("Write a name first.", "late small");
    missing.set_visible(false);
    let about = gtk::TextView::new();
    about.add_css_class("ob-notes");
    about.set_wrap_mode(gtk::WrapMode::WordChar);
    about.set_accepts_tab(false);
    about.set_widget_name("module-description");
    about.update_property(&[gtk::accessible::Property::Label("Description")]);
    about.buffer().set_text(module.map_or("", |module| &module.description));
    let hint = crate::layer::cut("What must be true when it is done?", "faint");
    hint.set_halign(gtk::Align::Start);
    hint.set_valign(gtk::Align::Start);
    hint.set_margin_start(11);
    hint.set_margin_top(9);
    hint.set_can_target(false);
    let over = gtk::Overlay::new();
    over.set_child(Some(&about));
    over.add_overlay(&hint);
    let empty = {
        let hint = hint.clone();
        move |buffer: &gtk::TextBuffer| hint.set_visible(buffer.char_count() == 0)
    };
    empty(&about.buffer());
    about.buffer().connect_changed(empty);
    card.append(&name);
    card.append(&missing);
    card.append(&over);

    let back = module.map_or("modules-new".to_string(), |module| format!("module-view-{}", module.name));
    let id = module.map(|module| module.id.clone());
    let save = Rc::new({
        let (a, name, about, missing) = (app.clone(), name.clone(), about.clone(), missing.clone());
        move || {
            let title = name.text().trim().to_string();
            if title.is_empty() {
                missing.set_visible(true);
                name.add_css_class("ob-wrong");
                name.grab_focus();
                return;
            }
            let buffer = about.buffer();
            let text = buffer.text(&buffer.start_iter(), &buffer.end_iter(), false).trim().to_string();
            let (pid, now) = {
                let s = a.st.borrow();
                (s.pid.clone(), s.modules.iter().find(|module| Some(&module.id) == id.as_ref()).cloned())
            };
            // The module as it is now, with what was written: another edit meanwhile keeps its order.
            let saved = match now {
                Some(now) => a.store.update_module(Module { name: title.clone(), description: text, ..now }),
                None => a.store.create_module(pid, title.clone(), text),
            };
            if a.act(saved).is_some() {
                close(&a, format!("module-view-{title}"));
            }
        }
    });
    name.connect_changed({
        let missing = missing.clone();
        move |name| {
            missing.set_visible(false);
            name.remove_css_class("ob-wrong");
        }
    });
    let cancel = Rc::new({
        let a = app.clone();
        move || close(&a, back.clone())
    });
    let foot = ui::hbox(8);
    let words = ui::lbl("Ctrl Enter saves, Esc cancels", "dim small");
    words.set_hexpand(true);
    foot.append(&words);
    let run = cancel.clone();
    foot.append(&ui::text_button("Cancel", "bare", move || run()));
    let run = save.clone();
    foot.append(&ui::text_button("Save", "pill primary", move || run()));
    card.append(&foot);

    let to = about.clone();
    name.connect_activate(move |_| {
        to.grab_focus();
    });
    let keys = gtk::EventControllerKey::new();
    // Before the description hears it: Return with Ctrl would be a new line.
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    keys.connect_key_pressed(move |_, key, _, mods| {
        match key {
            gdk::Key::Escape => cancel(),
            gdk::Key::Return | gdk::Key::KP_Enter if mods.contains(gdk::ModifierType::CONTROL_MASK) => save(),
            _ => return glib::Propagation::Proceed,
        }
        glib::Propagation::Stop
    });
    card.add_controller(keys);
    glib::idle_add_local_once(move || {
        name.grab_focus();
    });
    card
}

#[cfg(test)]
mod tests {
    use super::*;
    use tavlane_core::ProjectStore;

    #[test]
    fn a_plan_has_what_is_late_first_then_what_is_worked_on() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let launch = store.create_module(project.id.clone(), "Launch".into(), String::new()).unwrap();
        let blog = store.create_module(project.id.clone(), "Blog".into(), String::new()).unwrap();
        let lanes = store.lanes(project.id.clone()).unwrap();
        let add = |title: &str, status: TaskStatus, module: Option<&Module>, due: Option<&str>| {
            let lane = lanes.iter().find(|lane| lane.status == status).unwrap();
            let mut task = store.create_task(lane.id.clone(), title.into(), false).unwrap();
            task.module_id = module.map(|module| module.id.clone());
            task.due_date = due.map(str::to_string);
            store.update_task(task).unwrap();
        };
        let some = Some(&launch);
        add("backlog", TaskStatus::Backlog, some, None);
        add("later", TaskStatus::Todo, some, Some("2026-12-27"));
        add("doing", TaskStatus::Doing, some, None);
        add("late", TaskStatus::Todo, some, Some("2026-12-20"));
        add("longest late", TaskStatus::Backlog, some, Some("2026-12-01"));
        add("done", TaskStatus::Done, some, Some("2026-11-01"));
        add("written", TaskStatus::Done, Some(&blog), None);
        let modules = store.modules(project.id.clone()).unwrap();
        let tasks = store.tasks(project.id.clone()).unwrap();
        let all = plans(&modules, &tasks, &lanes, "2026-12-24");
        let titles: Vec<&str> = all[0].open.iter().map(|task| task.title.as_str()).collect();
        assert_eq!(titles, ["longest late", "late", "doing", "later", "backlog"]);
        assert_eq!((all[0].done, all[0].total(), all[0].next_due()), (1, 6, Some("2026-12-01")));
        assert!(!all[0].finished() && all[1].finished());
        // No card for the tasks without a module while there are none open.
        assert_eq!(all.len(), 2);

        add("loose", TaskStatus::Todo, None, None);
        let tasks = store.tasks(project.id.clone()).unwrap();
        let all = plans(&modules, &tasks, &lanes, "2026-12-24");
        assert_eq!((all.len(), all[2].name(), all[2].finished()), (3, "No module", false));
    }
}
