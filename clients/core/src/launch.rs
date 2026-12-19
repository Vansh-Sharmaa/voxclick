//! Dynamic name resolution for `open "..."`.
//!
//! The OS backends discover what is installed at runtime and put it in an
//! [`AppIndex`]; this module only normalizes and scores names, so there is no
//! table of known apps anywhere. Matching handles:
//!
//! - exact names and aliases (shortcut name, executable name, display name),
//! - word-prefix and substring matches ("calc" -> Calculator),
//! - token matches ("code" -> Visual Studio Code),
//! - initials of consecutive words ("vs code" -> Visual Studio Code),
//! - small typos ("notpad" -> Notepad).
//!
//! Ties prefer a more exact match, then fewer extra words, then the shorter
//! name, then the earlier entry (the OS backend adds preferred sources first).

use std::cmp::Ordering;
use std::collections::HashSet;

/// What one successful `open` did.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LaunchResult {
    /// `observed.via`, e.g. `windows-shell`, `windows-uwp`, `xdg-open`.
    pub via: &'static str,
    /// The app, file, folder or address that was actually opened.
    pub resolved: String,
}

/// Where an [`AppEntry`] came from. Used only to break exact ties.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EntryKind {
    Shortcut,
    AppPath,
    Executable,
    Desktop,
    Uwp,
}

impl EntryKind {
    fn rank(self) -> u8 {
        match self {
            EntryKind::Shortcut => 0,
            EntryKind::AppPath => 1,
            EntryKind::Executable => 2,
            EntryKind::Desktop => 3,
            EntryKind::Uwp => 4,
        }
    }
}

/// One app discovered on the machine.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AppEntry {
    /// Name shown to the user (shortcut name, display name, executable stem).
    pub name: String,
    /// What the OS backend opens: a shortcut path, executable path, or UWP AUMID.
    pub target: String,
    /// Other names the same app answers to (e.g. `Code.exe`, `code`).
    pub aliases: Vec<String>,
    pub kind: EntryKind,
}

impl AppEntry {
    pub fn new(name: impl Into<String>, target: impl Into<String>, kind: EntryKind) -> Self {
        AppEntry {
            name: name.into(),
            target: target.into(),
            aliases: Vec::new(),
            kind,
        }
    }

    pub fn with_alias(mut self, alias: impl Into<String>) -> Self {
        let alias = alias.into();
        if !alias.trim().is_empty() && !self.aliases.iter().any(|a| a.eq_ignore_ascii_case(&alias)) {
            self.aliases.push(alias);
        }
        self
    }

    pub fn with_aliases<I, S>(mut self, aliases: I) -> Self
    where
        I: IntoIterator<Item = S>,
        S: Into<String>,
    {
        for alias in aliases {
            self = self.with_alias(alias);
        }
        self
    }
}

/// The runtime app index built by a client backend.
#[derive(Debug, Clone, Default)]
pub struct AppIndex {
    entries: Vec<AppEntry>,
    /// Lowercased targets already present, so duplicate sources merge in O(1).
    targets: HashSet<String>,
    /// (kind rank, normalized name) already present, so adding thousands of
    /// PATH executables stays linear.
    names: HashSet<(u8, String)>,
}

impl AppIndex {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn entries(&self) -> &[AppEntry] {
        &self.entries
    }

    pub fn is_empty(&self) -> bool {
        self.entries.is_empty()
    }

    pub fn len(&self) -> usize {
        self.entries.len()
    }

    /// Add an app. Duplicate targets merge aliases; duplicate names of the
    /// same kind keep the first (sources are added in preference order).
    pub fn add(&mut self, entry: AppEntry) {
        let name = entry.name.trim();
        let target = entry.target.trim();
        if name.is_empty() || target.is_empty() {
            return;
        }
        let target_key = target.to_lowercase();
        if self.targets.contains(&target_key) {
            if let Some(existing) = self
                .entries
                .iter_mut()
                .find(|e| e.target.trim().to_lowercase() == target_key)
            {
                for alias in std::iter::once(name.to_string()).chain(entry.aliases) {
                    if !alias.trim().is_empty()
                        && !alias.eq_ignore_ascii_case(&existing.name)
                        && !existing.aliases.iter().any(|a| a.eq_ignore_ascii_case(&alias))
                    {
                        existing.aliases.push(alias);
                    }
                }
            }
            return;
        }
        let normalized = normalize(name);
        if !self.names.insert((entry.kind.rank(), normalized)) {
            return;
        }
        self.targets.insert(target_key);
        self.entries.push(AppEntry {
            name: name.to_string(),
            target: target.to_string(),
            aliases: entry.aliases,
            kind: entry.kind,
        });
    }

