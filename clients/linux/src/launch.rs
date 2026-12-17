//! Linux launcher: discovers `.desktop` entries at runtime and opens apps,
//! folders and URLs. No app names are hardcoded; the same core resolver picks
//! the closest installed entry.

use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};

use freefall_client_core::backend::Launcher;
use freefall_client_core::launch::{AppEntry, AppIndex, EntryKind, LaunchResult};

pub struct XdgLauncher {
    index: AppIndex,
    built: bool,
}

impl XdgLauncher {
    pub fn new() -> Self {
        XdgLauncher {
            index: AppIndex::new(),
            built: false,
        }
    }

    fn ensure(&mut self) {
        if self.built {
            return;
        }
        self.index = AppIndex::new();
        for dir in desktop_dirs() {
            scan_dir(&mut self.index, &dir);
        }
        self.built = true;
    }

    fn launch_entry(&self, entry: &AppEntry) -> Result<LaunchResult, String> {
        if entry.kind == EntryKind::Desktop {
            launch_desktop(&entry.target)?;
        } else {
            spawn_detached(&entry.target, &[])?;
        }
        Ok(LaunchResult {
            via: "xdg-launch",
            resolved: entry.name.clone(),
        })
    }
}

impl Default for XdgLauncher {
    fn default() -> Self {
        Self::new()
    }
}

impl Launcher for XdgLauncher {
    fn open(&mut self, target: &str) -> Result<LaunchResult, String> {
        let raw = target.trim().trim_matches(|c| c == '"' || c == '\'').trim();
        if raw.is_empty() {
            return Err(not_found(raw));
        }
        let expanded = expand_home(raw);
        let is_url = {
            let lower = raw.to_ascii_lowercase();
            lower.starts_with("http://") || lower.starts_with("https://") || lower.starts_with("mailto:")
        };
        if is_url {
            spawn_detached("xdg-open", &[raw.to_string()])?;
            return Ok(LaunchResult {
                via: "xdg-open",
                resolved: raw.to_string(),
            });
        }
        if Path::new(&expanded).exists() {
            spawn_detached("xdg-open", &[expanded.clone()])?;
            return Ok(LaunchResult {
                via: "xdg-open",
                resolved: expanded,
            });
        }

        self.ensure();
        if let Some(entry) = self.index.resolve(raw).cloned() {
            return self.launch_entry(&entry);
        }
        Err(not_found(raw))
    }
}

fn not_found(raw: &str) -> String {
    format!("open_not_found: no app, file, folder or address named \"{raw}\"")
}

fn expand_home(raw: &str) -> String {
    if raw == "~" || raw.starts_with("~/") {
        if let Some(home) = std::env::var_os("HOME") {
            let mut path = PathBuf::from(home);
            let rest = raw[1..].trim_start_matches('/');
            if !rest.is_empty() {
                path.push(rest);
            }
            return path.to_string_lossy().to_string();
        }
    }
    raw.to_string()
}

fn desktop_dirs() -> Vec<PathBuf> {
    let mut dirs = Vec::new();
    let mut push = |path: PathBuf| {
        if !dirs.contains(&path) {
            dirs.push(path);
        }
    };
    if let Some(home) = std::env::var_os("XDG_DATA_HOME").map(PathBuf::from).or_else(|| {
        std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".local").join("share"))
    }) {
        push(home.join("applications"));
    }
    let data_dirs = std::env::var("XDG_DATA_DIRS").unwrap_or_else(|_| "/usr/local/share:/usr/share".into());
    for dir in data_dirs.split(':').filter(|d| !d.trim().is_empty()) {
        push(Path::new(dir).join("applications"));
    }
    // Flatpak exports installed system-wide or per user.
    if let Some(home) = std::env::var_os("HOME") {
        push(
            PathBuf::from(home)
                .join(".local/share/flatpak/exports/share/applications"),
        );
    }
    push(PathBuf::from("/var/lib/flatpak/exports/share/applications"));
    dirs
}

