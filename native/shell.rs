//! Sign-in recovery stays available even when the desktop runtime is missing.
//! The only worker is the sibling Harten.Daybreak.exe, selected by local policy.
#![cfg_attr(not(test), windows_subsystem = "windows")]
mod recovery;
use recovery::*;
use std::{
    env, fs,
    os::windows::ffi::OsStrExt,
    path::Path,
    process::Command,
    sync::atomic::{AtomicU32, Ordering::SeqCst},
    thread,
    time::{Duration, Instant},
};
const RESCUE: i32 = 0x4442;
const EXISTS: u32 = 183;
static SESSION: AtomicU32 = AtomicU32::new(0);

fn selected(path: &Path) -> bool {
    if !path
        .file_name()
        .is_some_and(|v| v.eq_ignore_ascii_case("Daybreak.Shell.exe"))
    {
        return false;
    }
    let mut expected = vec![34u16];
    expected.extend(path.as_os_str().encode_wide());
    if expected.len() < 5 || expected[2] != 58 || expected[3] != 92 {
        return false;
    }
    expected.push(34);
    let mut command = vec![0u16; expected.len() + 1];
    let mut bytes = (2 * command.len()) as u32;
    let mut kind = 0;
    let code = unsafe {
        RegGetValueW(
            0x80000001u32 as i32 as isize,
            wide(r"Software\Microsoft\Windows\CurrentVersion\Policies\System").as_ptr(),
            wide("Shell").as_ptr(),
            0x10000002,
            &mut kind,
            command.as_mut_ptr(),
            &mut bytes,
        )
    };
    code == 0
        && kind == 1
        && bytes as usize == 2 * command.len()
        && command.last() == Some(&0)
        && unsafe {
            CompareStringOrdinal(
                expected.as_ptr(),
                expected.len() as i32,
                command.as_ptr(),
                expected.len() as i32,
                1,
            )
        } == 2
}

