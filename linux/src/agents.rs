//! What the app knows of the tools agents run in: the set-up each needs, whether it has it, and where the
//! `tavlane` command is. The set-ups are those of the Windows app's `McpCommand` and `AgentSetUp`.

use std::os::unix::fs::PermissionsExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{Duration, Instant};

use gtk4::glib;
use serde_json::Value;

use crate::history::counted;

pub struct Tool {
    pub id: &'static str,
    pub name: &'static str,
    pub letter: &'static str,
    pub help: &'static str,
    set_up: fn(&str) -> String,
    /// Its settings file: a variable that says which folder, that folder in the home folder, and the file.
    file: (&'static str, &'static str, &'static str),
}

const ONCE: &str = "Run it once in a terminal.";

pub const TOOLS: [Tool; 11] = [
    Tool {
        id: "claude",
        name: "Claude Code",
        letter: "C",
        help: ONCE,
        set_up: |command| format!("claude mcp add tavlane -- \"{command}\" mcp"),
        file: ("CLAUDE_CONFIG_DIR", "", ".claude.json"),
    },
    Tool {
        id: "codex",
        name: "Codex",
        letter: "O",
        help: ONCE,
        set_up: |command| format!("codex mcp add tavlane -- \"{command}\" mcp"),
        file: ("CODEX_HOME", ".codex", "config.toml"),
    },
    Tool {
        id: "gemini",
        name: "Gemini CLI",
        letter: "G",
        help: ONCE,
        set_up: |command| format!("gemini mcp add tavlane \"{command}\" mcp"),
        file: ("", ".gemini", "settings.json"),
    },
    Tool {
        id: "antigravity",
        name: "Antigravity",
        letter: "A",
        help: "Paste it into .gemini/config/mcp_config.json in your home folder.",
        set_up: servers,
        file: ("", ".gemini/config", "mcp_config.json"),
    },
    Tool {
        id: "cursor",
        name: "Cursor and others",
        letter: "C",
        help: "Paste it into the tool's mcp.json.",
        set_up: servers,
        file: ("", ".cursor", "mcp.json"),
    },
    Tool {
        id: "vscode",
        name: "VS Code",
        letter: "V",
        help: "Run MCP: Open User Configuration in VS Code and paste it there.",
        set_up: |command| {
            let command = Value::from(command);
            format!(
                "{{\n  \"servers\": {{\n    \"tavlane\": {{\n      \"type\": \"stdio\",\n      \"command\": {command},\n      \"args\": [\"mcp\"]\n    }}\n  }}\n}}"
            )
        },
        file: ("XDG_CONFIG_HOME", ".config", "Code/User/mcp.json"),
    },
    Tool {
        id: "copilot",
        name: "Copilot CLI",
        letter: "G",
        help: ONCE,
        set_up: |command| format!("copilot mcp add tavlane -- \"{command}\" mcp"),
        file: ("", ".copilot", "mcp-config.json"),
    },
    Tool {
        id: "windsurf",
        name: "Windsurf",
        letter: "W",
        help: "Paste it into .codeium/windsurf/mcp_config.json in your home folder.",
        set_up: servers,
        file: ("", ".codeium/windsurf", "mcp_config.json"),
    },
    Tool {
        id: "opencode",
        name: "OpenCode",
        letter: "O",
        help: "Paste it into opencode.json or opencode.jsonc in .config/opencode in your home folder.",
        set_up: |command| {
            let command = Value::from(command);
            format!(
                "{{\n  \"$schema\": \"https://opencode.ai/config.json\",\n  \"mcp\": {{\n    \"tavlane\": {{\n      \"type\": \"local\",\n      \"command\": [{command}, \"mcp\"]\n    }}\n  }}\n}}"
            )
        },
        file: ("XDG_CONFIG_HOME", ".config", "opencode/opencode.json"),
    },
    Tool {
        id: "kiro",
        name: "Kiro",
        letter: "K",
        help: "Paste it into .kiro/settings/mcp.json in your home folder.",
        set_up: servers,
        file: ("", ".kiro/settings", "mcp.json"),
    },
    Tool {
        id: "qwen",
        name: "Qwen Code",
        letter: "Q",
        help: ONCE,
        set_up: |command| format!("qwen mcp add --scope user tavlane \"{command}\" mcp"),
        file: ("", ".qwen", "settings.json"),
    },
];

/// What Cursor, Windsurf, and others read from their mcp.json.
fn servers(command: &str) -> String {
    let command = Value::from(command);
    format!(
        "{{\n  \"mcpServers\": {{\n    \"tavlane\": {{\n      \"command\": {command},\n      \"args\": [\"mcp\"]\n    }}\n  }}\n}}"
    )
}

impl Tool {
    pub fn set_up(&self) -> String {
        (self.set_up)(&command().to_string_lossy())
    }

