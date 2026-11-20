use std::{
    io,
    mem::zeroed,
    ptr::{null, null_mut},
    sync::{Arc, Mutex},
};

use tokio::sync::{mpsc, oneshot};
use windows_sys::Win32::{
    Foundation::{HINSTANCE, HWND, LPARAM, LRESULT, WPARAM},
    Graphics::Gdi::{COLOR_WINDOW, DEFAULT_GUI_FONT, GetStockObject},
    System::{LibraryLoader::GetModuleHandleW, SystemServices::SS_NOPREFIX},
    UI::{Input::KeyboardAndMouse::EnableWindow, WindowsAndMessaging::*},
};

use super::security::wide;

mod tray;

const UPDATE: u32 = WM_APP + 1;
const ACTIVATE: u32 = WM_APP + 2;
const FINISH: u32 = WM_APP + 3;
const OPEN_BROWSER: u16 = 101;
const ICON_RESOURCE: usize = 101;
const SERVICE_CONTROL: u16 = 102;

pub(super) enum Command {
    Activate,
    OpenBrowser,
    Start,
    Stop,
    Exit,
}

#[derive(Clone, Copy)]
pub(super) enum ServiceControl {
    Start,
    Stop,
}

pub(super) struct View {
    pub status: String,
    pub open_browser: bool,
    pub service: Option<ServiceControl>,
}

pub(super) struct Desktop {
    window: usize,
    view: Arc<Mutex<View>>,
    stopped: oneshot::Receiver<io::Result<()>>,
}

impl Desktop {
    pub async fn open(commands: mpsc::Sender<Command>) -> io::Result<Self> {
        let (created, ready) = oneshot::channel();
        let (done, stopped) = oneshot::channel();
        let view = Arc::new(Mutex::new(View {
            status: "Starting TeleVault…".into(),
            open_browser: false,
            service: None,
        }));
        let thread_view = Arc::clone(&view);
        std::thread::Builder::new()
            .name("televault-window".into())
            .spawn(move || {
                let result = message_loop(thread_view, commands, created);
                let _ = done.send(result);
            })?;
        match ready.await {
            Ok(window) => Ok(Self {
                window,
                view,
                stopped,
            }),
            Err(_) => match stopped.await {
                Ok(Err(error)) => Err(error),
                _ => Err(io::Error::other("The TeleVault window did not start")),
            },
        }
    }

    pub fn show(&self, view: View) {
        *self.view.lock().expect("desktop view lock") = view;
        self.post(UPDATE);
    }

    pub fn activate(&self) {
        self.post(ACTIVATE);
    }

    pub async fn closed(&mut self) -> io::Result<()> {
        (&mut self.stopped).await.map_err(io::Error::other)?
    }

    pub async fn finish(mut self) -> io::Result<()> {
        self.post(FINISH);
        self.closed().await
    }

    fn post(&self, message: u32) {
        // HWNDs can be used to post messages across threads. Only the window thread owns controls.
        unsafe { PostMessageW(self.window as HWND, message, 0, 0) };
    }
}

struct WindowState {
    commands: mpsc::Sender<Command>,
    view: Arc<Mutex<View>>,
    status: HWND,
    open_browser: HWND,
    tray: tray::Tray,
    service_button: HWND,
}

struct Icon(HICON);

impl Icon {
    fn load(instance: HINSTANCE, width_metric: i32, height_metric: i32) -> io::Result<Self> {
        let icon = unsafe {
            LoadImageW(
                instance,
                ICON_RESOURCE as *const u16,
                IMAGE_ICON,
                GetSystemMetrics(width_metric),
                GetSystemMetrics(height_metric),
                0,
            )
        };
        if icon.is_null() {
            return Err(io::Error::last_os_error());
        }
        Ok(Self(icon.cast()))
    }
}

impl Drop for Icon {
    fn drop(&mut self) {
        unsafe { DestroyIcon(self.0) };
    }
}