    pub fn extend<I: IntoIterator<Item = AppEntry>>(&mut self, entries: I) {
        for entry in entries {
            self.add(entry);
        }
    }

    /// The best app for what the user said, or None.
    pub fn resolve(&self, query: &str) -> Option<&AppEntry> {
        let query = clean_query(query);
        if query.is_empty() {
            return None;
        }
        let tokens: Vec<&str> = query.split_whitespace().collect();
        let compact: String = tokens.concat();
        let mut best: Option<(&AppEntry, i32)> = None;
        for entry in &self.entries {
            let Some(score) = score_entry(entry, &query, &tokens, &compact) else {
                continue;
            };
            let better = match best {
                None => true,
                Some((current, current_score)) => match score.cmp(&current_score) {
                    Ordering::Greater => true,
                    Ordering::Less => false,
                    Ordering::Equal => tie_break(entry, current),
                },
            };
            if better {
                best = Some((entry, score));
            }
        }
        best.map(|(entry, _)| entry)
    }

    /// The closest few names, for an error message when nothing matched.
    pub fn suggestions(&self, query: &str, limit: usize) -> Vec<&AppEntry> {
        let query = clean_query(query);
        if query.is_empty() || limit == 0 {
            return Vec::new();
        }
        let tokens: Vec<&str> = query.split_whitespace().collect();
        let compact: String = tokens.concat();
        let mut scored: Vec<(&AppEntry, i32)> = self
            .entries
            .iter()
            .filter_map(|entry| {
                score_entry(entry, &query, &tokens, &compact)
                    .or_else(|| loose_score(entry, &query, &tokens))
                    .map(|score| (entry, score))
            })
            .collect();
        scored.sort_by(|a, b| b.1.cmp(&a.1).then_with(|| a.0.name.cmp(&b.0.name)));
        scored.into_iter().take(limit).map(|(entry, _)| entry).collect()
    }
}

/// Lowercase words with separators normalized to single spaces.
pub fn normalize(text: &str) -> String {
    let chars: Vec<char> = text.chars().collect();
    let mut out = String::new();
    let mut prev_space = true;
    let mut prev_lower = false;
    for (i, &ch) in chars.iter().enumerate() {
        if ch == '+' {
            if !prev_space && !out.is_empty() {
                out.push(' ');
            }
            out.push_str("plus ");
            prev_space = true;
            prev_lower = false;
            continue;
        }
        if ch.is_alphanumeric() {
            let next_lower = chars.get(i + 1).is_some_and(|c| c.is_lowercase());
            let prev_upper = i > 0 && chars[i - 1].is_uppercase();
            let boundary = !prev_space && ch.is_uppercase() && (prev_lower || (prev_upper && next_lower));
            if boundary {
                out.push(' ');
            }
            for lower in ch.to_lowercase() {
                out.push(lower);
            }
            prev_space = false;
            prev_lower = ch.is_lowercase() || ch.is_numeric();
        } else {
            if !prev_space && !out.is_empty() {
                out.push(' ');
            }
            prev_space = true;
            prev_lower = false;
        }
    }
    out.split_whitespace().collect::<Vec<_>>().join(" ")
}

/// Normalize a user request into the name to match: quotes, a trailing
/// "app"/"application"/"folder", and a known file extension are removed.
pub fn clean_query(query: &str) -> String {
    let mut text = query.trim().to_string();
    // Trailing descriptive words first, so `"Code.exe" application` still
    // exposes the `.exe` suffix underneath.
    loop {
        let lower = text.to_ascii_lowercase();
        let mut changed = false;
        for suffix in [" application", " app", " program", " shortcut", " folder"] {
            if lower.ends_with(suffix) && text.len() >= suffix.len() {
                let cut = text.len() - suffix.len();
                if text.is_char_boundary(cut) {
                    text.truncate(cut);
                    text = text.trim().to_string();
                    changed = true;
                    break;
                }
            }
        }
        if !changed {
            break;
        }
    }
    text.retain(|c| !matches!(c, '"' | '\'' | '“' | '”' | '‘' | '’'));
    let lower = text.to_lowercase();
    for ext in [".exe", ".lnk", ".app", ".desktop", ".url", ".appref-ms"] {
        if lower.ends_with(ext) {
            let cut = text.len().saturating_sub(ext.len());
            if text.is_char_boundary(cut) {
                text.truncate(cut);
            }
            break;
        }
    }
    let mut normalized = normalize(&text);
    for prefix in ["open ", "launch ", "start "] {
        if let Some(rest) = normalized.strip_prefix(prefix) {
            normalized = rest.trim().to_string();
            break;
        }
    }
    for prefix in ["the ", "my "] {
        if let Some(rest) = normalized.strip_prefix(prefix) {
            normalized = rest.trim().to_string();
        }
    }
    normalized
}

