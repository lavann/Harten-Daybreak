//! Command Centre watchdog. No shell changes before verifying the owner,
//! live replacement bar, emergency key and durable recovery record.
#![cfg_attr(not(test), windows_subsystem = "windows")]
mod recovery;
use recovery::*;
use std::ffi::OsString;
use std::os::windows::ffi::OsStringExt;
use std::os::windows::fs::MetadataExt;
use std::{
    env, fs,
    io::Write,
    path::{Path, PathBuf},
    sync::atomic::{AtomicI32, AtomicI64, Ordering::SeqCst},
    thread,
    time::Duration,
};

const MAX: usize = 32;
const RESCUE: i32 = 0x4447;
const RECORD: &[u8] = br#"{"version":1,"previousAutoHide":false}"#;

// Matches TaskbarGuardLink. All fields are aligned and have one writer.
// Two buffers let the dispatcher publish complete sets of replacement HWNDs.
#[repr(C)]
struct Link {
    child: AtomicI32,
    stop: AtomicI32,
    heartbeat: AtomicI64,
    state: AtomicI32,
    managed: AtomicI32,
    generation: AtomicI32,
    reserved: i32,
    bars: [[AtomicI64; MAX + 1]; 2],
    hidden: [AtomicI64; MAX],
}
const _: () = assert!(size_of::<Link>() == 816 && std::mem::offset_of!(Link, hidden) == 560);
impl Link {
    fn stale(&self) -> bool {
        let beat = self.heartbeat.load(SeqCst);
        self.stop.load(SeqCst) != 0 || expired(now(), beat)
    }
    fn bars(&self) -> Option<Vec<Handle>> {
        for _ in 0..3 {
            let seq = self.generation.load(SeqCst);
            let slot = &self.bars[(seq & 1) as usize];
            let n = slot[0].load(SeqCst) as usize;
            if !(1..=MAX).contains(&n) {
                return None;
            }
            let mut bars = Vec::with_capacity(n);
            for v in &slot[1..=n] {
                let h = v.load(SeqCst) as Handle;
                if h == 0 || bars.contains(&h) {
                    return None;
                }
                bars.push(h);
            }
            if self.generation.load(SeqCst) == seq {
                return Some(bars);
            }
        }
        None
    }
}
fn expired(t: u64, beat: i64) -> bool {
    beat <= 0 || beat as u64 > t || t - beat as u64 >= 8000
}
fn sleep(ms: u64) {
    thread::sleep(Duration::from_millis(ms))
}
fn trusted_file(path: &Path, expected: &[u8]) -> bool {
    fs::symlink_metadata(path).is_ok_and(|m| {
        m.is_file() && m.len() == expected.len() as u64 && m.file_attributes() & 0x400 == 0
    }) && fs::read(path).is_ok_and(|bytes| bytes == expected)
}
fn owner_folder() -> Option<PathBuf> {
    if env::var("GITHUB_ACTIONS").as_deref() == Ok("true")
        && env::var("RUNNER_ENVIRONMENT").as_deref() == Ok("github-hosted")
        && env::var("RUNNER_OS").as_deref() == Ok("Windows")
    {
        Some(env::temp_dir().join("Daybreak-Guard-VM"))
    } else {
        folder()
    }
}
fn image(process: Handle) -> Option<PathBuf> {
    let mut buf = vec![0u16; 32768];
    let mut len = buf.len() as u32;
    if unsafe { QueryFullProcessImageNameW(process, 0, buf.as_mut_ptr(), &mut len) } == 0 {
        return None;
    }
    Some(OsString::from_wide(&buf[..len as usize]).into())
}
fn pid(hwnd: Handle) -> u32 {
    let mut value = 0;
    unsafe {
        GetWindowThreadProcessId(hwnd, &mut value);
    }
    value
}
fn session(id: u32) -> Option<u32> {
    let mut value = 0;
    (unsafe { ProcessIdToSessionId(id, &mut value) } != 0 && value > 0).then_some(value)
}
fn parent(id: u32) -> Option<Owned> {
    let me = std::process::id();
    if session(me)? != session(id)? || id == me {
        return None;
    }
    let p = Owned::new(unsafe { OpenProcess(0x101000, 0, id) })?;
    let snapshot = Owned::new(unsafe { CreateToolhelp32Snapshot(2, 0) })?;
    let mut entry: ProcessEntry = unsafe { std::mem::zeroed() };
    entry.size = size_of::<ProcessEntry>() as u32;
    let mut ok = unsafe { Process32FirstW(snapshot.0, &mut entry) };
    while ok != 0 && entry.pid != me {
        ok = unsafe { Process32NextW(snapshot.0, &mut entry) }
    }
    if ok == 0 || entry.parent != id || p.signalled(0) {
        return None;
    }
    let path = image(p.0)?;
    let name = path.file_name()?.to_str()?.to_ascii_lowercase();
    if !(name == "harten.daybreak.exe"
        || (name.starts_with("harten.daybreak-v") && name.ends_with("-win-x64.exe")))
    {
        return None;
    }
    Some(p)
}
#[repr(C)]
struct ProcessEntry {
    size: u32,
    usage: u32,
    pid: u32,
    heap: usize,
    module: u32,
    threads: u32,
    parent: u32,
    priority: i32,
    flags: u32,
    name: [u16; 260],
}
#[repr(C)]
#[derive(Default, Clone, Copy)]
struct Rect {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}
#[repr(C)]
#[derive(Default)]
struct Monitor {
    size: u32,
    screen: Rect,
    work: Rect,
    flags: u32,
}
#[repr(C)]
#[derive(Default)]
struct AppBar {
    size: u32,
    hwnd: Handle,
    callback: u32,
    edge: u32,
    rect: Rect,
    param: isize,
}

