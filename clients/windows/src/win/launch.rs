//! Windows launcher: discovers what is installed at runtime and opens it.
//!
//! No app names live here. The index is built from the OS:
//!
//! - Start Menu shortcuts (`.lnk`, `.appref-ms`, `.url`), including the
//!   executable name a shortcut points at as an alias (`Code.exe` -> `code`),
//! - `App Paths` in the registry (per-user and machine, 64- and 32-bit views),
//! - UWP / Microsoft Store apps from `shell:AppsFolder` (display name + AUMID),
//! - `PATH` executables, scanned lazily only when the fast sources miss.
//!
//! Opening uses `ShellExecuteW` for shortcuts, executables, folders, files and
//! allowed URLs, and `IApplicationActivationManager` for UWP apps. The index
//! is cached in the engine process and rebuilt after a few minutes.

use std::ffi::OsStr;
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};
use std::ptr;
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};

use freefall_client_core::backend::Launcher;
use freefall_client_core::launch::{AppEntry, AppIndex, EntryKind, LaunchResult, focus_candidates};
use windows::Win32::Foundation::{ERROR_NO_MORE_ITEMS, ERROR_SUCCESS, PROPERTYKEY};
use windows::Win32::System::Com::{
    CLSCTX_INPROC_SERVER, CLSCTX_LOCAL_SERVER, COINIT_MULTITHREADED, CoCreateInstance, CoInitializeEx,
    CoTaskMemFree, IPersistFile, STGM_READ,
};
use windows::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WOW64_32KEY, KEY_WOW64_64KEY, REG_SAM_FLAGS,
    REG_VALUE_TYPE, RegCloseKey, RegEnumKeyExW, RegOpenKeyExW, RegQueryValueExW,
};
use windows::Win32::UI::Shell::{
    AO_NONE, ApplicationActivationManager, BHID_EnumItems, FOLDERID_AppsFolder, FOLDERID_CommonPrograms,
    FOLDERID_Programs, IApplicationActivationManager, IEnumShellItems, IShellItem, IShellItem2, IShellLinkW,
    KF_FLAG_DEFAULT, SHGetKnownFolderItem, SHGetKnownFolderPath, SIGDN_NORMALDISPLAY, ShellExecuteW,
};
use windows::Win32::Foundation::HWND;
use windows::Win32::UI::WindowsAndMessaging::{
    BringWindowToTop, IsIconic, SW_RESTORE, SW_SHOWNORMAL, SetForegroundWindow, ShowWindow,
};
use windows::core::{GUID, HSTRING, Interface, PCWSTR, PWSTR, w};

/// CLSID_ShellLink: the COM object that reads `.lnk` targets.
const SHELL_LINK_CLSID: GUID = GUID::from_u128(0x00021401_0000_0000_c000_000000000046);

/// PKEY_AppUserModel_ID: the AUMID on a `shell:AppsFolder` item.
const PKEY_APPUSERMODEL_ID: PROPERTYKEY = PROPERTYKEY {
    fmtid: GUID::from_u128(0x9f4c2855_9f79_4b39_a8d0_e1d42de1d5f3),
    pid: 5,
};

const INDEX_TTL: Duration = Duration::from_secs(300);

struct BuiltIndex {
    index: AppIndex,
    built_at: Instant,
    path_scanned: bool,
}

struct IndexState {
    base: Option<BuiltIndex>,
    building: bool,
}

struct Shared {
    state: Mutex<IndexState>,
    ready: Condvar,
}

/// Discovers installed apps on the machine. The base index is built in a
/// background thread when the launcher is created, so the first `open` does
/// not wait for the OS scan; `open` still waits for that build if it has not
/// finished yet. PATH is scanned lazily only when the fast sources miss.
pub struct WinLauncher {
    shared: Arc<Shared>,
}