/// The windows already on screen that belong to `target`'s app, topmost
/// first: an `open` of an app that is already running focuses it instead of
/// launching a second copy. `on_screen` is one entry per visible window,
/// topmost first, of `(hwnd, process image path or name)`. Pure, so the
/// backend only supplies the raw list.
pub fn focus_candidates(target: &str, on_screen: &[(isize, String)]) -> Vec<isize> {
    let want = clean_query(target);
    if want.is_empty() {
        return Vec::new();
    }
    on_screen
        .iter()
        .filter(|(_, image)| {
            let image = image.rsplit(['\\', '/']).next().unwrap_or(image);
            let stem = image
                .strip_suffix(".exe")
                .or_else(|| image.strip_suffix(".EXE"))
                .unwrap_or(image);
            same_name(&want, stem) || same_name(&want, image)
        })
        .map(|(hwnd, _)| *hwnd)
        .collect()
}

/// True when two names refer to the same app in Private mode (e.g. "Code" and
/// "Code.exe", "Visual Studio Code" and "visual studio code").
pub fn same_name(a: &str, b: &str) -> bool {
    let left = clean_query(a);
    let right = clean_query(b);
    if left.is_empty() || right.is_empty() {
        return false;
    }
    if left == right {
        return true;
    }
    let lc: String = left.split_whitespace().collect();
    let rc: String = right.split_whitespace().collect();
    lc == rc
}

fn score_entry(entry: &AppEntry, query: &str, tokens: &[&str], compact: &str) -> Option<i32> {
    let mut best = 0;
    let names = std::iter::once(&entry.name).chain(entry.aliases.iter());
    for raw in names {
        let name = normalize(raw);
        if name.is_empty() {
            continue;
        }
        let name_compact: String = name.split_whitespace().collect();
        let mut score = 0;

        if name == query || (!compact.is_empty() && name_compact == compact) {
            score = 1000;
        } else if name.starts_with(query) || (!compact.is_empty() && name_compact.starts_with(compact)) {
            let extra = name.len().saturating_sub(query.len());
            score = 820 - (extra as i32).min(160) / 4;
        } else if name.contains(query) || (!compact.is_empty() && name_compact.contains(compact)) {
            let extra = name.len().saturating_sub(query.len());
            score = 720 - (extra as i32).min(200) / 4;
        }

        let name_tokens: Vec<&str> = name.split_whitespace().collect();
        if let Some(tokens_score) = token_score(tokens, &name_tokens) {
            score = score.max(tokens_score);
        }

        if score < 600 && query.chars().count() >= 3 {
            if let Some(fuzzy) = fuzzy_score(query, &name) {
                score = score.max(fuzzy);
            }
        }
        if score > best {
            best = score;
        }
    }
    // A short one- or two-letter query only matches names/prefixes, never fuzzy.
    let floor = if query.chars().count() < 3 { 650 } else { 380 };
    (best >= floor).then_some(best)
}

/// Every query word must match a name word (exact, prefix, or close typo) or
/// the initials of a consecutive group of name words. Fewer unmatched name
/// words score higher.
fn token_score(query_tokens: &[&str], name_tokens: &[&str]) -> Option<i32> {
    if query_tokens.is_empty() || name_tokens.is_empty() {
        return None;
    }
    let mut covered = vec![false; name_tokens.len()];
    for query in query_tokens {
        let mut best: Option<(usize, usize, i32)> = None;
        for (i, name) in name_tokens.iter().enumerate() {
            if let Some(score) = token_match_score(query, name) {
                if best.is_none_or(|(_, _, b)| score > b) {
                    best = Some((i, i, score));
                }
            }
        }
        // Consecutive initials: "vs code" matches "Visual Studio Code".
        if query.chars().all(|c| c.is_alphabetic()) && query.chars().count() >= 2 {
            for start in 0..name_tokens.len() {
                let mut initials = String::new();
                for (end, name) in name_tokens.iter().enumerate().skip(start).take(4) {
                    if let Some(first) = name.chars().next() {
                        initials.push(first);
                    }
                    if end > start && initials == *query {
                        let score = 92;
                        if best.is_none_or(|(_, _, b)| score > b) {
                            best = Some((start, end, score));
                        }
                    }
                }
            }
        }
        let (start, end, _) = best?;
        for item in covered.iter_mut().take(end + 1).skip(start) {
            *item = true;
        }
    }
    let matched = covered.iter().filter(|c| **c).count();
    let extra = name_tokens.len().saturating_sub(matched);
    Some(650 - (extra as i32) * 18)
}

