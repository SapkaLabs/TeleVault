use std::{
    cell::Cell,
    ffi::OsString,
    io,
    mem::zeroed,
    os::windows::ffi::OsStringExt,
    path::PathBuf,
    ptr::{null, null_mut},
    sync::{Arc, Mutex},
};

use tokio::sync::{mpsc, oneshot};
use windows_sys::Win32::{
    Foundation::{HINSTANCE, HWND, LPARAM, LRESULT, WPARAM},
    Graphics::Gdi::{COLOR_WINDOW, DEFAULT_GUI_FONT, GetStockObject, UpdateWindow},
    System::{
        Com::{COINIT_APARTMENTTHREADED, CoInitializeEx, CoTaskMemFree, CoUninitialize},
        LibraryLoader::GetModuleHandleW,
        SystemServices::SS_NOPREFIX,
    },
    UI::{
        Input::KeyboardAndMouse::{EnableWindow, SetActiveWindow, SetFocus},
        Shell::{
            BIF_EDITBOX, BIF_NEWDIALOGSTYLE, BIF_RETURNONLYFSDIRS, BROWSEINFOW, SHBrowseForFolderW,
            SHGetPathFromIDListEx,
        },
        WindowsAndMessaging::*,
    },
};

use super::{
    LaunchError,
    security::wide,
    storage::recovery::{MoveProgress, Proposal},
};

mod end_session;
mod tray;

use end_session::EndSession;

const UPDATE: u32 = WM_APP + 1;
const ACTIVATE: u32 = WM_APP + 2;
const FINISH: u32 = WM_APP + 3;
const CONFIRM_MOVE: u32 = WM_APP + 5;
const OPEN_BROWSER: u16 = 101;
const ICON_RESOURCE: usize = 101;
const SERVICE_CONTROL: u16 = 102;
const SETTINGS: u16 = 103;
const CHANGE_FOLDER: u16 = 104;
const PROGRESS_CLASS: &str = "TeleVaultArchiveProgress";
const CONTROL_HEIGHT: i32 = 224;
const SETTINGS_HEIGHT: i32 = 346;