fn scan_dir(index: &mut AppIndex, dir: &Path) {
    let Ok(entries) = std::fs::read_dir(dir) else {
        return;
    };
    let mut paths: Vec<PathBuf> = entries.filter_map(|e| e.ok().map(|e| e.path())).collect();
    paths.sort();
    for path in paths {
        if path.extension().and_then(|e| e.to_str()) != Some("desktop") {
            continue;
        }
        let Some((name, exec)) = parse_desktop(&path) else {
            continue;
        };
        let mut entry = AppEntry::new(name, exec.clone(), EntryKind::Desktop);
        let tokens = split_exec(&exec);
        if let Some(program) = tokens.first() {
            if let Some(stem) = Path::new(program).file_name().and_then(|n| n.to_str()) {
                if !stem.is_empty() {
                    entry = entry.with_alias(stem.to_string());
                }
            }
        }
        index.add(entry);
    }
}

fn parse_desktop(path: &Path) -> Option<(String, String)> {
    let text = std::fs::read_to_string(path).ok()?;
    let mut section = String::new();
    let mut name = None;
    let mut exec = None;
    let mut no_display = false;
    let mut hidden = false;
    let mut entry_type = None;
    for line in text.lines() {
        let line = line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        if line.starts_with('[') && line.ends_with(']') {
            section = line[1..line.len() - 1].to_string();
            continue;
        }
        if section != "Desktop Entry" {
            continue;
        }
        let Some((key, value)) = line.split_once('=') else {
            continue;
        };
        let value = value.trim();
        match key.trim() {
            "Name" if name.is_none() => name = Some(value.to_string()),
            "Exec" => exec = Some(value.to_string()),
            "NoDisplay" => no_display = value.eq_ignore_ascii_case("true"),
            "Hidden" => hidden = value.eq_ignore_ascii_case("true"),
            "Type" => entry_type = Some(value.to_string()),
            _ => {}
        }
    }
    if no_display || hidden {
        return None;
    }
    if let Some(kind) = entry_type {
        if !kind.eq_ignore_ascii_case("Application") {
            return None;
        }
    }
    let name = name.filter(|n| !n.trim().is_empty())?;
    let exec = exec.filter(|e| !e.trim().is_empty())?;
    Some((name, exec))
}

fn launch_desktop(exec: &str) -> Result<(), String> {
    let args = split_exec(exec);
    let Some((program, rest)) = args.split_first() else {
        return Err("open_failed: desktop entry has no command".into());
    };
    spawn_detached(program, rest)
}

fn split_exec(exec: &str) -> Vec<String> {
    let mut args = Vec::new();
    let mut current = String::new();
    let mut quote: Option<char> = None;
    let mut chars = exec.chars();
    while let Some(ch) = chars.next() {
        match quote {
            Some(q) => {
                if ch == q {
                    quote = None;
                } else if ch == '\\' && q == '"' {
                    if let Some(next) = chars.next() {
                        current.push(next);
                    }
                } else {
                    current.push(ch);
                }
            }
            None => {
                if ch == '\'' || ch == '"' {
                    quote = Some(ch);
                } else if ch.is_whitespace() {
                    if !current.is_empty() {
                        args.push(std::mem::take(&mut current));
                    }
                } else {
                    current.push(ch);
                }
            }
        }
    }
    if !current.is_empty() {
        args.push(current);
    }
    args.into_iter()
        .map(|arg| strip_field_codes(&arg))
        .filter(|arg| !arg.is_empty())
        .collect()
}

fn strip_field_codes(arg: &str) -> String {
    let mut out = arg.to_string();
    for code in [
        "%f", "%F", "%u", "%U", "%i", "%c", "%k", "%d", "%D", "%n", "%N", "%v", "%m",
    ] {
        out = out.replace(code, "");
    }
    out
}

fn spawn_detached(program: &str, args: &[String]) -> Result<(), String> {
    Command::new(program)
        .args(args)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .map(|_| ())
        .map_err(|e| format!("open_failed: {program}: {e}"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_desktop_entries_and_field_codes() {
        assert_eq!(
            split_exec(r#""/opt/My App/run" --flag %U"#),
            vec!["/opt/My App/run".to_string(), "--flag".to_string()]
        );
        assert_eq!(
            split_exec("code --new-window %F"),
            vec!["code".to_string(), "--new-window".to_string()]
        );
    }
}