impl WinLauncher {
    pub fn new() -> Self {
        let shared = Arc::new(Shared {
            state: Mutex::new(IndexState {
                base: None,
                building: true,
            }),
            ready: Condvar::new(),
        });
        let bg = Arc::clone(&shared);
        std::thread::spawn(move || {
            let built = build_base_index();
            let mut st = bg.state.lock().unwrap_or_else(|e| e.into_inner());
            st.base = Some(built);
            st.building = false;
            bg.ready.notify_all();
        });
        WinLauncher { shared }
    }

    fn lock(&self) -> std::sync::MutexGuard<'_, IndexState> {
        self.shared.state.lock().unwrap_or_else(|e| e.into_inner())
    }

    /// Wait for the background build, rebuilding the cached index when it is
    /// older than INDEX_TTL.
    fn ensure_ready(&self) {
        let mut st = self.lock();
        while st.building && st.base.is_none() {
            st = self.shared.ready.wait(st).unwrap_or_else(|e| e.into_inner());
        }
        let stale = st
            .base
            .as_ref()
            .is_none_or(|b| b.built_at.elapsed() > INDEX_TTL);
        if !stale {
            return;
        }
        drop(st);
        let built = build_base_index();
        let mut st = self.lock();
        st.base = Some(built);
        st.building = false;
        self.shared.ready.notify_all();
    }

    fn with_index<R>(&self, f: impl FnOnce(&AppIndex) -> R) -> R {
        self.ensure_ready();
        let st = self.lock();
        let built = st.base.as_ref().expect("base index built");
        f(&built.index)
    }

    fn resolve(&self, raw: &str) -> Option<AppEntry> {
        self.ensure_ready();
        let mut st = self.lock();
        let built = st.base.as_mut().expect("base index built");
        if let Some(entry) = built.index.resolve(raw) {
            return Some(entry.clone());
        }
        // PATH is only scanned when the fast OS sources did not match.
        if !built.path_scanned {
            add_path(&mut built.index);
            built.path_scanned = true;
            if let Some(entry) = built.index.resolve(raw) {
                return Some(entry.clone());
            }
        }
        None
    }

    /// The topmost visible window of an app whose process is already running
    /// under `raw`'s name, so a repeat `open` focuses instead of relaunching.
    fn running_window(&self, raw: &str) -> Option<isize> {
        let on_screen: Vec<(isize, String)> = crate::win::probe::windows()
            .into_iter()
            .map(|(hwnd, info)| (hwnd, crate::win::probe::image_path(info.owner.pid).unwrap_or_default()))
            .filter(|(_, image)| !image.is_empty())
            .collect();
        let candidates = focus_candidates(raw, &on_screen);
        candidates.first().copied()
    }

    fn suggestions(&self, raw: &str, limit: usize) -> Vec<String> {
        self.with_index(|index| {
            index
                .suggestions(raw, limit)
                .into_iter()
                .map(|e| e.name.clone())
                .collect()
        })
    }

    fn launch_entry(&self, entry: &AppEntry) -> Result<LaunchResult, String> {
        match entry.kind {
            EntryKind::Uwp => match unsafe { activate_uwp(&entry.target) } {
                Ok(()) => Ok(LaunchResult {
                    via: "windows-uwp",
                    resolved: entry.name.clone(),
                }),
                Err(com_error) => {
                    // Some Store apps refuse activation from a background
                    // process; the shell namespace URI is the fallback.
                    let uri = format!("shell:AppsFolder\\{}", entry.target);
                    shell_open(&uri).map_err(|shell_error| {
                        format!("open_failed: {com_error}; fallback: {shell_error}")
                    })?;
                    Ok(LaunchResult {
                        via: "windows-shell",
                        resolved: entry.name.clone(),
                    })
                }
            },
            _ => {
                shell_open(&entry.target)?;
                Ok(LaunchResult {
                    via: "windows-shell",
                    resolved: entry.name.clone(),
                })
            }
        }
    }
}