pub(super) enum Command {
    Activate,
    OpenBrowser,
    Start,
    Stop,
    Exit,
    FolderChosen(PathBuf),
    MoveConfirmed(PathBuf),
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

#[derive(Default)]
struct ArchiveFolder {
    path: Option<PathBuf>,
    confirmation: Option<Result<(Proposal, bool), LaunchError>>,
    progress: Option<String>,
}

pub(super) struct Desktop {
    window: usize,
    view: Arc<Mutex<View>>,
    folder: Arc<Mutex<ArchiveFolder>>,
    end_session: Arc<EndSession>,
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
        let folder = Arc::new(Mutex::new(ArchiveFolder::default()));
        let thread_folder = Arc::clone(&folder);
        let end_session = Arc::new(EndSession::default());
        let thread_end_session = Arc::clone(&end_session);
        std::thread::Builder::new()
            .name("televault-window".into())
            .spawn(move || {
                let result = message_loop(
                    thread_view,
                    thread_folder,
                    thread_end_session,
                    commands,
                    created,
                );
                let _ = done.send(result);
            })?;
        match ready.await {
            Ok(window) => Ok(Self {
                window,
                view,
                folder,
                end_session,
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

    pub fn end_session(&self) -> Arc<EndSession> {
        Arc::clone(&self.end_session)
    }

    pub fn set_archive_folder(&self, path: Option<PathBuf>) {
        self.folder.lock().expect("archive folder lock").path = path;
        self.post(UPDATE);
    }

    pub fn confirm_move(&self, proposal: Result<Proposal, LaunchError>, running: bool) {
        self.folder
            .lock()
            .expect("archive folder lock")
            .confirmation = Some(proposal.map(|proposal| (proposal, running)));
        self.post(CONFIRM_MOVE);
    }

    pub fn stop_for_move(&self) {
        self.set_progress("Stopping the TeleVault service…".into());
    }

    pub fn show_move_progress(&self, progress: MoveProgress) {
        self.set_progress(match progress {
            MoveProgress::Preparing => "Preparing the archive copy…".into(),
            MoveProgress::Copying(bytes) => {
                format!("Copying the archive… {} MiB written", bytes / (1024 * 1024))
            }
            MoveProgress::Verifying => "Verifying the archive copy…".into(),
            MoveProgress::Switching => "Selecting the verified archive folder…".into(),
        });
    }

    pub fn finish_move(&self) {
        self.folder.lock().expect("archive folder lock").progress = None;
        self.post(UPDATE);
    }

    fn set_progress(&self, detail: String) {
        self.folder.lock().expect("archive folder lock").progress = Some(detail);
        self.post(UPDATE);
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
    folder: Arc<Mutex<ArchiveFolder>>,
    end_session: Arc<EndSession>,
    settings: Settings,
    progress: Cell<Option<ProgressDialog>>,
    choosing_folder: Cell<bool>,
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
    folder: Arc<Mutex<ArchiveFolder>>,
    end_session: Arc<EndSession>,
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
    let progress_class_name = wide(PROGRESS_CLASS);
    let progress_class = WNDCLASSEXW {
        lpfnWndProc: Some(progress_proc),
        lpszClassName: progress_class_name.as_ptr(),
        ..class
    };
    if unsafe { RegisterClassExW(&progress_class) } == 0 {
        let error = io::Error::last_os_error();
        unsafe { UnregisterClassW(class_name.as_ptr(), instance) };
        return Err(error);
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
            CONTROL_HEIGHT,
            null_mut(),
            null_mut(),
            instance,
            null(),
        )
    };
    if window.is_null() {
        let error = io::Error::last_os_error();
        unsafe {
            UnregisterClassW(progress_class_name.as_ptr(), instance);
            UnregisterClassW(class_name.as_ptr(), instance);
        }
        return Err(error);
    }
    let result = run_window(
        window,
        small.0,
        view,
        folder,
        end_session,
        commands,
        created,
    );
    // The normal destruction path already clears the state pointer.
    if unsafe { IsWindow(window) } != 0 {
        unsafe { DestroyWindow(window) };
    }
    unsafe {
        UnregisterClassW(progress_class_name.as_ptr(), instance);
        UnregisterClassW(class_name.as_ptr(), instance);
    }
    result
}

fn run_window(
    window: HWND,
    small_icon: HICON,
    view: Arc<Mutex<View>>,
    folder: Arc<Mutex<ArchiveFolder>>,
    end_session: Arc<EndSession>,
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
    control(
        window,
        "BUTTON",
        "Settings",
        WS_TABSTOP | BS_PUSHBUTTON as u32,
        SETTINGS,
        [285, 124, 105, 32],
    )?;
    let state = WindowState {
        commands,
        view,
        status,
        open_browser,
        tray: tray::Tray::new(window, small_icon)?,
        service_button,
        folder,
        end_session,
        settings: Settings::new(window)?,
        progress: Cell::new(None),
        choosing_folder: Cell::new(false),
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
    let folder = state.folder.lock().expect("archive folder lock");
    let path = match &folder.path {
        Some(path) => wide(path.as_os_str()),
        None => wide("No archive folder is selected"),
    };
    unsafe {
        SetWindowTextW(state.settings.path, path.as_ptr());
        EnableWindow(
            state.settings.change,
            (view.service.is_some() && folder.path.is_some() && !state.choosing_folder.get())
                .into(),
        );
    }
    let detail = folder.progress.clone();
    drop(folder);
    drop(view);
    if let Some(progress) = state.progress.get() {
        if let Some(detail) = detail {
            unsafe { SetWindowTextW(progress.detail, wide(detail).as_ptr()) };
        } else if let Some(progress) = state.progress.take() {
            progress.close();
        }
    }
}

struct Settings {
    visible: Cell<bool>,
    label: HWND,
    path: HWND,
    change: HWND,
}

impl Settings {
    fn new(window: HWND) -> io::Result<Self> {
        let settings = Self {
            visible: Cell::new(false),
            label: control(
                window,
                "STATIC",
                "Archive folder",
                SS_NOPREFIX,
                0,
                [24, 174, 452, 20],
            )?,
            path: control(
                window,
                "EDIT",
                "",
                WS_TABSTOP | WS_BORDER | ES_READONLY as u32 | ES_AUTOHSCROLL as u32,
                0,
                [24, 198, 452, 24],
            )?,
            change: control(
                window,
                "BUTTON",
                "Change folder…",
                WS_TABSTOP | BS_PUSHBUTTON as u32,
                CHANGE_FOLDER,
                [24, 238, 132, 32],
            )?,
        };
        settings.show(window, false);
        Ok(settings)
    }

    fn show(&self, window: HWND, visible: bool) {
        self.visible.set(visible);
        let (visibility, height) = if visible {
            (SW_SHOWNA, SETTINGS_HEIGHT)
        } else {
            (SW_HIDE, CONTROL_HEIGHT)
        };
        unsafe {
            SetWindowPos(
                window,
                null_mut(),
                0,
                0,
                520,
                height,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE,
            );
            for control in [self.label, self.path, self.change] {
                ShowWindow(control, visibility);
            }
        }
    }
}

#[derive(Clone, Copy)]
struct ProgressDialog {
    window: HWND,
    owner: HWND,
    detail: HWND,
}

impl ProgressDialog {
    fn open(owner: HWND) -> io::Result<Self> {
        let owner_bounds = &mut unsafe { zeroed() };
        unsafe { GetWindowRect(owner, owner_bounds) };
        let window = unsafe {
            CreateWindowExW(
                WS_EX_DLGMODALFRAME,
                wide(PROGRESS_CLASS).as_ptr(),
                wide("Moving TeleVault archive").as_ptr(),
                WS_POPUP | WS_CAPTION,
                owner_bounds.left + 32,
                owner_bounds.top + 64,
                440,
                112,
                owner,
                null_mut(),
                GetModuleHandleW(null()),
                null(),
            )
        };
        if window.is_null() {
            return Err(io::Error::last_os_error());
        }
        let detail = match control(
            window,
            "STATIC",
            "Preparing the archive move…",
            SS_NOPREFIX,
            0,
            [22, 24, 388, 46],
        ) {
            Ok(detail) => detail,
            Err(error) => {
                unsafe { DestroyWindow(window) };
                return Err(error);
            }
        };
        unsafe {
            EnableWindow(owner, 0);
            ShowWindow(window, SW_SHOW);
            SetActiveWindow(window);
            UpdateWindow(window);
        }
        Ok(Self {
            window,
            owner,
            detail,
        })
    }

    fn close(self) {
        unsafe {
            EnableWindow(self.owner, 1);
            DestroyWindow(self.window);
            SetActiveWindow(self.owner);
            SetFocus(self.owner);
        }
    }
}

unsafe extern "system" fn progress_proc(
    window: HWND,
    message: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match message {
        WM_CLOSE => 0,
        _ => unsafe { DefWindowProcW(window, message, wparam, lparam) },
    }
}

fn choose_containing_folder(owner: HWND) -> io::Result<Option<PathBuf>> {
    if unsafe { CoInitializeEx(null(), COINIT_APARTMENTTHREADED as u32) } < 0 {
        return Err(io::Error::other("Windows could not open the folder picker"));
    }
    let title = wide("Choose a folder to contain TeleVault Archive");
    let info = BROWSEINFOW {
        hwndOwner: owner,
        lpszTitle: title.as_ptr(),
        ulFlags: BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_EDITBOX,
        ..unsafe { zeroed() }
    };
    let item = unsafe { SHBrowseForFolderW(&info) };
    let result = if item.is_null() {
        Ok(None)
    } else {
        let mut file_path = vec![0; 32_768];
        let resolved = unsafe {
            SHGetPathFromIDListEx(item, file_path.as_mut_ptr(), file_path.len() as u32, 0)
        };
        unsafe { CoTaskMemFree(item.cast()) };
        if resolved == 0 {
            Err(io::Error::other("Choose an accessible local folder"))
        } else {
            let length = file_path
                .iter()
                .position(|&unit| unit == 0)
                .unwrap_or(file_path.len());
            Ok(Some(OsString::from_wide(&file_path[..length]).into()))
        }
    };
    unsafe { CoUninitialize() };
    result
}

fn show_folder_error(window: HWND, error: &impl std::fmt::Display) {
    unsafe {
        MessageBoxW(
            window,
            wide(error.to_string()).as_ptr(),
            wide("Archive folder").as_ptr(),
            MB_OK | MB_ICONERROR,
        );
    }
}

fn request_folder(window: HWND, state: &WindowState) {
    if state.choosing_folder.replace(true) {
        return;
    }
    match choose_containing_folder(window) {
        Ok(Some(path)) => {
            if state.commands.try_send(Command::FolderChosen(path)).is_ok() {
                update(state);
                return;
            }
            show_folder_error(window, &"TeleVault is busy. Try Change folder again.");
        }
        Ok(None) => {}
        Err(error) => show_folder_error(window, &error),
    }
    state.choosing_folder.set(false);
    update(state);
}

fn confirm_folder_move(window: HWND, state: &WindowState, proposal: Proposal, running: bool) {
    let shutdown = if running {
        "TeleVault will stop the browser reader, capture, backfill and downloads before it copies the archive."
    } else {
        "The TeleVault service will stay stopped while it copies the archive."
    };
    let detail = wide(format!(
        "Current folder\n{}\n\nNew folder\n{}\n\n{shutdown}\n\nTeleVault keeps the source. Select Start after the move to bring the service online.",
        proposal.source.display(),
        proposal.destination.display(),
    ));
    let choice = unsafe {
        MessageBoxW(
            window,
            detail.as_ptr(),
            wide("Move the TeleVault archive?").as_ptr(),
            MB_OKCANCEL | MB_ICONWARNING | MB_DEFBUTTON2,
        )
    };
    if choice == IDOK {
        match ProgressDialog::open(window) {
            Ok(progress) => {
                state.folder.lock().expect("archive folder lock").progress =
                    Some("Preparing the archive move…".into());
                state.progress.set(Some(progress));
                if state
                    .commands
                    .try_send(Command::MoveConfirmed(proposal.destination))
                    .is_err()
                {
                    state.folder.lock().expect("archive folder lock").progress = None;
                    update(state);
                    show_folder_error(window, &"TeleVault is busy. Try Change folder again.");
                }
            }
            Err(error) => show_folder_error(window, &error),
        }
    }
    state.choosing_folder.set(false);
    update(state);
}

fn restore(window: HWND) {
    unsafe {
        ShowWindow(window, SW_RESTORE);
        if SetForegroundWindow(window) == 0 {
            FlashWindow(window, 1);
        }
    }
}

fn activate(window: HWND, state: &WindowState) {
    if let Some(progress) = state.progress.get() {
        restore(progress.window);
    } else {
        restore(unsafe { GetLastActivePopup(window) });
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
        (WM_QUERYENDSESSION, _) => return 1,
        (WM_ENDSESSION, _) => {
            if command != 0
                && let Some(state) = state
            {
                state.end_session.commit_and_wait();
                state.tray.remove();
            }
        }
        (
            ACTIVATE | CONFIRM_MOVE | tray::CALLBACK | WM_COMMAND | WM_CLOSE | WM_SYSCOMMAND,
            Some(state),
        ) if state.end_session.committed() => {}
        (UPDATE, Some(state)) => update(state),
        (ACTIVATE, Some(state)) => activate(window, state),
        (CONFIRM_MOVE, Some(state)) => {
            let confirmation = state
                .folder
                .lock()
                .expect("archive folder lock")
                .confirmation
                .take();
            match confirmation {
                Some(Ok((proposal, running))) => {
                    confirm_folder_move(window, state, proposal, running)
                }
                failure => {
                    if let Some(Err(error)) = failure {
                        show_folder_error(window, &error);
                    }
                    state.choosing_folder.set(false);
                    update(state);
                }
            }
        }
        (tray::CALLBACK, Some(state)) => match state.tray.notification(command, argument) {
            Some(tray::Action::Restore) => activate(window, state),
            Some(tray::Action::Exit) if state.progress.get().is_none() => {
                let _ = state.commands.try_send(Command::Exit);
            }
            _ => {}
        },
        (_, Some(state)) if state.tray.is_taskbar_created(message) => {
            if !state.tray.register() {
                activate(window, state);
            }
        }
        (WM_COMMAND | WM_CLOSE, Some(state)) if state.progress.get().is_some() => {}
        (WM_SYSCOMMAND, Some(state)) if state.progress.get().is_some() => {}
        (WM_COMMAND, Some(state)) if command == SETTINGS as usize && argument != 0 => {
            state.settings.show(window, !state.settings.visible.get());
        }
        (WM_COMMAND, Some(state)) if command == CHANGE_FOLDER as usize && argument != 0 => {
            request_folder(window, state);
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
