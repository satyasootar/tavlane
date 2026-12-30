//! The colors of code in a description, a line at a time: keywords, types, strings, numbers, comments,
//! keys, and tags. The languages and what is colored are the Windows app's (`SyntaxHighlighter` in
//! `Markdown.cs`): change them together.

/// First character, one past the last, and the tag of its color.
pub type Run = (usize, usize, &'static str);

struct Language {
    words: &'static str,
    comments: &'static [&'static str],
    /// A word before a colon is a key.
    keys: bool,
    tags: bool,
    any_case: bool,
}

const fn code(words: &'static str, comments: &'static [&'static str]) -> Language {
    Language { words, comments, keys: false, tags: false, any_case: false }
}

fn language(name: &str) -> Language {
    const SLASHES: &[&str] = &["//"];
    const HASH: &[&str] = &["#"];
    match name {
        "swift" => code(
            "let var func if else guard return struct class enum protocol extension import for in while repeat switch case default break continue true false nil self Self init deinit throw throws rethrows try catch async await static private public internal fileprivate open some any where as is inout mutating final override lazy weak defer do",
            SLASHES,
        ),
        "js" | "javascript" | "ts" | "typescript" | "jsx" | "tsx" => code(
            "const let var function return if else for of in while do switch case default break continue new class extends import from export as async await try catch finally throw true false null undefined this typeof instanceof interface type enum implements readonly public private protected static yield delete void",
            SLASHES,
        ),
        "python" | "py" => code(
            "def class return if elif else for while in import from as with try except finally raise True False None and or not is lambda yield pass break continue async await global nonlocal assert del self",
            HASH,
        ),
        "go" | "golang" => code(
            "func package import var const type struct interface map chan go defer return if else for range switch case default break continue fallthrough select nil true false",
            SLASHES,
        ),
        "rust" | "rs" => code(
            "fn let mut pub struct enum impl trait use mod match if else for while loop return true false self Self as ref where async await crate super const static move dyn unsafe type in break continue",
            SLASHES,
        ),
        "java" | "kotlin" | "kt" | "scala" | "cs" | "csharp" => code(
            "public private protected class interface extends implements static final abstract void int long double float boolean char byte short new return if else for while do switch case default break continue try catch finally throw throws import package true false null this super fun val var object when is in out data sealed override open companion suspend",
            SLASHES,
        ),
        "c" | "cpp" | "c++" | "h" | "objc" => code(
            "int long short char float double void unsigned signed const static struct union enum typedef return if else for while do switch case default break continue sizeof include define class public private protected virtual template typename namespace using new delete true false nullptr auto",
            SLASHES,
        ),
        "ruby" | "rb" => code(
            "def end class module if elsif else unless do while until for in return require require_relative true false nil self yield begin rescue ensure then case when attr_accessor",
            HASH,
        ),
        "sh" | "bash" | "zsh" | "shell" | "console" | "powershell" | "ps1" => code(
            "if then else elif fi for do done while until case esac function return export local in echo cd exit source set unset readonly",
            HASH,
        ),
        "sql" => Language {
            any_case: true,
            ..code(
                "select from where insert into update set delete create table alter drop join left right inner outer full on as and or not null is in order by group having limit offset values primary key foreign references distinct union all case when then else end count sum avg min max",
                &["--"],
            )
        },
        "yaml" | "yml" => Language { keys: true, ..code("true false null yes no on off", HASH) },
        "json" => Language { keys: true, ..code("true false null", &[]) },
        "css" | "scss" => Language { keys: true, ..code("", &[]) },
        "html" | "xml" | "svg" | "vue" | "xaml" => Language { tags: true, ..code("", &[]) },
        _ => code("", &["//", "#"]),
    }
}

/// The colored runs of a line, from left to right.
pub fn colors(line: &[char], name: &str) -> Vec<Run> {
    let of = language(name);
    let is_word = |c: char| c.is_ascii_alphanumeric() || c == '_';
    let starts = |at: usize, text: &str| text.chars().enumerate().all(|(i, c)| line.get(at + i) == Some(&c));
    let colon = |from: usize| line[from..].iter().find(|c| **c != ' ') == Some(&':');
    let mut runs = Vec::new();
    let mut at = 0;
    while at < line.len() {
        let c = line[at];
        if of.comments.iter().any(|mark| starts(at, mark)) || of.tags && starts(at, "<!--") {
            runs.push((at, line.len(), "dim"));
            break;
        }
        let end = if matches!(c, '"' | '\'' | '`') {
            let mut end = at + 1;
            while end < line.len() && line[end] != c {
                end += if line[end] == '\\' && c != '`' { 2 } else { 1 };
            }
            // An apostrophe that never closes is only that.
            if end >= line.len() {
                at += 1;
                continue;
            }
            runs.push((at, end + 1, if of.keys && colon(end + 1) { "c-type" } else { "c-string" }));
            end + 1
        } else if of.tags && c == '<' {
            let slash = usize::from(line.get(at + 1) == Some(&'/'));
            let name = line[at + 1 + slash..].iter().take_while(|c| is_word(**c) || matches!(c, ':' | '-')).count();
            runs.push((at, at + 1 + slash + name, "c-tag"));
            at + 1 + slash + name
        } else if c.is_ascii_digit() {
            let end = at + line[at..].iter().take_while(|c| c.is_ascii_digit() || **c == '.').count();
            runs.push((at, end, "c-number"));
            end
        } else if is_word(c) {
            let part = |c: &&char| is_word(**c) || (of.keys || of.tags) && matches!(c, '-' | '.');
            let end = at + line[at..].iter().take_while(part).count();
            let word: String = line[at..end].iter().collect();
            let known = |word: &str| of.words.split(' ').any(|own| own == word);
            let tag = match () {
                _ if of.keys && colon(end) => Some("c-type"),
                _ if of.tags && line.get(end) == Some(&'=') => Some("c-name"),
                _ if known(&word) || of.any_case && known(&word.to_lowercase()) => Some("c-word"),
                _ if c.is_ascii_uppercase() && !of.any_case && !of.tags => Some("c-type"),
                _ => None,
            };
            runs.extend(tag.map(|tag| (at, end, tag)));
            end
        } else {
            at + 1
        };
        at = end;
    }
    runs
}

#[cfg(test)]
mod tests {
    use super::*;

    fn of(line: &str, name: &str) -> Vec<(String, &'static str)> {
        let chars: Vec<char> = line.chars().collect();
        colors(&chars, name).into_iter().map(|(a, b, tag)| (chars[a..b].iter().collect(), tag)).collect()
    }

    #[test]
    fn code_is_colored_by_language() {
        let is = |runs: &[(&str, &'static str)]| runs.iter().map(|(t, c)| (t.to_string(), *c)).collect::<Vec<_>>();
        assert_eq!(
            of("let x = Some(\"a // b\"); // 3", "rust"),
            is(&[("let", "c-word"), ("Some", "c-type"), ("\"a // b\"", "c-string"), ("// 3", "dim")])
        );
        assert_eq!(of("SELECT 42 -- all", "sql"), is(&[("SELECT", "c-word"), ("42", "c-number"), ("-- all", "dim")]));
        assert_eq!(of("\"name\": true", "json"), is(&[("\"name\"", "c-type"), ("true", "c-word")]));
        assert_eq!(of("<a href=\"x\">", "html"), is(&[("<a", "c-tag"), ("href", "c-name"), ("\"x\"", "c-string")]));
        assert_eq!(of("it's plain", ""), []);
    }
}