    /// Whether the tool has the tavlane server. It only looks for the name in the tool's own settings file;
    /// nothing else of the file is kept.
    pub fn is_set_up(&self) -> bool {
        self.has(&glib::home_dir(), |name| std::env::var(name).ok())
    }

    fn has(&self, home: &Path, env: impl Fn(&str) -> Option<String>) -> bool {
        let (variable, usual, file) = self.file;
        let folder = env(variable).filter(|set| !variable.is_empty() && !set.is_empty());
        let mut file = folder.map_or(home.join(usual), PathBuf::from).join(file);
        // OpenCode reads either name; the one with comments wins where both are.
        let commented = file.with_extension("jsonc");
        if self.id == "opencode" && commented.exists() {
            file = commented;
        }
        let Ok(text) = std::fs::read_to_string(file) else { return false };
        if self.id == "codex" {
            return text.lines().any(|line| line.trim_start().starts_with("[mcp_servers.") && named(line));
        }
        // One with comments in it is no plain JSON: then its name anywhere has to do.
        serde_json::from_str(&text).map_or_else(|_| named(&text), |json| holds(&json))
    }
}

fn named(text: &str) -> bool {
    text.to_lowercase().contains("tavlane")
}

/// Claude Code keeps servers for everything at the top, and for one folder under that folder.
fn holds(at: &Value) -> bool {
    at.as_object().is_some_and(|all| {
        all.iter().any(|(key, value)| match (key.as_str(), value.as_object()) {
            ("mcpServers" | "servers" | "mcp", Some(servers)) => {
                servers.iter().any(|(name, server)| named(name) || named(&server.to_string()))
            }
            _ => holds(value),
        })
    })
}

// ---- the command ----

/// Where the user's own programs are.
fn folder() -> PathBuf {
    let set = std::env::var_os("XDG_BIN_HOME").filter(|set| !set.is_empty()).map(PathBuf::from);
    set.unwrap_or_else(|| glib::home_dir().join(".local/bin"))
}

fn on_path(folder: &Path) -> bool {
    std::env::var_os("PATH").is_some_and(|all| std::env::split_paths(&all).any(|one| one == folder))
}

fn runs(file: &Path) -> bool {
    std::fs::metadata(file).is_ok_and(|about| about.is_file() && about.permissions().mode() & 0o111 != 0)
}

/// This program's own file.
fn own() -> PathBuf {
    std::env::current_exe().unwrap_or_else(|_| "tavlane".into())
}

/// The `tavlane` a terminal finds, or the one in the user's folder of programs; and whether a terminal
/// finds it.
pub fn installed() -> Option<(PathBuf, bool)> {
    let path = std::env::var_os("PATH").unwrap_or_default();
    let found = std::env::split_paths(&path).map(|folder| folder.join("tavlane")).find(|file| runs(file));
    found.map(|file| (file, true)).or_else(|| Some((folder().join("tavlane"), false)).filter(|(file, _)| runs(file)))
}

/// How a set-up names the command: by its whole path, which works from anywhere.
pub fn command() -> PathBuf {
    installed().map_or_else(own, |(file, _)| file)
}

/// Puts a link to this program where terminals find it. Says what else is needed, if anything.
pub fn install() -> Result<Option<String>, String> {
    let (folder, own) = (folder(), own());
    let link = folder.join("tavlane");
    let failed = |error: std::io::Error| format!("{}: {error}", link.display());
    if std::fs::symlink_metadata(&link).is_ok_and(|about| about.is_symlink()) {
        std::fs::remove_file(&link).map_err(failed)?;
    }
    std::fs::create_dir_all(&folder).map_err(failed)?;
    if link != own {
        std::os::unix::fs::symlink(&own, &link).map_err(failed)?;
    }
    let needs = format!("Add {} to your PATH so that terminals find it.", folder.display());
    Ok((!on_path(&folder)).then_some(needs))
}

/// The link `install` makes, when that is what is there: a program that was copied there is left alone.
pub fn link() -> Option<PathBuf> {
    let link = folder().join("tavlane");
    std::fs::symlink_metadata(&link).is_ok_and(|about| about.is_symlink()).then_some(link)
}

/// `tavlane projects` on this app's data: how many it answers with, or what went wrong.
pub fn test(store: &str) -> Result<String, String> {
    let failed = |error: &dyn std::fmt::Display| format!("tavlane projects did not run. {error}");
    let mut child = Command::new(command())
        .arg("projects")
        .env("TAVLANE_STORE", store)
        .stdout(std::process::Stdio::piped())
        .stderr(std::process::Stdio::piped())
        .spawn()
        .map_err(|error| failed(&error))?;
    let kill = child.id();
    let (done, waits) = std::sync::mpsc::channel::<()>();
    // Read whole on this thread, so a long answer never fills the pipe; the other one ends a hung one.
    let clock = std::thread::spawn(move || {
        if waits.recv_timeout(Duration::from_secs(10)) == Err(std::sync::mpsc::RecvTimeoutError::Timeout) {
            let _ = Command::new("kill").arg(kill.to_string()).status();
        }
    });
    let begun = Instant::now();
    let mut output = Vec::new();
    let mut errors = String::new();
    use std::io::Read;
    child.stdout.take().map(|mut out| out.read_to_end(&mut output));
    child.stderr.take().map(|mut out| out.read_to_string(&mut errors));
    let status = child.wait();
    drop(done);
    let _ = clock.join();
    if begun.elapsed() >= Duration::from_secs(10) {
        return Err("tavlane projects gave no answer in 10 seconds.".into());
    }
    if !status.is_ok_and(|status| status.success()) {
        return Err(errors.trim().to_string());
    }
    let answer: Value = serde_json::from_slice(&output).map_err(|error| failed(&error))?;
    Ok(counted(answer.as_array().map_or(0, Vec::len) as i64, "project"))
}

/// The agents' guide, with the command as this copy of the app has it: `tavlane` alone works only once a
/// terminal finds it.
pub fn guide() -> String {
    let guide = tavlane_core::agent::guide();
    if installed().is_some_and(|(_, found)| found) {
        return guide.into();
    }
    let command = command().display().to_string();
    let first = format!(
        "On this computer the `tavlane` command is `{command}`. Use that path where `tavlane` alone isn't found.\n\n"
    );
    first + &guide.replace("claude mcp add tavlane -- tavlane mcp", &TOOLS[0].set_up())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_tool_is_set_up_when_its_own_file_names_the_server() {
        let home = std::env::temp_dir().join(format!("tavlane-agents-test-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&home);
        let tool = |id: &str| TOOLS.iter().find(|tool| tool.id == id).unwrap();
        let write = |file: &str, text: &str| {
            let file = home.join(file);
            std::fs::create_dir_all(file.parent().unwrap()).unwrap();
            std::fs::write(file, text).unwrap();
        };
        let none = |_: &str| None;
        assert!(!tool("claude").has(&home, none));
        // A project folder of that name is no server.
        write(".claude.json", r#"{"projects": {"/code/tavlane": {"mcpServers": {}}}}"#);
        assert!(!tool("claude").has(&home, none));
        write(".claude.json", r#"{"projects": {"/code/web": {"mcpServers": {"tavlane": {"command": "x"}}}}}"#);
        assert!(tool("claude").has(&home, none));
        write(".codex/config.toml", "# tavlane\n[mcp_servers.other]\n");
        assert!(!tool("codex").has(&home, none));
        write(".codex/config.toml", "[mcp_servers.tavlane]\ncommand = \"x\"\n");
        assert!(tool("codex").has(&home, none));
        write(".config/opencode/opencode.json", "{ // mine\n \"mcp\": { \"tavlane\": {} } }");
        assert!(tool("opencode").has(&home, none));
        for (id, file) in [("antigravity", ".gemini/config/mcp_config.json"), ("kiro", ".kiro/settings/mcp.json")] {
            assert!(!tool(id).has(&home, none));
            for other in ["", r#"{"mcpServers": {"github": {}}}"#] {
                write(file, other);
                assert!(!tool(id).has(&home, none));
            }
            write(file, &servers("/my apps/tavlane"));
            assert!(tool(id).has(&home, none));
        }
        write(".config/opencode/opencode.jsonc", r#"{"mcp": {"other": {}}}"#);
        assert!(!tool("opencode").has(&home, none));
        write(".config/opencode/opencode.jsonc", "{ // mine\n \"mcp\": { \"servers\": { \"tavlane\": {} } } }");
        assert!(tool("opencode").has(&home, none));
        let elsewhere = home.join("other").to_string_lossy().into_owned();
        assert!(!tool("codex").has(&home, |name| (name == "CODEX_HOME").then(|| elsewhere.clone())));
        let _ = std::fs::remove_dir_all(&home);
    }

    #[test]
    fn every_set_up_names_the_command_and_what_is_json_parses() {
        for tool in &TOOLS {
            let text = (tool.set_up)("/home/ada/my \"apps\"/tavlane");
            assert!(text.contains("tavlane") && text.contains("mcp"), "{}", tool.id);
            if text.starts_with('{') {
                let json: Value = serde_json::from_str(&text).unwrap();
                assert!(holds(&json), "{}", tool.id);
            }
        }
    }
}