/// Build the base index from the OS. Runs on the launcher's background thread
/// (and on a TTL refresh), so it initializes COM for that thread.
fn build_base_index() -> BuiltIndex {
    // COM is per-thread and the launcher may run before the engine's own init
    // (tests, headless client); S_FALSE / RPC_E_CHANGED_MODE are fine.
    let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
    let mut index = AppIndex::new();
    add_start_menu(&mut index);
    add_app_paths(&mut index);
    add_uwp(&mut index);
    // PATH is part of the prewarmed index so exact executable names (notepad,
    // calc, portable tools) beat looser matches from other sources.
    add_path(&mut index);
    BuiltIndex {
        index,
        built_at: Instant::now(),
        path_scanned: true,
    }
}

fn add_start_menu(index: &mut AppIndex) {
    let mut dirs = Vec::new();
    if let Some(dir) = known_folder(&FOLDERID_Programs) {
        dirs.push(dir);
    }
    if let Some(dir) = known_folder(&FOLDERID_CommonPrograms) {
        dirs.push(dir);
    }
    for dir in dirs {
        walk_shortcuts(index, &dir, 0);
    }
}

fn walk_shortcuts(index: &mut AppIndex, dir: &Path, depth: usize) {
    if depth > 6 {
        return;
    }
    let Ok(entries) = std::fs::read_dir(dir) else {
        return;
    };
    let mut paths: Vec<PathBuf> = entries.filter_map(|e| e.ok().map(|e| e.path())).collect();
    paths.sort();
    for path in paths {
        if path.is_dir() {
            walk_shortcuts(index, &path, depth + 1);
            continue;
        }
        let ext = path
            .extension()
            .and_then(OsStr::to_str)
            .unwrap_or("")
            .to_ascii_lowercase();
        if !matches!(ext.as_str(), "lnk" | "url" | "appref-ms") {
            continue;
        }
        let Some(name) = path
            .file_stem()
            .and_then(OsStr::to_str)
            .map(str::trim)
            .filter(|s| !s.is_empty())
        else {
            continue;
        };
        let mut entry = AppEntry::new(name, path.to_string_lossy(), EntryKind::Shortcut);
        if ext == "lnk" {
            if let Some(target) = unsafe { shortcut_target(&path) } {
                if let Some(stem) = Path::new(&target).file_stem().and_then(OsStr::to_str) {
                    if !stem.trim().is_empty() {
                        entry = entry.with_alias(stem.to_string());
                    }
                }
            }
        }
        index.add(entry);
    }
}

fn add_app_paths(index: &mut AppIndex) {
    for root in [HKEY_LOCAL_MACHINE, HKEY_CURRENT_USER] {
        for flags in [KEY_READ | KEY_WOW64_64KEY, KEY_READ | KEY_WOW64_32KEY] {
            read_app_paths(index, root, flags);
        }
    }
}

fn read_app_paths(index: &mut AppIndex, root: HKEY, flags: REG_SAM_FLAGS) {
    unsafe {
        let mut key = HKEY::default();
        let status = RegOpenKeyExW(
            root,
            w!("Software\\Microsoft\\Windows\\CurrentVersion\\App Paths"),
            None,
            flags,
            &mut key,
        );
        if status != ERROR_SUCCESS {
            return;
        }
        let mut sub_index = 0u32;
        loop {
            let mut name_buf = [0u16; 512];
            let mut len = name_buf.len() as u32;
            let status = RegEnumKeyExW(
                key,
                sub_index,
                Some(PWSTR(name_buf.as_mut_ptr())),
                &mut len,
                None,
                None,
                None,
                None,
            );
            if status == ERROR_NO_MORE_ITEMS {
                break;
            }
            if status != ERROR_SUCCESS {
                break;
            }
            sub_index += 1;
            let key_name = String::from_utf16_lossy(&name_buf[..len as usize]);
            let subkey = HSTRING::from(format!(
                "Software\\Microsoft\\Windows\\CurrentVersion\\App Paths\\{key_name}"
            ));
            let mut sub = HKEY::default();
            if RegOpenKeyExW(root, &subkey, None, flags, &mut sub) == ERROR_SUCCESS {
                if let Some(value) = query_default_string(sub) {
                    let clean = value.trim().trim_matches('"').trim().to_string();
                    if !clean.is_empty() {
                        let stem = key_name
                            .to_ascii_lowercase()
                            .strip_suffix(".exe")
                            .map(str::to_string)
                            .unwrap_or_else(|| key_name.clone());
                        let exe_name = Path::new(&clean)
                            .file_stem()
                            .and_then(OsStr::to_str)
                            .unwrap_or("")
                            .to_string();
                        let mut entry = AppEntry::new(stem, clean, EntryKind::AppPath)
                            .with_alias(key_name.clone());
                        if !exe_name.is_empty() {
                            entry = entry.with_alias(exe_name);
                        }
                        index.add(entry);
                    }
                }
                let _ = RegCloseKey(sub);
            }
        }
        let _ = RegCloseKey(key);
    }
}

