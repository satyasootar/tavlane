//! A task's History in plain words, the same as the Windows app's (`TaskHistory` in `TaskLinks.cs`).

use tavlane_core::{TaskChange, TaskItem};

use crate::{A, toasts, ui};

/// `8 minutes ago`, `yesterday`, `last week`: how long before `now` something was, both in milliseconds.
fn ago_from(now: i64, millis: i64) -> String {
    let seconds = (now - millis) / 1000;
    let days = seconds / 86400;
    let some = |count: i64, noun: &str| format!("{} ago", counted(count, noun));
    let last = |count: i64, noun: &str| if count == 1 { format!("last {noun}") } else { some(count, noun) };
    match seconds {
        _ if seconds < 60 => "just now".into(),
        _ if seconds < 3600 => some(seconds / 60, "minute"),
        _ if days == 0 => some(seconds / 3600, "hour"),
        _ if days == 1 => "yesterday".into(),
        _ if days < 7 => some(days, "day"),
        _ if days < 30 => last(days / 7, "week"),
        _ if days < 365 => last(days / 30, "month"),
        _ => last(days / 365, "year"),
    }
}

pub fn counted(count: i64, noun: &str) -> String {
    format!("{count} {noun}{}", if count == 1 { "" } else { "s" })
}

pub fn now() -> i64 {
    gtk4::glib::real_time() / 1000
}

pub fn ago(millis: i64) -> String {
    ago_from(now(), millis)
}

/// `12m`, `3h`, `2d`: the same where there is little room.
pub fn short(millis: i64) -> String {
    match (now() - millis) / 60_000 {
        ..1 => "now".into(),
        minutes @ ..60 => format!("{minutes}m"),
        minutes @ ..1440 => format!("{}h", minutes / 60),
        minutes => format!("{}d", minutes / 1440),
    }
}

fn holds(value: &str) -> bool {
    value.ends_with("Working") || value.ends_with("Blocked")
}

/// The move a claim made, which is told with the claim and not on a line of its own.
fn claim<'a>(change: &TaskChange, all: &'a [TaskChange]) -> Option<&'a TaskChange> {
    let took = change.field == "agent" && change.new_value.ends_with("Working");
    all.iter()
        .filter(|_| took)
        .find(|other| other.field == "status" && other.actor == change.actor && (other.at - change.at).abs() < 1000)
}

/// The entries that get a line, each with the lane its claim moved the task to.
pub fn entries(all: &[TaskChange]) -> Vec<(&TaskChange, Option<&str>)> {
    let told: Vec<i64> = all.iter().filter_map(|change| claim(change, all)).map(|change| change.seq).collect();
    let shown = |change: &&TaskChange| {
        change.field != "commit date"
            && !told.contains(&change.seq)
            // An agent entry in which nobody held it before or after only forgets who held it last.
            && (change.field != "agent" || holds(&change.old_value) || holds(&change.new_value))
    };
    all.iter().filter(shown).map(|change| (change, claim(change, all).map(|to| to.new_value.as_str()))).collect()
}

/// The entry that brought the task where it is. One the user made and took back within a minute (Approve
/// or Send back, then Undo) doesn't count.
pub fn finished(all: &[TaskChange]) -> Option<&TaskChange> {
    let moves: Vec<&TaskChange> = all.iter().filter(|c| c.field == "status" || c.field == "created").collect();
    let mut at = 0;
    while let [last, before, ..] = &moves[at.min(moves.len())..]
        && moves.len() > at + 2
        && last.actor.is_empty()
        && before.actor.is_empty()
        && last.new_value == before.old_value
        && last.at - before.at < 60_000
    {
        at += 2;
    }
    moves.get(at).copied()
}

/// When the agent that holds the task took it.
pub fn since(all: &[TaskChange], agent: &str) -> Option<i64> {
    let own = format!("{agent} ");
    all.iter()
        .find(|c| c.field == "agent" && c.new_value.starts_with(&own) && !c.old_value.starts_with(&own))
        .map(|c| c.at)
}

pub fn who(change: &TaskChange) -> &str {
    let actor = change.actor.trim();
    if actor.is_empty() { "You" } else { actor }
}