fn message_loop(
    view: Arc<Mutex<View>>,
    commands: mpsc::Sender<Command>,
    created: oneshot::Sender<usize>,
) -> io::Result<()> {
    let instance = unsafe { GetModuleHandleW(null()) };
    let class_name = wide("TeleVaultControlWindow");
    let large = Icon::load(instance, SM_CXICON, SM_CYICON)?;
    let small = Icon::load(instance, SM_CXSMICON, SM_CYSMICON)?;
    let class = WNDCLASSEXW {
        cbSize: size_of::<WNDCLASSEXW>() as u32,
        lpfnWndProc: Some(window_proc),
        hInstance: instance,
        hIcon: large.0,
        hIconSm: small.0,
        hCursor: unsafe { LoadCursorW(null_mut(), IDC_ARROW) },
        hbrBackground: (COLOR_WINDOW + 1) as _,
        lpszClassName: class_name.as_ptr(),
        ..unsafe { zeroed() }
    };
    if unsafe { RegisterClassExW(&class) } == 0 {
        return Err(io::Error::last_os_error());
    }
    let title = wide("TeleVault");
    let style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    let window = unsafe {
        CreateWindowExW(
            WS_EX_CONTROLPARENT,
            class_name.as_ptr(),
            title.as_ptr(),
            style,
            CW_USEDEFAULT,
            CW_USEDEFAULT,
            520,
            224,
            null_mut(),
            null_mut(),
            instance,
            null(),
        )
    };
    if window.is_null() {
        let error = io::Error::last_os_error();
        unsafe { UnregisterClassW(class_name.as_ptr(), instance) };
        return Err(error);
    }
    let result = run_window(window, small.0, view, commands, created);
    // The normal destruction path already clears the state pointer.
    if unsafe { IsWindow(window) } != 0 {
        unsafe { DestroyWindow(window) };
    }
    unsafe { UnregisterClassW(class_name.as_ptr(), instance) };
    result
}

fn run_window(
    window: HWND,
    small_icon: HICON,
    view: Arc<Mutex<View>>,
    commands: mpsc::Sender<Command>,
    created: oneshot::Sender<usize>,
) -> io::Result<()> {
    let status = control(window, "STATIC", "", SS_NOPREFIX, 0, [24, 23, 452, 93])?;
    let open_browser = control(
        window,
        "BUTTON",
        "Open browser",
        WS_TABSTOP | BS_PUSHBUTTON as u32,
        OPEN_BROWSER,
        [24, 124, 132, 32],
    )?;
    let service_button = control(
        window,
        "BUTTON",
        "Start",
        WS_TABSTOP | BS_PUSHBUTTON as u32,
        SERVICE_CONTROL,
        [168, 124, 105, 32],
    )?;
    let state = WindowState {
        commands,
        view,
        status,
        open_browser,
        tray: tray::Tray::new(window, small_icon)?,
        service_button,
    };
    update(&state);
    unsafe {
        SetWindowLongPtrW(window, GWLP_USERDATA, (&raw const state) as isize);
        ShowWindow(window, SW_SHOWNORMAL);
    }
    if created.send(window as usize).is_err() {
        unsafe { SetWindowLongPtrW(window, GWLP_USERDATA, 0) };
        return Ok(());
    }
    let mut message = unsafe { zeroed() };
    loop {
        match unsafe { GetMessageW(&mut message, null_mut(), 0, 0) } {
            -1 => {
                let error = io::Error::last_os_error();
                unsafe { SetWindowLongPtrW(window, GWLP_USERDATA, 0) };
                return Err(error);
            }
            0 => {
                unsafe { SetWindowLongPtrW(window, GWLP_USERDATA, 0) };
                return Ok(());
            }
            _ => unsafe {
                if IsDialogMessageW(window, &message) == 0 {
                    TranslateMessage(&message);
                    DispatchMessageW(&message);
                }
            },
        }
    }
}