fn token_match_score(query: &str, name: &str) -> Option<i32> {
    if query == name {
        return Some(100);
    }
    if query.chars().count() >= 2 && name.starts_with(query) {
        return Some(88);
    }
    if query.chars().count() >= 4 && name.chars().count() >= 4 {
        let sim = similarity(query, name);
        if sim >= 0.78 {
            return Some(55 + (sim * 30.0).round() as i32);
        }
    }
    None
}

/// Loose score used only for suggestions when nothing matched.
fn loose_score(entry: &AppEntry, query: &str, tokens: &[&str]) -> Option<i32> {
    let names = std::iter::once(&entry.name).chain(entry.aliases.iter());
    let mut best = 0;
    for raw in names {
        let name = normalize(raw);
        if name.is_empty() {
            continue;
        }
        let compact_name: String = name.split_whitespace().collect();
        let compact_query: String = tokens.concat();
        if !compact_query.is_empty() && compact_name.contains(&compact_query) {
            best = best.max(300);
        }
        let mut shared = 0;
        for token in tokens {
            if token.chars().count() >= 2
                && name
                    .split_whitespace()
                    .any(|word| word.starts_with(token) || similarity(token, word) >= 0.6)
            {
                shared += 1;
            }
        }
        if shared > 0 {
            best = best.max(200 + shared * 30);
        }
        if query.chars().count() >= 3 {
            let sim = similarity(query, &name);
            if sim >= 0.5 {
                best = best.max((sim * 300.0).round() as i32);
            }
        }
    }
    (best > 0).then_some(best)
}

fn fuzzy_score(query: &str, name: &str) -> Option<i32> {
    let compact_name: String = name.split_whitespace().collect();
    let compact_query: String = query.split_whitespace().collect();
    if compact_query.chars().count() < 3 || compact_name.chars().count() < 3 {
        return None;
    }
    let mut best = 0.0_f64;
    let sim = similarity(&compact_query, &compact_name);
    if sim >= 0.72 {
        best = best.max(sim);
    }
    if query.split_whitespace().count() == 1 {
        for word in name.split_whitespace() {
            if word.chars().count() >= 3 {
                let sim = similarity(query, word);
                if sim >= 0.74 {
                    best = best.max(sim);
                }
            }
        }
    }
    if best > 0.0 {
        Some(300 + (best * 220.0).round() as i32)
    } else {
        None
    }
}

/// 0..=1 similarity based on Levenshtein distance.
fn similarity(a: &str, b: &str) -> f64 {
    let left: Vec<char> = a.chars().collect();
    let right: Vec<char> = b.chars().collect();
    let longest = left.len().max(right.len());
    if longest == 0 {
        return 1.0;
    }
    let distance = levenshtein(&left, &right);
    1.0 - distance as f64 / longest as f64
}

fn levenshtein(a: &[char], b: &[char]) -> usize {
    let mut previous: Vec<usize> = (0..=b.len()).collect();
    let mut current = vec![0usize; b.len() + 1];
    for (i, ca) in a.iter().enumerate() {
        current[0] = i + 1;
        for (j, cb) in b.iter().enumerate() {
            let cost = usize::from(ca != cb);
            current[j + 1] = (previous[j + 1] + 1).min(current[j] + 1).min(previous[j] + cost);
        }
        std::mem::swap(&mut previous, &mut current);
    }
    previous[b.len()]
}