fn add_uwp(index: &mut AppIndex) {
    unsafe {
        let Ok(folder) = SHGetKnownFolderItem::<IShellItem>(&FOLDERID_AppsFolder, KF_FLAG_DEFAULT, None)
        else {
            return;
        };
        let Ok(items): Result<IEnumShellItems, _> = folder.BindToHandler(None, &BHID_EnumItems) else {
            return;
        };
        loop {
            let mut batch: [Option<IShellItem>; 1] = [None];
            let mut fetched = 0u32;
            if items.Next(&mut batch, Some(&mut fetched)).is_err() || fetched == 0 {
                break;
            }
            let Some(item) = batch[0].take() else {
                break;
            };
            let name = item
                .GetDisplayName(SIGDN_NORMALDISPLAY)
                .map(|p| take_pwstr(p))
                .unwrap_or_default();
            let aumid = item
                .cast::<IShellItem2>()
                .ok()
                .and_then(|item2| item2.GetString(&PKEY_APPUSERMODEL_ID).ok())
                .map(|p| take_pwstr(p))
                .unwrap_or_default();
            if !name.trim().is_empty() && !aumid.trim().is_empty() {
                index.add(AppEntry::new(name, aumid, EntryKind::Uwp));
            }
        }
    }
}

fn add_path(index: &mut AppIndex) {
    let Some(path) = std::env::var_os("PATH") else {
        return;
    };
    let mut seen_dirs = std::collections::HashSet::new();
    for dir in std::env::split_paths(&path) {
        if !seen_dirs.insert(dir.to_string_lossy().to_lowercase()) {
            continue;
        }
        let Ok(entries) = std::fs::read_dir(&dir) else {
            continue;
        };
        // Filter by extension before touching metadata: PATH folders such as
        // System32 hold thousands of non-executables.
        let mut files: Vec<PathBuf> = Vec::new();
        for entry in entries.flatten() {
            let path = entry.path();
            let ext = path
                .extension()
                .and_then(OsStr::to_str)
                .unwrap_or("")
                .to_ascii_lowercase();
            if !matches!(ext.as_str(), "exe" | "com" | "bat" | "cmd") {
                continue;
            }
            let is_file = entry
                .file_type()
                .map(|t| t.is_file() || t.is_symlink())
                .unwrap_or(false);
            if is_file {
                files.push(path);
            }
        }
        files.sort();
        for file in files {
            let Some(stem) = file
                .file_stem()
                .and_then(OsStr::to_str)
                .map(str::trim)
                .filter(|s| !s.is_empty())
            else {
                continue;
            };
            let file_name = file
                .file_name()
                .and_then(OsStr::to_str)
                .unwrap_or(stem)
                .to_string();
            let entry = AppEntry::new(stem, file.to_string_lossy(), EntryKind::Executable)
                .with_alias(file_name);
            index.add(entry);
        }
    }
}

impl Default for WinLauncher {
    fn default() -> Self {
        Self::new()
    }
}