fn signal(id: &str, name: &str, auto: bool) -> Option<Owned> {
    let key = wide(format!(r"Local\Harten.Daybreak.{id}.{name}"));
    let event = unsafe { CreateEventW(0, (!auto) as i32, 0, key.as_ptr()) };
    let status = unsafe { GetLastError() };
    let h = Owned::new(event)?;
    (status != EXISTS).then_some(h)
}
#[repr(C)]
struct Class {
    style: u32,
    proc: extern "system" fn(Handle, u32, usize, isize) -> isize,
    cls_extra: i32,
    wnd_extra: i32,
    module: Handle,
    icon: Handle,
    cursor: Handle,
    background: Handle,
    menu: *const u16,
    name: *const u16,
}
extern "system" fn procedure(h: Handle, msg: u32, w: usize, l: isize) -> isize {
    match msg {
        0x11 => {
            SESSION.store(1, SeqCst);
            1
        }
        0x16 => {
            SESSION.store(if w != 0 { 2 } else { 3 }, SeqCst);
            0
        }
        0x312 if w == RESCUE as usize => {
            SESSION.store(4, SeqCst);
            0
        }
        _ => unsafe { DefWindowProcW(h, msg, w, l) },
    }
}
struct Window(Handle);
impl Drop for Window {
    fn drop(&mut self) {
        unsafe {
            UnregisterHotKey(self.0, RESCUE);
            DestroyWindow(self.0);
        }
    }
}
fn create_window() -> Option<Window> {
    let name = wide("Harten.Daybreak.Recovery");
    let module = unsafe { GetModuleHandleW(std::ptr::null()) };
    let class = Class {
        style: 0,
        proc: procedure,
        cls_extra: 0,
        wnd_extra: 0,
        module,
        icon: 0,
        cursor: 0,
        background: 0,
        menu: std::ptr::null(),
        name: name.as_ptr(),
    };
    if unsafe { RegisterClassW(&class) } == 0 {
        return None;
    }
    let h = unsafe {
        CreateWindowExW(
            0x80,
            name.as_ptr(),
            name.as_ptr(),
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            module,
            0,
        )
    };
    if h == 0 {
        return None;
    }
    let window = Window(h);
    if unsafe { RegisterHotKey(h, RESCUE, 0x4006, 0x7a) } == 0 {
        return None;
    }
    Some(window)
}
fn timed_out(ready: bool, elapsed: u64) -> bool {
    elapsed >= if ready { 12000 } else { 45000 }
}
fn watch(app: &Path) -> Option<i32> {
    let mut guid = [0u32; 4];
    if unsafe { CoCreateGuid(guid.as_mut_ptr()) } != 0 {
        return None;
    }
    let id = guid.iter().map(|v| format!("{v:08x}")).collect::<String>();
    let ready = signal(&id, "ready", false)?;
    let beat = signal(&id, "beat", true)?;
    let leave = signal(&id, "return", false)?;
    let home = signal(&id, "home", false)?;
    let ending = signal(&id, "ending", false)?;
    let Some(_window) = create_window() else {
        return Some(12);
    };
    let Ok(mut child) = Command::new(app)
        .current_dir(app.parent()?)
        .args(["--shell-session", &id, &std::process::id().to_string()])
        .spawn()
    else {
        return Some(13);
    };
    let mut last = now();
    let mut started = false;
    let reason = loop {
        let mut msg = Message::default();
        while unsafe { PeekMessageW(&mut msg, 0, 0, 0, 1) } != 0 {
            unsafe {
                DispatchMessageW(&msg);
            }
        }
        match SESSION.load(SeqCst) {
            1 => {
                thread::sleep(Duration::from_millis(50));
                continue;
            }
            2 => {
                unsafe {
                    SetEvent(ending.0);
                }
                return Some(0);
            }
            3 => {
                last = now();
                SESSION.store(0, SeqCst)
            }
            4 => break 0,
            _ => {}
        }
        if beat.signalled(0) && ready.signalled(0) {
            started = true;
            last = now()
        }
        if leave.signalled(0) {
            break 0;
        }
        if !matches!(child.try_wait(), Ok(None)) {
            break 15;
        }
        let time = now();
        if time == 0 || timed_out(started, time.saturating_sub(last)) {
            break if started { 16 } else { 17 };
        }
        if unsafe { GetShellWindow() } != 0 {
            break 18;
        }
        unsafe {
            MsgWaitForMultipleObjects(0, std::ptr::null(), 0, 200, 0x04ff);
        }
    };
    unsafe {
        SetEvent(home.0);
    }
    let before = Instant::now();
    while matches!(child.try_wait(), Ok(None)) {
        if before.elapsed() >= Duration::from_secs(5) {
            // Only our worker process, never its application tree.
            if child.kill().is_ok() {
                for _ in 0..20 {
                    if !matches!(child.try_wait(), Ok(None)) {
                        break;
                    }
                    thread::sleep(Duration::from_millis(25));
                }
            }
            break;
        }
        thread::sleep(Duration::from_millis(40));
    }
    Some(reason)
}
fn warn(message: &str) {
    unsafe {
        MessageBoxW(
            0,
            wide(message).as_ptr(),
            wide("Daybreak recovery").as_ptr(),
            0x10,
        );
    }
}
fn restore(mut code: i32, marker: &Path) -> i32 {
    if !marker.is_file()
        && (marker
            .parent()
            .is_none_or(|p| fs::create_dir_all(p).is_err())
            || fs::File::create_new(marker).is_err())
    {
        code = 19
    }
    if unsafe { GetShellWindow() } == 0 {
        if let Some(exe) = explorer() {
            let _ = Command::new(exe).spawn();
        }
        for _ in 0..100 {
            if unsafe { GetShellWindow() } != 0 {
                break;
            }
            thread::sleep(Duration::from_millis(150))
        }
        if unsafe { GetShellWindow() } == 0 {
            warn("Press Ctrl+Alt+Delete, open Task Manager, choose Run new task and enter explorer.exe. Disable the custom user interface before signing out.");
            return 20;
        }
    }
    if code == 19 {
        warn("Explorer is back. Daybreak could not save recovery mode. Disable the custom user interface before signing out.")
    }
    code
}
// An existing handle is never permission to launch. Drop our probe before
// waiting so it cannot keep the instance marker alive during shutdown.
fn singleton(key: &[u16], attempts: u32) -> Option<Owned> {
    for attempt in 0..attempts {
        let mutex = unsafe { CreateMutexW(0, 0, key.as_ptr()) };
        let status = unsafe { GetLastError() };
        let guard = Owned::new(mutex)?;
        if status != EXISTS {
            return Some(guard);
        }
        drop(guard);
        if attempt + 1 < attempts {
            thread::sleep(Duration::from_millis(100));
        }
    }
    None
}