fn control(
    parent: HWND,
    class: &str,
    text: &str,
    style: u32,
    id: u16,
    [left, top, width, height]: [i32; 4],
) -> io::Result<HWND> {
    let class = wide(class);
    let text = wide(text);
    let window = unsafe {
        CreateWindowExW(
            0,
            class.as_ptr(),
            text.as_ptr(),
            WS_CHILD | WS_VISIBLE | style,
            left,
            top,
            width,
            height,
            parent,
            id as usize as _,
            GetModuleHandleW(null()),
            null(),
        )
    };
    if window.is_null() {
        return Err(io::Error::last_os_error());
    }
    let font = unsafe { GetStockObject(DEFAULT_GUI_FONT) };
    unsafe { SendMessageW(window, WM_SETFONT, font as usize, 1) };
    Ok(window)
}

fn update(state: &WindowState) {
    let view = state.view.lock().expect("desktop view lock");
    let text = wide(&view.status);
    let service_text = match view.service {
        Some(ServiceControl::Start) => Some(wide("Start")),
        Some(ServiceControl::Stop) => Some(wide("Stop")),
        None => None,
    };
    unsafe {
        SetWindowTextW(state.status, text.as_ptr());
        EnableWindow(state.open_browser, view.open_browser.into());
        if let Some(text) = service_text {
            SetWindowTextW(state.service_button, text.as_ptr());
        }
        EnableWindow(state.service_button, view.service.is_some().into());
    }
}

fn restore(window: HWND) {
    unsafe {
        ShowWindow(window, SW_RESTORE);
        if SetForegroundWindow(window) == 0 {
            FlashWindow(window, 1);
        }
    }
}

fn hide(window: HWND, tray: &tray::Tray) {
    if tray.available() {
        unsafe { ShowWindow(window, SW_HIDE) };
    }
}

fn confirm_stop(window: HWND) -> bool {
    let title = wide("Stop the TeleVault service?");
    let message = wide(
        "The browser reader, capture, backfill and downloads will go offline. Select Start to bring them back.",
    );
    let choice = unsafe {
        MessageBoxW(
            window,
            message.as_ptr(),
            title.as_ptr(),
            MB_OKCANCEL | MB_ICONWARNING | MB_DEFBUTTON2,
        )
    };
    choice == IDOK
}

unsafe extern "system" fn window_proc(
    window: HWND,
    message: u32,
    command: WPARAM,
    argument: LPARAM,
) -> LRESULT {
    let state =
        unsafe { (GetWindowLongPtrW(window, GWLP_USERDATA) as *const WindowState).as_ref() };
    match (message, state) {
        (UPDATE, Some(state)) => update(state),
        (ACTIVATE, _) => restore(window),
        (tray::CALLBACK, Some(state)) => match state.tray.notification(command, argument) {
            Some(tray::Action::Restore) => restore(window),
            Some(tray::Action::Exit) => {
                let _ = state.commands.try_send(Command::Exit);
            }
            None => {}
        },
        (_, Some(state)) if state.tray.is_taskbar_created(message) => {
            if !state.tray.register() {
                restore(window);
            }
        }
        (WM_COMMAND, Some(state)) if command == OPEN_BROWSER as usize && argument != 0 => {
            let _ = state.commands.try_send(Command::OpenBrowser);
        }
        (WM_COMMAND, Some(state)) if command == SERVICE_CONTROL as usize && argument != 0 => {
            let service = state.view.lock().expect("desktop view lock").service;
            let command = match service {
                Some(ServiceControl::Start) => Some(Command::Start),
                Some(ServiceControl::Stop) if confirm_stop(window) => Some(Command::Stop),
                _ => None,
            };
            if let Some(command) = command {
                let _ = state.commands.try_send(command);
            }
        }
        (WM_CLOSE, Some(state)) => hide(window, &state.tray),
        (WM_SYSCOMMAND, Some(state)) if command & 0xfff0 == SC_MINIMIZE as usize => {
            hide(window, &state.tray)
        }
        (FINISH, _) => unsafe {
            DestroyWindow(window);
        },
        (WM_DESTROY, _) => unsafe {
            SetWindowLongPtrW(window, GWLP_USERDATA, 0);
            if let Some(state) = state {
                state.tray.remove();
            }
            PostQuitMessage(0);
        },
        _ => return unsafe { DefWindowProcW(window, message, command, argument) },
    }
    0
}