/// An entry after the name of who made it.
pub fn says(change: &TaskChange) -> String {
    let value = change.new_value.as_str();
    let day = |day: &str| {
        let text = ui::due_text(day);
        if matches!(text.as_str(), "Today" | "Tomorrow" | "Yesterday") { text.to_lowercase() } else { text }
    };
    let either = |none: &str, some: String| if value.is_empty() { none.to_string() } else { some };
    match change.field.as_str() {
        "created" => either("made this task", format!("made this task in {value}")),
        "archived" => "archived it".into(),
        "restored" => "brought it back from the archive".into(),
        "status" => format!("moved it to {value}"),
        "title" => "renamed it".into(),
        "notes" => "changed the description".into(),
        "how to test" => "changed how to test".into(),
        "due date" => either("removed the due date", format!("set it due {}", day(value))),
        "start date" => either("removed the start date", format!("set it to start {}", day(value))),
        "labels" => "changed the labels".into(),
        "agent" if value.is_empty() => "handed it back".into(),
        "agent" if value.ends_with("Working") => "took this".into(),
        "agent" if value.ends_with("Blocked") => "is stuck and needs you".into(),
        // The app never holds a task, so there it is the user who ends an agent's hold.
        "agent" if change.actor.trim().is_empty() => "took it back".into(),
        "agent" => "stopped working on it".into(),
        "attachment" => either("removed a picture", "attached a picture".into()),
        "links" | "outside link" => either("removed a link", "linked it".into()),
        "commit ID" | "commit date" => either("unlinked the commit", "linked a commit".into()),
        field @ ("type" | "priority" | "module" | "cycle") => {
            either(&format!("removed the {field}"), format!("set the {field} to {value}"))
        }
        field => format!("changed the {field}"),
    }
}

/// Sets an entry's field back to what it was before the entry, or `None` when there is nothing to set back.
pub fn restore(app: &A, task: &TaskItem, change: &TaskChange, all: &[TaskChange]) -> Option<impl Fn() + 'static> {
    let own: Vec<&TaskChange> = all.iter().filter(|c| c.field == change.field).collect();
    let newest = own.iter().max_by_key(|c| c.seq)?;
    let now = match change.field.as_str() {
        "title" => Some(&task.title),
        "notes" => Some(&task.notes),
        "how to test" => Some(&task.how_to_test),
        "status" | "type" | "priority" | "due date" | "start date" | "module" | "labels" => None,
        _ => return None,
    };
    let before = match now {
        Some(now) if *now == change.old_value || change.field == "title" && change.old_value.is_empty() => {
            return None;
        }
        Some(_) => 0,
        None => {
            let before = own.iter().filter(|c| c.seq < change.seq).max_by_key(|c| c.seq)?;
            if before.new_value == newest.new_value {
                return None;
            }
            before.seq
        }
    };
    let (a, id, field, old, last) =
        (app.clone(), task.id.clone(), change.field.clone(), change.old_value.clone(), newest.seq);
    Some(move || {
        if before > 0 {
            if a.act(a.store.restore_change(format!("t{before}"))).is_none() {
                return;
            }
        } else {
            a.edit_task(&id, |task| match field.as_str() {
                "title" => task.title = old.clone(),
                "notes" => task.notes = old.clone(),
                _ => task.how_to_test = old.clone(),
            });
        }
        let name = if field == "notes" { "description" } else { &field };
        let says = format!("The older {name} {} back", if field == "labels" { "are" } else { "is" });
        let b = a.clone();
        toasts::show(
            &a,
            &says,
            Some(Box::new(move || {
                b.act(b.store.restore_change(format!("t{last}")));
            })),
        );
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn change(seq: i64, at: i64, field: &str, old: &str, new: &str, actor: &str) -> TaskChange {
        TaskChange {
            task_id: "t".into(),
            at,
            field: field.into(),
            old_value: old.into(),
            new_value: new.into(),
            actor: actor.into(),
            outcome: String::new(),
            seq,
        }
    }

    #[test]
    fn times_are_said_in_words() {
        let of = |seconds: i64| ago_from(seconds * 1000, 0);
        assert_eq!([of(5), of(60), of(480)], ["just now", "1 minute ago", "8 minutes ago"]);
        assert_eq!([of(7200), of(90_000), of(3 * 86400)], ["2 hours ago", "yesterday", "3 days ago"]);
        assert_eq!([of(8 * 86400), of(70 * 86400)], ["last week", "2 months ago"]);
    }

    #[test]
    fn a_claim_and_its_move_are_one_line() {
        let all = [
            change(3, 5000, "notes", "", "x", "claude"),
            change(2, 1010, "agent", "", "claude · Working", "claude"),
            change(1, 1000, "status", "To Do", "In Progress", "claude"),
        ];
        let lines: Vec<_> = entries(&all).into_iter().map(|(c, to)| (says(c), to)).collect();
        assert_eq!(lines, [("changed the description".into(), None), ("took this".into(), Some("In Progress"))]);
        assert_eq!(since(&all, "claude"), Some(1010));
    }

    #[test]
    fn an_answer_that_was_undone_is_not_who_finished() {
        let all = [
            change(3, 3000, "status", "Done", "Review", ""),
            change(2, 2000, "status", "Review", "Done", ""),
            change(1, 1000, "status", "In Progress", "Review", "claude"),
        ];
        assert_eq!(finished(&all).map(who), Some("claude"));
        assert_eq!(finished(&all[2..]).map(who), Some("claude"));
    }
}