fn run() -> i32 {
    let mut flags = [0u32; 3];
    if env::args_os().len() != 1
        || unsafe {
            GetUserObjectInformationW(
                GetProcessWindowStation(),
                1,
                flags.as_mut_ptr(),
                12,
                std::ptr::null_mut(),
            )
        } == 0
        || flags[2] & 1 == 0
        || unsafe { GetShellWindow() } != 0
        || unsafe { FindWindowW(wide("Shell_TrayWnd").as_ptr(), std::ptr::null()) } != 0
    {
        return 2;
    }
    let Ok(path) = env::current_exe() else {
        return 4;
    };
    if !selected(&path) {
        return 4;
    }
    let key = wide(r"Local\Harten.Daybreak.SignInShell.3");
    let Some(_instance) = singleton(&key, 10) else {
        return 3;
    };
    // The previous shell may have returned while a transient handle drained.
    if unsafe { GetShellWindow() } != 0
        || unsafe { FindWindowW(wide("Shell_TrayWnd").as_ptr(), std::ptr::null()) } != 0
    {
        return 2;
    }
    if !selected(&path) {
        return 4;
    }
    let Some(dir) = folder() else {
        if let Some(exe) = explorer() {
            let _ = Command::new(exe).spawn();
        }
        return 19;
    };
    let marker = dir.join("explorer-only.flag");
    if marker.exists() {
        return restore(0, &marker);
    }
    let app = path.with_file_name("Harten.Daybreak.exe");
    let result = if app.is_file() {
        watch(&app).unwrap_or(11)
    } else {
        10
    };
    if SESSION.load(SeqCst) == 2 {
        return 0;
    }
    restore(result, &marker)
}
fn main() {
    std::process::exit(run())
}
#[link(name = "kernel32")]
extern "system" {
    fn GetLastError() -> u32;
    fn GetModuleHandleW(name: *const u16) -> Handle;
    fn CreateEventW(attributes: Handle, manual: i32, initial: i32, name: *const u16) -> Handle;
    fn CreateMutexW(attributes: Handle, owner: i32, name: *const u16) -> Handle;
    fn SetEvent(h: Handle) -> i32;
    fn CompareStringOrdinal(a: *const u16, alen: i32, b: *const u16, blen: i32, ignore: i32)
        -> i32;
}
#[link(name = "advapi32")]
extern "system" {
    fn RegGetValueW(
        key: Handle,
        path: *const u16,
        name: *const u16,
        flags: u32,
        kind: *mut u32,
        buffer: *mut u16,
        len: *mut u32,
    ) -> i32;
}
#[link(name = "ole32")]
extern "system" {
    fn CoCreateGuid(value: *mut u32) -> i32;
}
#[link(name = "user32")]
extern "system" {
    fn GetProcessWindowStation() -> Handle;
    fn GetUserObjectInformationW(
        h: Handle,
        kind: i32,
        buf: *mut u32,
        len: u32,
        needed: *mut u32,
    ) -> i32;
    fn FindWindowW(name: *const u16, title: *const u16) -> Handle;
    fn RegisterClassW(class: *const Class) -> u16;
    fn CreateWindowExW(
        style: u32,
        name: *const u16,
        title: *const u16,
        flags: u32,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        parent: Handle,
        menu: Handle,
        module: Handle,
        param: Handle,
    ) -> Handle;
    fn DefWindowProcW(hwnd: Handle, msg: u32, w: usize, l: isize) -> isize;
    fn DispatchMessageW(msg: *const Message) -> isize;
    fn DestroyWindow(hwnd: Handle) -> i32;
    fn MsgWaitForMultipleObjects(
        count: u32,
        handles: *const Handle,
        all: i32,
        ms: u32,
        mask: u32,
    ) -> u32;
    fn MessageBoxW(hwnd: Handle, text: *const u16, title: *const u16, flags: u32) -> i32;
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reject_duplicate_until_release() {
        let key = wide(&format!(r"Local\Daybreak.Test.Singleton.{}", std::process::id()));
        let owner = singleton(&key, 1).unwrap();
        assert!(singleton(&key, 2).is_none());
        drop(owner);
        assert!(singleton(&key, 1).is_some());
    }
    #[test]
    fn deadlines() {
        assert!(!timed_out(true, 11999) && timed_out(true, 12000));
        assert!(!timed_out(false, 44999) && timed_out(false, 45000));
        assert_eq!(size_of::<Class>(), 72);
        assert!(!selected(Path::new(r"C:\Other.exe")));
    }
    #[test]
    fn session() {
        procedure(0, 0x11, 0, 0);
        assert_eq!(SESSION.load(SeqCst), 1);
        procedure(0, 0x16, 0, 0);
        assert_eq!(SESSION.load(SeqCst), 3);
        procedure(0, 0x16, 1, 0);
        assert_eq!(SESSION.load(SeqCst), 2);
    }
}