fn visible(h: Handle) -> bool {
    unsafe { IsWindowVisible(h) != 0 }
}
fn visible_height(height: i32, mark: isize, visible: i32) -> bool {
    height >= 20 && visible >= 20 || mark >= 4 && mark == height as isize && visible >= height
}
fn usable(h: Handle, screen: Rect) -> bool {
    let prop = wide("Harten.Daybreak.AutoHideGrip");
    for _ in 0..2 {
        let mut r = Rect::default();
        if unsafe { GetWindowRect(h, &mut r) } == 0
            || r.right.min(screen.right) - r.left.max(screen.left) < 120
        {
            return false;
        }
        let shown = r.bottom.min(screen.bottom) - r.top.max(screen.top);
        if visible_height(
            r.bottom - r.top,
            unsafe { GetPropW(h, prop.as_ptr()) },
            shown,
        ) {
            return true;
        }
    }
    false
}
fn covered(link: &Link, parent: u32) -> Option<Vec<Handle>> {
    let mut screens = vec![];
    for (i, h) in link.bars()?.into_iter().enumerate() {
        let m = unsafe { MonitorFromWindow(h, 0) };
        let mut info = Monitor {
            size: size_of::<Monitor>() as u32,
            ..Default::default()
        };
        if m == 0
            || unsafe { GetMonitorInfoW(m, &mut info) } == 0
            || (info.flags & 1 != 0) != (i == 0)
            || pid(h) != parent
            || !visible(h)
            || unsafe { IsIconic(h) } != 0
            || !usable(h, info.screen)
            || dwm_cloak(h)
        {
            if i == 0 {
                return None;
            }
        } else {
            screens.push(m)
        }
    }
    Some(screens)
}
fn windows(owner: u32, secondary: bool) -> Vec<Handle> {
    let class = wide(if secondary {
        "Shell_SecondaryTrayWnd"
    } else {
        "Shell_TrayWnd"
    });
    let mut last = 0;
    let mut result = vec![];
    for _ in 0..128 {
        let h = unsafe { FindWindowExW(0, last, class.as_ptr(), std::ptr::null()) };
        if h == 0 || h == last {
            break;
        }
        if owner != 0 && pid(h) == owner {
            result.push(h)
        }
        last = h;
    }
    result
}
fn shell() -> Option<(u32, Handle)> {
    let id = pid(unsafe { GetShellWindow() });
    if id == 0 {
        return None;
    }
    let h = *windows(id, false).first()?;
    Some((id, h))
}
fn explorer_owner(id: u32) -> bool {
    // A live kernel handle binds the cached identity to this process lifetime.
    // Do not reopen Explorer and allocate a path buffer on every 120 ms tick.
    static OWNER: std::sync::Mutex<Option<(u32, Owned)>> = std::sync::Mutex::new(None);
    let Ok(mut cache) = OWNER.lock() else {
        return false;
    };
    if cache
        .as_ref()
        .is_some_and(|(pid, p)| *pid == id && !p.signalled(0))
    {
        return true;
    }
    let Some(p) = Owned::new(unsafe { OpenProcess(0x101000, 0, id) }) else {
        return false;
    };
    let Some(path) = image(p.0) else { return false };
    let Some(expected) = explorer() else {
        return false;
    };
    let valid = session(id).is_some()
        && session(id) == session(std::process::id())
        && path.as_os_str().eq_ignore_ascii_case(expected.as_os_str())
        && !p.signalled(0);
    if valid {
        *cache = Some((id, p));
    }
    valid
}
fn auto(set: Option<bool>) -> Option<bool> {
    let (owner, h) = shell()?;
    if !explorer_owner(owner) {
        return None;
    }
    let mut data = AppBar {
        size: size_of::<AppBar>() as u32,
        hwnd: h,
        ..Default::default()
    };
    if set.is_none()
        && !visible(h)
        && unsafe { SHAppBarMessage(4, &mut data) } & 1 != 0
        && shell() == Some((owner, h))
    {
        return Some(true);
    }
    if unsafe { SHAppBarMessage(5, &mut data) } == 0
        || data.rect.right <= data.rect.left
        || data.rect.bottom <= data.rect.top
    {
        return None;
    }
    let flags = unsafe { SHAppBarMessage(4, &mut data) };
    if data.hwnd != h || shell() != Some((owner, h)) {
        return None;
    }
    let enabled = flags & 1 != 0;
    if let Some(wanted) = set {
        if enabled != wanted {
            data.param = if wanted { flags | 1 } else { flags & !1 } as isize;
            unsafe {
                SHAppBarMessage(10, &mut data);
            }
            return auto(None);
        }
    }
    Some(enabled)
}
fn set_visible(h: Handle, show: bool, owner: u32) -> bool {
    if visible(h) == show {
        return true;
    }
    if pid(h) != owner || pid(unsafe { GetShellWindow() }) != owner {
        return false;
    }
    if unsafe { ShowWindowAsync(h, if show { 4 } else { 0 }) } == 0 && !show {
        return false;
    }
    for _ in 0..25 {
        if visible(h) == show {
            return true;
        }
        sleep(10)
    }
    visible(h) == show
}
fn restore_one(h: Handle) -> bool {
    if h == 0 || visible(h) {
        return true;
    }
    let Some((id, main)) = shell() else {
        return unsafe { IsWindow(h) } == 0;
    };
    if h != main && !windows(id, true).contains(&h) {
        return true;
    }
    explorer_owner(id) && set_visible(h, true, id)
}
fn reconcile(link: &Link, parent: u32) -> bool {
    let Some(screens) = covered(link, parent) else {
        return false;
    };
    let Some((owner, primary)) = shell() else {
        return false;
    };
    if !explorer_owner(owner) {
        return false;
    }
    let mut wanted = vec![primary];
    wanted.extend(
        windows(owner, true)
            .into_iter()
            .filter(|h| screens.contains(&unsafe { MonitorFromWindow(*h, 2) })),
    );
    if wanted.len() > MAX {
        return false;
    }
    for tracked in &link.hidden {
        let h = tracked.load(SeqCst) as Handle;
        if h == 0 {
            continue;
        }
        if let Some(index) = wanted.iter().position(|v| *v == h) {
            wanted.swap_remove(index);
            if !set_visible(h, false, owner) {
                return false;
            }
        } else {
            if !restore_one(h) {
                return false;
            }
            tracked.store(0, SeqCst)
        }
    }
    for h in wanted {
        if !visible(h) {
            if h == primary {
                return false;
            }
            continue;
        }
        let Some(slot) = link.hidden.iter().find(|slot| slot.load(SeqCst) == 0) else {
            return false;
        };
        slot.store(h as i64, SeqCst);
        if !set_visible(h, false, owner) {
            return false;
        }
    }
    true
}
fn emergency() -> bool {
    let mut msg = Message::default();
    while unsafe { PeekMessageW(&mut msg, 0, 0x312, 0x312, 1) } != 0 {
        if msg.message == 0x12 || msg.w == RESCUE as usize {
            return true;
        }
    }
    false
}
fn supervise(link: &Link, id: u32, p: &Owned, root: &Path) -> i32 {
    let record = root.join("taskbar-restore.json");
    for _ in 0..50 {
        if link.child.load(SeqCst) != 0 {
            break;
        }
        sleep(10)
    }
    if link.child.load(SeqCst) as u32 != std::process::id() || link.stale() || p.signalled(0) {
        return 20;
    }
    if covered(link, id).is_none()
        || !shell().is_some_and(|(pid, h)| visible(h) && explorer_owner(pid))
    {
        return 22;
    }
    if unsafe { RegisterHotKey(0, RESCUE, 0x4007, 0x7a) } == 0 {
        return 21;
    }
    let mut owned = false;
    let code = (|| {
        if !matches!(record.try_exists(), Ok(false)) {
            return 23;
        }
        match auto(None) {
            None => return 23,
            Some(true) => {}
            Some(false) => {
                let Ok(mut f) = fs::File::create_new(&record) else {
                    return 23;
                };
                if f.write_all(RECORD).and_then(|_| f.sync_all()).is_err() {
                    return 23;
                }
                drop(f);
                owned = true;
                link.managed.store(1, SeqCst);
                if auto(Some(true)) != Some(true) {
                    return 23;
                }
            }
        }
        if link.stale() || p.signalled(0) {
            return 20;
        }
        if !reconcile(link, id) {
            return 24;
        }
        link.state.store(1, SeqCst);
        while !p.signalled(120) && !link.stale() && !emergency() {
            if !reconcile(link, id) {
                return 24;
            }
        }
        0
    })();
    link.state.store(2, SeqCst);
    unsafe {
        UnregisterHotKey(0, RESCUE);
    }
    let mut ok = true;
    for slot in &link.hidden {
        ok &= restore_one(slot.load(SeqCst) as Handle)
    }
    for _ in 0..30 {
        if windows(id, false).is_empty() {
            break;
        }
        sleep(50)
    }
    if owned {
        ok &= trusted_file(&record, RECORD)
            && auto(Some(false)) == Some(false)
            && trusted_file(&record, RECORD)
            && fs::remove_file(record).is_ok();
    }
    if ok {
        link.state.store(3, SeqCst)
    }
    if p.signalled(0) && windows(id, false).is_empty() {
        let message = unsafe { RegisterWindowMessageW(wide("TaskbarCreated").as_ptr()) };
        if message != 0 {
            unsafe {
                PostMessageW(0xffff, message, 0, 0);
            }
        }
    }
    code
}
fn run() -> Option<i32> {
    let mut a = env::args_os().skip(1);
    if a.next()? != "--taskbar-guard" {
        return None;
    }
    let token = a.next()?.into_string().ok()?;
    let id = a.next()?.into_string().ok()?.parse::<u32>().ok()?;
    if a.next().is_some() || token.len() != 32 || !token.bytes().all(|c| c.is_ascii_hexdigit()) {
        return None;
    }
    let owner = parent(id)?;
    let root = owner_folder()?;
    if !trusted_file(&root.join("taskbar-guard.pending"), token.as_bytes()) {
        return None;
    }
    let name = wide(format!(r"Local\Harten.Daybreak.Taskbar.{token}"));
    let mapping = Owned::new(unsafe { OpenFileMappingW(6, 0, name.as_ptr()) })?;
    let addr = unsafe { MapViewOfFile(mapping.0, 6, 0, 0, size_of::<Link>()) };
    if addr.is_null() {
        return None;
    }
    // Mapping is page-aligned and lives through the complete restore.
    let result = supervise(unsafe { &*addr }, id, &owner, &root);
    unsafe {
        UnmapViewOfFile(addr);
    }
    Some(result)
}
fn main() {
    unsafe {
        SetProcessDPIAware();
    }
    std::process::exit(run().unwrap_or(20))
}

