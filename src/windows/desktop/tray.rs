use std::{cell::Cell, io, mem::size_of, ptr::null_mut};

use windows_sys::Win32::{
    Foundation::{HWND, LPARAM, POINT, WPARAM},
    UI::{Shell::*, WindowsAndMessaging::*},
};

use crate::windows::security::wide;

pub(super) const CALLBACK: u32 = WM_APP + 4;
const ICON_ID: u16 = 1;
const NIN_KEYSELECT: u32 = NIN_SELECT | NINF_KEY;
const OPEN: u32 = 1;
const EXIT: u32 = 2;

pub(super) enum Action {
    Restore,
    Exit,
}

pub(super) struct Tray {
    icon: NOTIFYICONDATAW,
    taskbar_created: u32,
    registered: Cell<bool>,
}

impl Tray {
    pub fn new(window: HWND) -> io::Result<Self> {
        let message = wide("TaskbarCreated");
        let taskbar_created = unsafe { RegisterWindowMessageW(message.as_ptr()) };
        let image = unsafe { LoadIconW(null_mut(), IDI_APPLICATION) };
        if taskbar_created == 0 || image.is_null() {
            return Err(io::Error::last_os_error());
        }
        let mut icon = NOTIFYICONDATAW {
            cbSize: size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: window,
            uID: ICON_ID as u32,
            uFlags: NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage: CALLBACK,
            hIcon: image,
            ..Default::default()
        };
        let label = wide("TeleVault");
        icon.szTip[..label.len()].copy_from_slice(&label);
        icon.Anonymous.uVersion = NOTIFYICON_VERSION_4;
        let tray = Self {
            icon,
            taskbar_created,
            registered: Cell::new(false),
        };
        tray.register();
        Ok(tray)
    }

    pub fn available(&self) -> bool {
        self.registered.get() || self.register()
    }

    pub fn is_taskbar_created(&self, message: u32) -> bool {
        message == self.taskbar_created
    }

    pub fn register(&self) -> bool {
        // Explorer discards its registrations when it restarts. A repeated broadcast updates
        // the same window and icon ID if the registration already exists.
        let available = unsafe {
            (Shell_NotifyIconW(NIM_ADD, &self.icon) != 0
                || Shell_NotifyIconW(NIM_MODIFY, &self.icon) != 0)
                && Shell_NotifyIconW(NIM_SETVERSION, &self.icon) != 0
        };
        if !available {
            unsafe { Shell_NotifyIconW(NIM_DELETE, &self.icon) };
        }
        self.registered.set(available);
        available
    }

    pub fn remove(&self) {
        if self.registered.replace(false) {
            unsafe { Shell_NotifyIconW(NIM_DELETE, &self.icon) };
        }
    }

    pub fn notification(&self, position: WPARAM, event: LPARAM) -> Option<Action> {
        if (event >> 16) as u16 != ICON_ID {
            return None;
        }
        match u32::from(event as u16) {
            NIN_SELECT | NIN_KEYSELECT | WM_LBUTTONDBLCLK => Some(Action::Restore),
            WM_CONTEXTMENU => context_menu(self.icon.hWnd, position),
            _ => None,
        }
    }
}

impl Drop for Tray {
    fn drop(&mut self) {
        self.remove();
    }
}

fn context_menu(window: HWND, position: WPARAM) -> Option<Action> {
    let menu = unsafe { CreatePopupMenu() };
    if menu.is_null() {
        return None;
    }
    let open = wide("Open TeleVault");
    let exit = wide("Exit TeleVault");
    let mut point = POINT {
        x: position as i16 as i32,
        y: (position >> 16) as i16 as i32,
    };
    let selected = unsafe {
        if point.x == -1 && point.y == -1 {
            GetCursorPos(&mut point);
        }
        AppendMenuW(menu, MF_STRING, OPEN as usize, open.as_ptr());
        AppendMenuW(menu, MF_STRING, EXIT as usize, exit.as_ptr());
        SetForegroundWindow(window);
        let selected = TrackPopupMenu(
            menu,
            TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON,
            point.x,
            point.y,
            0,
            window,
            null_mut(),
        );
        PostMessageW(window, WM_NULL, 0, 0);
        DestroyMenu(menu);
        selected
    };
    match selected as u32 {
        OPEN => Some(Action::Restore),
        EXIT => Some(Action::Exit),
        _ => None,
    }
}