impl Launcher for WinLauncher {
    fn open(&mut self, target: &str) -> Result<LaunchResult, String> {
        let raw = target.trim().trim_matches(|c| c == '"' || c == '\'').trim();
        if raw.is_empty() {
            return Err(not_found(raw));
        }

        // Explicit web / mail addresses go straight to the default handler.
        if is_allowed_url(raw) {
            shell_open(raw)?;
            return Ok(LaunchResult {
                via: "windows-shell",
                resolved: raw.to_string(),
            });
        }

        // Existing files, folders and `~` / `%VAR%` paths open through the shell.
        let expanded = expand_home(raw);
        if let Some(path) = existing_path(&expanded) {
            let display = path.to_string_lossy().to_string();
            shell_open(&display)?;
            return Ok(LaunchResult {
                via: "windows-shell",
                resolved: display,
            });
        }

        // An app already on screen is brought forward, never started a second
        // time. Only an app name does this: a path, file or URL opened above.
        if let Some(hwnd) = self.running_window(raw) {
            focus_window(hwnd)?;
            return Ok(LaunchResult {
                via: "windows-focus",
                resolved: raw.to_string(),
            });
        }

        if let Some(entry) = self.resolve(raw) {
            return self.launch_entry(&entry);
        }

        let suggestions = self.suggestions(raw, 3);
        if suggestions.is_empty() {
            Err(not_found(raw))
        } else {
            Err(format!(
                "open_not_found: no app, file, folder or address named \"{raw}\"; closest: {}",
                suggestions.join(", ")
            ))
        }
    }
}

/// Bring `hwnd` to the foreground, restoring a minimized window first. Each
/// call is independent and best-effort; a window that refuses the foreground
/// (Windows blocks it from a background process) still gets raised.
fn focus_window(hwnd: isize) -> Result<(), String> {
    let h = HWND(hwnd as *mut std::ffi::c_void);
    unsafe {
        if IsIconic(h).as_bool() {
            let _ = ShowWindow(h, SW_RESTORE);
        }
        let _ = BringWindowToTop(h);
        if !SetForegroundWindow(h).as_bool() {
            return Err("open_focus_refused: the window is running but the system did not let it come forward".into());
        }
    }
    Ok(())
}

fn not_found(raw: &str) -> String {
    format!("open_not_found: no app, file, folder or address named \"{raw}\"")
}

fn is_allowed_url(text: &str) -> bool {
    let lower = text.to_ascii_lowercase();
    lower.starts_with("http://") || lower.starts_with("https://") || lower.starts_with("mailto:")
}

fn expand_home(raw: &str) -> String {
    let expanded = expand_env(raw);
    if expanded == "~" || expanded.starts_with("~/") || expanded.starts_with("~\\") {
        if let Some(home) = std::env::var_os("USERPROFILE").or_else(|| std::env::var_os("HOME")) {
            let mut path = PathBuf::from(home);
            let rest = expanded[1..].trim_start_matches(['/', '\\']);
            if !rest.is_empty() {
                path.push(rest);
            }
            return path.to_string_lossy().to_string();
        }
    }
    expanded
}

fn expand_env(text: &str) -> String {
    let mut out = String::new();
    let mut chars = text.chars().peekable();
    while let Some(ch) = chars.next() {
        if ch != '%' {
            out.push(ch);
            continue;
        }
        let mut name = String::new();
        let mut closed = false;
        for next in chars.by_ref() {
            if next == '%' {
                closed = true;
                break;
            }
            name.push(next);
        }
        if closed && !name.is_empty() {
            match std::env::var(&name) {
                Ok(value) => out.push_str(&value),
                Err(_) => {
                    out.push('%');
                    out.push_str(&name);
                    out.push('%');
                }
            }
        } else {
            out.push('%');
            out.push_str(&name);
        }
    }
    out
}

fn existing_path(text: &str) -> Option<PathBuf> {
    let path = Path::new(text);
    if path.exists() {
        return Some(path.to_path_buf());
    }
    // A bare profile folder ("Downloads", "Documents", "Desktop") works too.
    if !text.chars().any(|c| matches!(c, '/' | '\\' | ':')) && !text.contains('.') {
        if let Some(profile) = std::env::var_os("USERPROFILE") {
            let candidate = PathBuf::from(profile).join(text);
            if candidate.is_dir() {
                return Some(candidate);
            }
        }
    }
    None
}