#[link(name = "kernel32")]
extern "system" {
    fn OpenProcess(access: u32, inherit: i32, id: u32) -> Handle;
    fn ProcessIdToSessionId(pid: u32, session: *mut u32) -> i32;
    fn QueryFullProcessImageNameW(h: Handle, flags: u32, path: *mut u16, size: *mut u32) -> i32;
    fn CreateToolhelp32Snapshot(flags: u32, process: u32) -> Handle;
    fn Process32FirstW(h: Handle, e: *mut ProcessEntry) -> i32;
    fn Process32NextW(h: Handle, e: *mut ProcessEntry) -> i32;
    fn OpenFileMappingW(access: u32, inherit: i32, name: *const u16) -> Handle;
    fn MapViewOfFile(h: Handle, access: u32, hi: u32, lo: u32, len: usize) -> *mut Link;
    fn UnmapViewOfFile(addr: *mut Link) -> i32;
}
#[link(name = "user32")]
extern "system" {
    fn GetWindowThreadProcessId(h: Handle, pid: *mut u32) -> u32;
    fn MonitorFromWindow(h: Handle, flags: u32) -> Handle;
    fn GetMonitorInfoW(h: Handle, info: *mut Monitor) -> i32;
    fn GetWindowRect(h: Handle, r: *mut Rect) -> i32;
    fn GetPropW(h: Handle, name: *const u16) -> Handle;
    fn IsWindowVisible(h: Handle) -> i32;
    fn IsWindow(h: Handle) -> i32;
    fn IsIconic(h: Handle) -> i32;
    fn ShowWindowAsync(h: Handle, cmd: i32) -> i32;
    fn FindWindowExW(parent: Handle, after: Handle, class: *const u16, title: *const u16)
        -> Handle;
    fn RegisterWindowMessageW(name: *const u16) -> u32;
    fn PostMessageW(h: Handle, message: u32, w: usize, l: isize) -> i32;
    fn SetProcessDPIAware() -> i32;
}
#[link(name = "shell32")]
extern "system" {
    fn SHAppBarMessage(msg: u32, data: *mut AppBar) -> usize;
}
#[link(name = "kernel32")]
extern "system" {
    fn LoadLibraryExW(name: *const u16, file: Handle, flags: u32) -> Handle;
    fn GetProcAddress(module: Handle, symbol: *const u8) -> *const ();
}
// No application-directory search. The GNU toolchain has no dwmapi import library.
fn dwm_cloak(h: Handle) -> bool {
    type Attribute = unsafe extern "system" fn(Handle, u32, *mut i32, u32) -> i32;
    static FUNCTION: std::sync::OnceLock<Option<Attribute>> = std::sync::OnceLock::new();
    let function = FUNCTION.get_or_init(|| unsafe {
        let module = LoadLibraryExW(wide("dwmapi.dll").as_ptr(), 0, 0x800);
        if module == 0 {
            return None;
        }
        let raw = GetProcAddress(module, b"DwmGetWindowAttribute\0".as_ptr());
        if raw.is_null() {
            None
        } else {
            Some(std::mem::transmute::<*const (), Attribute>(raw))
        }
    });
    let mut value = 0;
    function.is_none_or(|call| unsafe { call(h, 14, &mut value, 4) } != 0 || value != 0)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn boundaries() {
        assert!(visible_height(6, 6, 6) && visible_height(52, 0, 50));
        assert!(!visible_height(8, 0, 8) && !visible_height(6, 6, 5));
        assert!(
            expired(9000, 1000) && expired(9000, 0) && expired(9000, 9001) && !expired(9000, 1001)
        );
    }
    #[test]
    fn layout() {
        assert_eq!(size_of::<ProcessEntry>(), 568);
        assert_eq!(size_of::<AppBar>(), 48);
        assert_eq!(size_of::<Message>(), 48);
        let data: Link = unsafe { std::mem::zeroed() };
        assert_eq!(data.bars(), None);
        data.bars[1][0].store(2, SeqCst);
        data.bars[1][1].store(340, SeqCst);
        data.bars[1][2].store(340, SeqCst);
        data.generation.store(1, SeqCst);
        assert_eq!(data.bars(), None);
        data.bars[1][2].store(341, SeqCst);
        assert_eq!(data.bars(), Some(vec![340, 341]));
    }
}
