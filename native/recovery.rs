//! Shared Windows primitives for the two independent recovery executables.
use std::ffi::{OsStr, OsString};
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::path::PathBuf;

pub type Handle = isize;
pub fn wide(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain(Some(0)).collect()
}
pub fn folder() -> Option<PathBuf> {
    let mut path = [0u16; 260];
    if unsafe { SHGetFolderPathW(0, 0x1c, 0, 0, path.as_mut_ptr()) } != 0 {
        return None;
    }
    let end = path.iter().position(|v| *v == 0)?;
    let dir = PathBuf::from(OsString::from_wide(&path[..end]));
    dir.is_absolute()
        .then(|| dir.join("Harten").join("Daybreak"))
}
pub fn explorer() -> Option<PathBuf> {
    let mut path = [0u16; 260];
    let n = unsafe { GetWindowsDirectoryW(path.as_mut_ptr(), 260) } as usize;
    if n == 0 || n >= path.len() {
        return None;
    }
    Some(PathBuf::from(OsString::from_wide(&path[..n])).join("explorer.exe"))
}
pub fn now() -> u64 {
    let mut time = 0;
    if unsafe { QueryUnbiasedInterruptTime(&mut time) } == 0 {
        0
    } else {
        time / 10_000
    }
}
pub struct Owned(pub Handle);
impl Owned {
    pub fn new(h: Handle) -> Option<Self> {
        if h == 0 || h == -1 {
            None
        } else {
            Some(Self(h))
        }
    }
    pub fn signalled(&self, ms: u32) -> bool {
        unsafe { WaitForSingleObject(self.0, ms) != 258 }
    }
}
impl Drop for Owned {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}

#[repr(C)]
#[derive(Default)]
pub struct Message {
    pub hwnd: Handle,
    pub message: u32,
    pub w: usize,
    pub l: isize,
    pub time: u32,
    pub x: i32,
    pub y: i32,
    pub private: u32,
}
#[link(name = "kernel32")]
extern "system" {
    fn GetWindowsDirectoryW(buf: *mut u16, n: u32) -> u32;
    fn QueryUnbiasedInterruptTime(t: *mut u64) -> i32;
    fn WaitForSingleObject(h: Handle, time: u32) -> u32;
    fn CloseHandle(h: Handle) -> i32;
}
#[link(name = "shell32")]
extern "system" {
    fn SHGetFolderPathW(
        hwnd: Handle,
        folder: i32,
        token: Handle,
        flags: u32,
        path: *mut u16,
    ) -> i32;
}
#[link(name = "user32")]
extern "system" {
    pub fn GetShellWindow() -> Handle;
    pub fn RegisterHotKey(hwnd: Handle, id: i32, mods: u32, key: u32) -> i32;
    pub fn UnregisterHotKey(hwnd: Handle, id: i32) -> i32;
    pub fn PeekMessageW(msg: *mut Message, hwnd: Handle, min: u32, max: u32, remove: u32) -> i32;
}