fn known_folder(id: &GUID) -> Option<PathBuf> {
    unsafe {
        let raw = SHGetKnownFolderPath(id, KF_FLAG_DEFAULT, None).ok()?;
        if raw.is_null() {
            return None;
        }
        let text = raw.to_string().ok().map(PathBuf::from);
        CoTaskMemFree(Some(raw.0 as *const core::ffi::c_void));
        text
    }
}

unsafe fn take_pwstr(ptr: PWSTR) -> String {
    if ptr.is_null() {
        return String::new();
    }
    let text = unsafe { ptr.to_string().unwrap_or_default() };
    unsafe { CoTaskMemFree(Some(ptr.0 as *const core::ffi::c_void)) };
    text
}

unsafe fn shortcut_target(path: &Path) -> Option<String> {
    unsafe {
        let link: IShellLinkW = CoCreateInstance(&SHELL_LINK_CLSID, None, CLSCTX_INPROC_SERVER).ok()?;
        let file: IPersistFile = link.cast().ok()?;
        let name = HSTRING::from(path.as_os_str());
        file.Load(&name, STGM_READ).ok()?;
        let mut buf = [0u16; 1024];
        link.GetPath(&mut buf, ptr::null_mut(), 0).ok()?;
        let len = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
        if len == 0 {
            None
        } else {
            Some(String::from_utf16_lossy(&buf[..len]))
        }
    }
}

unsafe fn query_default_string(key: HKEY) -> Option<String> {
    unsafe {
        let mut size = 0u32;
        let status = RegQueryValueExW(
            key,
            PCWSTR::null(),
            None,
            None,
            None,
            Some(&mut size),
        );
        if status != ERROR_SUCCESS || size == 0 {
            return None;
        }
        let mut buf = vec![0u16; (size as usize + 1) / 2 + 1];
        let mut size2 = size;
        let mut ty = REG_VALUE_TYPE(0);
        let status = RegQueryValueExW(
            key,
            PCWSTR::null(),
            None,
            Some(&mut ty),
            Some(buf.as_mut_ptr() as *mut u8),
            Some(&mut size2),
        );
        if status != ERROR_SUCCESS {
            return None;
        }
        let count = (size2 as usize / 2).min(buf.len());
        let end = buf[..count].iter().position(|&c| c == 0).unwrap_or(count);
        Some(String::from_utf16_lossy(&buf[..end]))
    }
}

fn shell_open(file: &str) -> Result<(), String> {
    let operation = HSTRING::from("open");
    let target = HSTRING::from(file);
    let result = unsafe {
        ShellExecuteW(
            None,
            &operation,
            &target,
            PCWSTR::null(),
            PCWSTR::null(),
            SW_SHOWNORMAL,
        )
    };
    let code = result.0 as isize;
    if code <= 32 {
        Err(format!("open_failed: Windows shell error {code}"))
    } else {
        Ok(())
    }
}

unsafe fn activate_uwp(aumid: &str) -> Result<(), String> {
    unsafe {
        let manager: IApplicationActivationManager =
            CoCreateInstance(&ApplicationActivationManager, None, CLSCTX_LOCAL_SERVER)
                .or_else(|_| CoCreateInstance(&ApplicationActivationManager, None, CLSCTX_INPROC_SERVER))
                .map_err(|e| format!("open_failed: {e}"))?;
        let id = HSTRING::from(aumid);
        let args = HSTRING::from("");
        manager
            .ActivateApplication(&id, &args, AO_NONE)
            .map(|_| ())
            .map_err(|e| format!("open_failed: {e}"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn discovers_installed_apps_at_runtime() {
        let launcher = WinLauncher::new();
        let count = launcher.with_index(|index| {
            assert!(!index.is_empty(), "the OS should expose at least one installed app");
            assert!(index.entries().iter().all(|e| !e.name.trim().is_empty() && !e.target.trim().is_empty()));
            index.len()
        });
        assert!(count > 0);
    }
}

// Keep `OsStrExt` used on every build even if the compiler narrows imports.
#[allow(dead_code)]
fn _wide(s: &OsStr) -> Vec<u16> {
    s.encode_wide().collect()
}