fn tie_break(a: &AppEntry, b: &AppEntry) -> bool {
    let words = |e: &AppEntry| normalize(&e.name).split_whitespace().count();
    let chars = |e: &AppEntry| normalize(&e.name).chars().count();
    words(a)
        .cmp(&words(b))
        .then_with(|| chars(a).cmp(&chars(b)))
        .then_with(|| a.kind.rank().cmp(&b.kind.rank()))
        .then_with(|| a.name.cmp(&b.name))
        .is_lt()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample_index() -> AppIndex {
        let mut index = AppIndex::new();
        index.add(
            AppEntry::new("Visual Studio Code", r"C:\Program Files\VS Code\Code.exe", EntryKind::Shortcut)
                .with_alias("Code.exe"),
        );
        index.add(AppEntry::new("Brave", r"C:\Brave\brave.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Notepad", r"C:\Windows\notepad.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Notepad++", r"C:////Program Files////Notepad++////notepad++.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Google Chrome", r"C:\Chrome\chrome.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Calculator", r"C:\Windows\calc.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Paint", r"C:\Windows\mspaint.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Windows Terminal", r"C:\Terminal\wt.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Blender 4.2", r"C:\Blender\blender.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("7-Zip File Manager", r"C:\7z\7zFM.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Steam", r"C:\Steam\steam.exe", EntryKind::Shortcut));
        index.add(AppEntry::new("Spotify", r"C:\Spotify\Spotify.exe", EntryKind::Shortcut));
        index
    }

    #[test]
    fn resolves_exact_names_and_aliases() {
        let index = sample_index();
        assert_eq!(index.resolve("notepad").unwrap().name, "Notepad");
        assert_eq!(index.resolve("NOTEPAD").unwrap().name, "Notepad");
        assert_eq!(index.resolve("brave").unwrap().name, "Brave");
        assert_eq!(index.resolve("brave.exe").unwrap().name, "Brave");
        assert_eq!(index.resolve("code.exe").unwrap().name, "Visual Studio Code");
    }

    #[test]
    fn resolves_common_words_without_a_hardcoded_table() {
        let index = sample_index();
        assert_eq!(index.resolve("code").unwrap().name, "Visual Studio Code");
        assert_eq!(index.resolve("code application").unwrap().name, "Visual Studio Code");
        assert_eq!(index.resolve("open the code app").unwrap().name, "Visual Studio Code");
        assert_eq!(index.resolve("chrome").unwrap().name, "Google Chrome");
        assert_eq!(index.resolve("google chrome app").unwrap().name, "Google Chrome");
        assert_eq!(index.resolve("vs code").unwrap().name, "Visual Studio Code");
        assert_eq!(index.resolve("calc").unwrap().name, "Calculator");
        assert_eq!(index.resolve("file manager").unwrap().name, "7-Zip File Manager");
        assert_eq!(index.resolve("terminal").unwrap().name, "Windows Terminal");
    }

    #[test]
    fn tolerates_small_typos_and_word_order() {
        let index = sample_index();
        assert_eq!(index.resolve("notpad").unwrap().name, "Notepad");
        assert_eq!(index.resolve("spotfy").unwrap().name, "Spotify");
        assert_eq!(index.resolve("chrome google").unwrap().name, "Google Chrome");
        assert_eq!(index.resolve("blender").unwrap().name, "Blender 4.2");
    }

    #[test]
    fn misses_return_none_and_suggestions_are_loose() {
        let index = sample_index();
        assert!(index.resolve("definitely-not-installed-xyz").is_none());
        assert!(index.resolve("").is_none());
        let suggestions = index.suggestions("notpad", 3);
        assert_eq!(suggestions.first().unwrap().name, "Notepad");
    }

    #[test]
    fn normalizes_camel_case_and_punctuation() {
        assert_eq!(normalize("VSCode"), "vs code");
        assert_eq!(normalize("OpenAI"), "open ai");
        assert_eq!(normalize("7-Zip File Manager"), "7 zip file manager");
        assert_eq!(normalize("Notepad++"), "notepad plus plus");
        let index = sample_index();
        assert_eq!(index.resolve("notepad").unwrap().name, "Notepad");
        assert_eq!(index.resolve("notepad++").unwrap().name, "Notepad++");
        assert_eq!(clean_query("the \"Code.exe\" application"), "code");
        assert_eq!(clean_query("open the Code app"), "code");
        assert!(same_name("Code", "Code.exe"));
        assert!(same_name("Visual Studio Code", "visual studio code"));
        assert!(same_name("fixtureapp.exe", "FixtureApp"));
        assert!(!same_name("Code", "Brave"));
    }

    #[test]
    fn focus_candidates_find_the_running_app_topmost_first() {
        let win = |path: &str| path.replace('/', "\\");
        let on_screen = vec![
            (11, win("C:/Windows/explorer.exe")),
            (12, win("C:/Apps/Code.exe")),
            (13, "notepad.exe".to_string()),
            (14, win("C:/Apps/code.exe")),
        ];
        // "Code" matches Code.exe by the exe stem, case-insensitively.
        assert_eq!(focus_candidates("Code", &on_screen), vec![12, 14]);
        assert_eq!(focus_candidates("notepad", &on_screen), vec![13]);
        // A file or folder is never an app to focus.
        assert!(focus_candidates(&win("C:/Users/me/notes.txt"), &on_screen).is_empty());
        assert!(focus_candidates("", &on_screen).is_empty());
    }
}
