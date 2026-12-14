#![windows_subsystem = "windows"]

mod payload;
mod system_ops;

use std::ffi::c_void;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::sync::mpsc;
use std::thread;

use windows_sys::Win32::Foundation::{COLORREF, HINSTANCE, HWND, LPARAM, LRESULT, MAX_PATH, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    CreateFontW, CreateSolidBrush, DeleteObject, HFONT, HGDIOBJ,
};
use windows_sys::Win32::System::Com::{CoInitializeEx, CoTaskMemFree, COINIT_APARTMENTTHREADED};
use windows_sys::Win32::System::Console::{AttachConsole, ATTACH_PARENT_PROCESS};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Controls::{
    InitCommonControlsEx, INITCOMMONCONTROLSEX, ICC_PROGRESS_CLASS, PBM_SETPOS, PBM_SETRANGE32,
    PROGRESS_CLASSW,
};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::EnableWindow;
use windows_sys::Win32::UI::Shell::{
    BROWSEINFOW, SHBrowseForFolderW, SHGetPathFromIDListW, BIF_NEWDIALOGSTYLE, BIF_RETURNONLYFSDIRS,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetMessageW,
    GetSystemMetrics, GetWindowTextW, LoadCursorW, MessageBoxW, PostMessageW, PostQuitMessage,
    RegisterClassW, SendMessageW, SetWindowTextW, ShowWindow, TranslateMessage, BM_GETCHECK,
    BM_SETCHECK, BS_AUTOCHECKBOX, BS_DEFPUSHBUTTON, BS_PUSHBUTTON,
    ES_AUTOHSCROLL, IDC_ARROW, MB_ICONERROR, MB_OK, MSG, SM_CXSCREEN, SM_CYSCREEN,
    SW_SHOW, WM_APP, WM_COMMAND, WM_CREATE, WM_DESTROY, WM_SETFONT, WNDCLASSW, WS_BORDER,
    WS_CAPTION, WS_CHILD, WS_MINIMIZEBOX, WS_OVERLAPPED, WS_SYSMENU, WS_TABSTOP, WS_VISIBLE,
};

const BST_CHECKED_FLAG: usize = 1;
const SS_LEFT_FLAG: u32 = 0;

use payload::{extract_embedded_payload, inspect_embedded_payload, verify_embedded_7z};

#[derive(Debug, Clone)]
struct CliOptions {
    silent: bool,
    no_launch: bool,
    repair: bool,
    uninstall: bool,
    verify_payload: bool,
    help: bool,
    install_dir: PathBuf,
    apk_path: Option<PathBuf>,
}

impl CliOptions {
    fn parse() -> Self {
        let mut opts = Self {
            silent: false,
            no_launch: false,
            repair: false,
            uninstall: false,
            verify_payload: false,
            help: false,
            install_dir: system_ops::default_install_dir(),
            apk_path: None,
        };

        let args: Vec<String> = std::env::args().skip(1).collect();
        let mut i = 0;
        while i < args.len() {
            match args[i].to_ascii_lowercase().as_str() {
                "--silent" | "/s" | "-s" => opts.silent = true,
                "--no-launch" => opts.no_launch = true,
                "--repair" => opts.repair = true,
                "--uninstall" => opts.uninstall = true,
                "--verify-payload" => opts.verify_payload = true,
                "--help" | "-h" | "/?" => opts.help = true,
                "--install-dir" | "--dir" => {
                    if i + 1 < args.len() {
                        opts.install_dir = PathBuf::from(&args[i + 1]);
                        i += 1;
                    }
                }
                "--apk" => {
                    if i + 1 < args.len() {
                        opts.apk_path = Some(PathBuf::from(&args[i + 1]));
                        i += 1;
                    }
                }
                _ => {}
            }
            i += 1;
        }
        opts
    }
}

fn attach_parent_console_if_needed() {
    unsafe {
        AttachConsole(ATTACH_PARENT_PROCESS);
    }
}

fn append_setup_log(line: &str) {
    let log_path = std::env::temp_dir().join("CricZTV-Setup.log");
    if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(log_path) {
        use std::io::Write;
        let _ = writeln!(f, "{line}");
    }
}

fn run_install_pipeline<F>(
    exe_path: &Path,
    install_dir: &Path,
    explicit_apk: Option<&Path>,
    mut on_progress: F,
) -> Result<PathBuf, String>
where
    F: FnMut(&str, u32),
{
    append_setup_log(&format!("=== Install start: {} ===", install_dir.display()));
    on_progress("Inspecting system disk space and running processes...", 3);
    let free_mb = system_ops::free_disk_space_mb(install_dir)
        .map_err(|e| format!("Could not check drive space: {e}"))?;
    if free_mb < 600 {
        return Err(format!(
            "Insufficient free disk space on destination drive. Need >= 600 MB, found {free_mb} MB."
        ));
    }

    on_progress("Stopping any active CricZ TV MicroRuntime processes...", 6);
    system_ops::stop_processes_in_dir(install_dir);
    thread::sleep(std::time::Duration::from_millis(300));

    std::fs::create_dir_all(install_dir)
        .map_err(|e| format!("Failed creating install folder: {e}"))?;

    on_progress("Extracting compressed runtime engine & CricZTV.exe...", 10);
    extract_embedded_payload(exe_path, install_dir, |msg, pct| on_progress(msg, pct))
        .map_err(|e| format!("Payload extraction failed: {e}"))?;

    on_progress("Verifying original base.apk (SHA-256)...", 75);
    system_ops::provision_apk(install_dir, explicit_apk, |msg| on_progress(msg, 78))
        .map_err(|e| format!("APK verification failed: {e}"))?;

    let host_exe = install_dir.join("CricZTV.exe");
    if !host_exe.is_file() {
        return Err(format!("Expected host binary missing after extraction: {}", host_exe.display()));
    }

    on_progress("Registering Windows uninstall metadata...", 88);
    system_ops::register_uninstall_entry(install_dir, &host_exe)
        .map_err(|e| format!("Registry registration failed: {e}"))?;

    Ok(host_exe)
}

fn launch_installed_app(host_exe: &Path, install_dir: &Path) {
    let _ = Command::new(host_exe)
        .current_dir(install_dir)
        .spawn();
}

// --- Native Win32 GUI Installer ---

const ID_PATH_EDIT: usize = 101;
const ID_BROWSE_BTN: usize = 102;
const ID_DESKTOP_CHK: usize = 103;
const ID_LAUNCH_CHK: usize = 104;
const ID_INSTALL_BTN: usize = 105;
const ID_CLOSE_BTN: usize = 106;

const WM_SETUP_PROGRESS: u32 = WM_APP + 1;
const WM_SETUP_DONE: u32 = WM_APP + 2;
const WM_SETUP_ERROR: u32 = WM_APP + 3;

enum WorkerMsg {
    Progress(String, u32),
    Done(PathBuf),
    Error(String),
}

struct UiState {
    exe_path: PathBuf,
    explicit_apk: Option<PathBuf>,
    default_dir: PathBuf,
    bom_text: String,
    repair_mode: bool,
    installing: bool,
    finished: bool,
    hwnd_path: HWND,
    hwnd_browse: HWND,
    hwnd_desktop: HWND,
    hwnd_launch: HWND,
    hwnd_progress: HWND,
    hwnd_status: HWND,
    hwnd_install: HWND,
    hwnd_close: HWND,
    font_title: HFONT,
    font_body: HFONT,
    rx: Option<mpsc::Receiver<WorkerMsg>>,
}

static mut UI_STATE_PTR: *mut UiState = std::ptr::null_mut();

unsafe fn set_ctrl_font(hwnd: HWND, font: HFONT) {
    if !hwnd.is_null() && !font.is_null() {
        SendMessageW(hwnd, WM_SETFONT, font as WPARAM, 1);
    }
}

unsafe fn drain_worker_messages(hwnd: HWND) {
    if UI_STATE_PTR.is_null() {
        return;
    }
    let state = &mut *UI_STATE_PTR;
    let Some(rx) = state.rx.as_ref() else {
        return;
    };
    while let Ok(msg) = rx.try_recv() {
        match msg {
            WorkerMsg::Progress(text, pct) => {
                let w = system_ops::to_wide(&text);
                SetWindowTextW(state.hwnd_status, w.as_ptr());
                SendMessageW(state.hwnd_progress, PBM_SETPOS, pct as WPARAM, 0);
            }
            WorkerMsg::Done(host_exe) => {
                state.installing = false;
                state.finished = true;
                SendMessageW(state.hwnd_progress, PBM_SETPOS, 100, 0);
                let done_txt = system_ops::to_wide("Installation complete! CricZ TV MicroRuntime v8.1.0 is ready.");
                SetWindowTextW(state.hwnd_status, done_txt.as_ptr());
                EnableWindow(state.hwnd_close, 1);
                let launch_checked = SendMessageW(state.hwnd_launch, BM_GETCHECK, 0, 0) == BST_CHECKED_FLAG as isize;
                if launch_checked {
                    if let Some(dir) = host_exe.parent() {
                        launch_installed_app(&host_exe, dir);
                    }
                    PostQuitMessage(0);
                } else {
                    let close_txt = system_ops::to_wide("Finish");
                    SetWindowTextW(state.hwnd_close, close_txt.as_ptr());
                }
            }
            WorkerMsg::Error(err) => {
                state.installing = false;
                let err_w = system_ops::to_wide(&format!("Error: {err}"));
                SetWindowTextW(state.hwnd_status, err_w.as_ptr());
                EnableWindow(state.hwnd_install, 1);
                EnableWindow(state.hwnd_browse, 1);
                EnableWindow(state.hwnd_path, 1);
                EnableWindow(state.hwnd_close, 1);
                let title_w = system_ops::to_wide("CricZ TV Setup Error");
                MessageBoxW(hwnd, err_w.as_ptr(), title_w.as_ptr(), MB_OK | MB_ICONERROR);
            }
        }
    }
}

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_CREATE => {
            if UI_STATE_PTR.is_null() {
                return DefWindowProcW(hwnd, msg, wparam, lparam);
            }
            let state = &mut *UI_STATE_PTR;
            let hinst: HINSTANCE = GetModuleHandleW(std::ptr::null());

            let segoe = system_ops::to_wide("Segoe UI");
            state.font_title = CreateFontW(-20, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, segoe.as_ptr());
            state.font_body = CreateFontW(-14, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, segoe.as_ptr());

            let heading = if state.repair_mode {
                "CricZ TV MicroRuntime 8.1.0 — Repair / Upgrade"
            } else {
                "CricZ TV MicroRuntime 8.1.0 Setup"
            };
            let h_title = CreateWindowExW(
                0,
                system_ops::to_wide("STATIC").as_ptr(),
                system_ops::to_wide(heading).as_ptr(),
                WS_CHILD | WS_VISIBLE | SS_LEFT_FLAG,
                22, 16, 510, 28,
                hwnd, std::ptr::null_mut(), hinst, std::ptr::null(),
            );
            set_ctrl_font(h_title, state.font_title);

            let h_bom = CreateWindowExW(
                0,
                system_ops::to_wide("STATIC").as_ptr(),
                system_ops::to_wide(&state.bom_text).as_ptr(),
                WS_CHILD | WS_VISIBLE | SS_LEFT_FLAG,
                22, 50, 510, 46,
                hwnd, std::ptr::null_mut(), hinst, std::ptr::null(),
            );
            set_ctrl_font(h_bom, state.font_body);

            let h_lbl = CreateWindowExW(
                0,
                system_ops::to_wide("STATIC").as_ptr(),
                system_ops::to_wide("Install Location:").as_ptr(),
                WS_CHILD | WS_VISIBLE | SS_LEFT_FLAG,
                22, 106, 200, 20,
                hwnd, std::ptr::null_mut(), hinst, std::ptr::null(),
            );
            set_ctrl_font(h_lbl, state.font_body);

            state.hwnd_path = CreateWindowExW(
                0,
                system_ops::to_wide("EDIT").as_ptr(),
                system_ops::to_wide(&state.default_dir.to_string_lossy()).as_ptr(),
                WS_CHILD | WS_VISIBLE | WS_BORDER | WS_TABSTOP | (ES_AUTOHSCROLL as u32),
                22, 128, 412, 26,
                hwnd, ID_PATH_EDIT as *mut c_void, hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_path, state.font_body);

            state.hwnd_browse = CreateWindowExW(
                0,
                system_ops::to_wide("BUTTON").as_ptr(),
                system_ops::to_wide("Browse...").as_ptr(),
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON as u32,
                442, 128, 90, 26,
                hwnd, ID_BROWSE_BTN as *mut c_void, hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_browse, state.font_body);

            state.hwnd_desktop = CreateWindowExW(
                0,
                system_ops::to_wide("BUTTON").as_ptr(),
                system_ops::to_wide("Create Desktop & Start Menu shortcuts").as_ptr(),
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX as u32,
                22, 166, 360, 22,
                hwnd, ID_DESKTOP_CHK as *mut c_void, hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_desktop, state.font_body);
            SendMessageW(state.hwnd_desktop, BM_SETCHECK, BST_CHECKED_FLAG, 0);

            state.hwnd_launch = CreateWindowExW(
                0,
                system_ops::to_wide("BUTTON").as_ptr(),
                system_ops::to_wide("Launch CricZ TV immediately after setup").as_ptr(),
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX as u32,
                22, 192, 360, 22,
                hwnd, ID_LAUNCH_CHK as *mut c_void, hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_launch, state.font_body);
            SendMessageW(state.hwnd_launch, BM_SETCHECK, BST_CHECKED_FLAG, 0);

            state.hwnd_progress = CreateWindowExW(
                0,
                PROGRESS_CLASSW,
                std::ptr::null(),
                WS_CHILD | WS_VISIBLE,
                22, 228, 510, 18,
                hwnd, std::ptr::null_mut(), hinst, std::ptr::null(),
            );
            SendMessageW(state.hwnd_progress, PBM_SETRANGE32, 0, 100);

            state.hwnd_status = CreateWindowExW(
                0,
                system_ops::to_wide("STATIC").as_ptr(),
                system_ops::to_wide("Ready to install. Existing Data/ and System/ caches are preserved automatically on upgrade.").as_ptr(),
                WS_CHILD | WS_VISIBLE | SS_LEFT_FLAG,
                22, 254, 510, 36,
                hwnd, std::ptr::null_mut(), hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_status, state.font_body);

            state.hwnd_install = CreateWindowExW(
                0,
                system_ops::to_wide("BUTTON").as_ptr(),
                system_ops::to_wide("Install").as_ptr(),
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON as u32,
                326, 302, 100, 32,
                hwnd, ID_INSTALL_BTN as *mut c_void, hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_install, state.font_body);

            state.hwnd_close = CreateWindowExW(
                0,
                system_ops::to_wide("BUTTON").as_ptr(),
                system_ops::to_wide("Cancel").as_ptr(),
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON as u32,
                434, 302, 98, 32,
                hwnd, ID_CLOSE_BTN as *mut c_void, hinst, std::ptr::null(),
            );
            set_ctrl_font(state.hwnd_close, state.font_body);
            0
        }
        WM_COMMAND => {
            if UI_STATE_PTR.is_null() {
                return DefWindowProcW(hwnd, msg, wparam, lparam);
            }
            let state = &mut *UI_STATE_PTR;
            let cmd_id = (wparam & 0xFFFF) as usize;
            match cmd_id {
                ID_BROWSE_BTN => {
                    let title = system_ops::to_wide("Select install folder for CricZ TV MicroRuntime");
                    let mut bi: BROWSEINFOW = std::mem::zeroed();
                    bi.hwndOwner = hwnd;
                    bi.lpszTitle = title.as_ptr();
                    bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE;
                    let pidl = SHBrowseForFolderW(&mut bi);
                    if !pidl.is_null() {
                        let mut path_buf = [0u16; MAX_PATH as usize];
                        if SHGetPathFromIDListW(pidl, path_buf.as_mut_ptr()) != 0 {
                            let len = path_buf.iter().position(|&c| c == 0).unwrap_or(path_buf.len());
                            let chosen = String::from_utf16_lossy(&path_buf[..len]);
                            let target = PathBuf::from(chosen).join("CricZTV-MicroRuntime");
                            let w = system_ops::to_wide(&target.to_string_lossy());
                            SetWindowTextW(state.hwnd_path, w.as_ptr());
                        }
                        CoTaskMemFree(pidl as *const c_void);
                    }
                }
                ID_INSTALL_BTN if !state.installing && !state.finished => {
                    let mut buf = [0u16; 1024];
                    let len = GetWindowTextW(state.hwnd_path, buf.as_mut_ptr(), buf.len() as i32) as usize;
                    let dir_str = String::from_utf16_lossy(&buf[..len]).trim().to_string();
                    if dir_str.is_empty() {
                        return 0;
                    }
                    let install_dir = PathBuf::from(dir_str);
                    let create_desktop = SendMessageW(state.hwnd_desktop, BM_GETCHECK, 0, 0) == BST_CHECKED_FLAG as isize;

                    state.installing = true;
                    EnableWindow(state.hwnd_install, 0);
                    EnableWindow(state.hwnd_browse, 0);
                    EnableWindow(state.hwnd_path, 0);
                    EnableWindow(state.hwnd_close, 0);

                    let (tx, rx) = mpsc::channel();
                    state.rx = Some(rx);
                    let exe_path = state.exe_path.clone();
                    let explicit_apk = state.explicit_apk.clone();

                    let hwnd_val = hwnd as usize;
                    thread::spawn(move || {
                        let hwnd_target = hwnd_val as HWND;
                        let res = run_install_pipeline(
                            &exe_path,
                            &install_dir,
                            explicit_apk.as_deref(),
                            |txt, pct| {
                                let _ = tx.send(WorkerMsg::Progress(txt.to_string(), pct));
                                PostMessageW(hwnd_target, WM_SETUP_PROGRESS, 0, 0);
                            },
                        );

                        match res {
                            Ok(host_exe) => {
                                let _ = tx.send(WorkerMsg::Progress("Creating desktop shortcuts...".to_string(), 94));
                                PostMessageW(hwnd_target, WM_SETUP_PROGRESS, 0, 0);
                                let _ = system_ops::create_shortcuts(&install_dir, &host_exe, create_desktop);
                                let _ = tx.send(WorkerMsg::Done(host_exe));
                                PostMessageW(hwnd_target, WM_SETUP_DONE, 0, 0);
                            }
                            Err(err) => {
                                let _ = tx.send(WorkerMsg::Error(err));
                                PostMessageW(hwnd_target, WM_SETUP_ERROR, 0, 0);
                            }
                        }
                    });
                }
                ID_CLOSE_BTN => {
                    DestroyWindow(hwnd);
                }
                _ => {}
            }
            0
        }
        WM_SETUP_PROGRESS | WM_SETUP_DONE | WM_SETUP_ERROR => {
            drain_worker_messages(hwnd);
            0
        }
        WM_DESTROY => {
            if !UI_STATE_PTR.is_null() {
                let state = &mut *UI_STATE_PTR;
                if !state.font_title.is_null() {
                    DeleteObject(state.font_title as HGDIOBJ);
                    state.font_title = std::ptr::null_mut();
                }
                if !state.font_body.is_null() {
                    DeleteObject(state.font_body as HGDIOBJ);
                    state.font_body = std::ptr::null_mut();
                }
            }
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

fn run_gui(opts: CliOptions, exe_path: PathBuf, bom_text: String) -> i32 {
    unsafe {
        let _ = CoInitializeEx(std::ptr::null(), COINIT_APARTMENTTHREADED as u32);
        let icc = INITCOMMONCONTROLSEX {
            dwSize: std::mem::size_of::<INITCOMMONCONTROLSEX>() as u32,
            dwICC: ICC_PROGRESS_CLASS,
        };
        InitCommonControlsEx(&icc);

        let state = Box::new(UiState {
            exe_path,
            explicit_apk: opts.apk_path,
            default_dir: opts.install_dir,
            bom_text,
            repair_mode: opts.repair,
            installing: false,
            finished: false,
            hwnd_path: std::ptr::null_mut(),
            hwnd_browse: std::ptr::null_mut(),
            hwnd_desktop: std::ptr::null_mut(),
            hwnd_launch: std::ptr::null_mut(),
            hwnd_progress: std::ptr::null_mut(),
            hwnd_status: std::ptr::null_mut(),
            hwnd_install: std::ptr::null_mut(),
            hwnd_close: std::ptr::null_mut(),
            font_title: std::ptr::null_mut(),
            font_body: std::ptr::null_mut(),
            rx: None,
        });
        UI_STATE_PTR = Box::into_raw(state);

        let hinst: HINSTANCE = GetModuleHandleW(std::ptr::null());
        let cls_name = system_ops::to_wide("CricZTVNativeSetupClass");
        let bg_brush = CreateSolidBrush(0x00F6F6F6 as COLORREF);

        let wc = WNDCLASSW {
            style: 0,
            lpfnWndProc: Some(wnd_proc),
            cbClsExtra: 0,
            cbWndExtra: 0,
            hInstance: hinst,
            hIcon: std::ptr::null_mut(),
            hCursor: LoadCursorW(std::ptr::null_mut(), IDC_ARROW),
            hbrBackground: bg_brush,
            lpszMenuName: std::ptr::null(),
            lpszClassName: cls_name.as_ptr(),
        };
        RegisterClassW(&wc);

        let win_w = 572;
        let win_h = 390;
        let screen_w = GetSystemMetrics(SM_CXSCREEN);
        let screen_h = GetSystemMetrics(SM_CYSCREEN);
        let x = ((screen_w - win_w) / 2).max(40);
        let y = ((screen_h - win_h) / 2).max(40);

        let win_title = system_ops::to_wide("CricZ TV MicroRuntime 8.1.0 Setup");
        let hwnd = CreateWindowExW(
            0,
            cls_name.as_ptr(),
            win_title.as_ptr(),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_VISIBLE,
            x, y, win_w, win_h,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            hinst,
            std::ptr::null(),
        );

        if hwnd.is_null() {
            return 1;
        }
        ShowWindow(hwnd, SW_SHOW);

        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, std::ptr::null_mut(), 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        let _ = Box::from_raw(UI_STATE_PTR);
        UI_STATE_PTR = std::ptr::null_mut();
        DeleteObject(bg_brush as HGDIOBJ);
        0
    }
}

fn main() {
    let opts = CliOptions::parse();
    let exe_path = std::env::current_exe().unwrap_or_else(|_| PathBuf::from("Setup.exe"));

    if opts.help {
        attach_parent_console_if_needed();
        println!(
            "CricZ TV MicroRuntime 8.1.0 Setup\n\
             Flags:\n\
               --silent                 Run headless automated install\n\
               --install-dir <DIR>      Override install destination\n\
               --apk <PATH>             Provide explicit base.apk path\n\
               --no-launch              Do not launch CricZTV.exe after install\n\
               --repair                 Re-extract host & engine preserving Data/System\n\
               --uninstall              Uninstall CricZ TV MicroRuntime\n\
               --verify-payload         Verify embedded 7z archive header"
        );
        return;
    }

    if opts.verify_payload {
        attach_parent_console_if_needed();
        match verify_embedded_7z(&exe_path) {
            Ok((count, bytes)) => {
                println!(
                    "PAYLOAD_OK files={} uncompressed_mb={:.2}",
                    count,
                    bytes as f64 / (1024.0 * 1024.0)
                );
                std::process::exit(0);
            }
            Err(e) => {
                eprintln!("PAYLOAD_INVALID: {e}");
                std::process::exit(2);
            }
        }
    }

    if opts.uninstall {
        let host_exe = opts.install_dir.join("CricZTV.exe");
        if host_exe.is_file() {
            let mut cmd = Command::new(&host_exe);
            cmd.arg("--uninstall")
                .arg("--install-dir")
                .arg(&opts.install_dir);
            if opts.silent {
                cmd.arg("--silent");
            }
            let _ = cmd.status();
            return;
        }
        system_ops::stop_processes_in_dir(&opts.install_dir);
        let _ = std::fs::remove_dir_all(&opts.install_dir);
        return;
    }

    let bom_summary = match inspect_embedded_payload(&exe_path) {
        Ok(desc) => {
            let compressed_mb = desc.len as f64 / (1024.0 * 1024.0);
            match verify_embedded_7z(&exe_path) {
                Ok((count, raw_bytes)) => format!(
                    "Package BOM: {count} runtime engine & host files ({compressed_mb:.1} MB compressed -> {:.1} MB installed) + base.apk (13.7 MB).\nOfficial Google x86_64 Android system image (~1.44 GB) provisions cleanly with resume cache on first launch.",
                    raw_bytes as f64 / (1024.0 * 1024.0)
                ),
                Err(_) => format!("Compressed installer payload: {compressed_mb:.1} MB."),
            }
        }
        Err(e) => {
            if !opts.silent {
                unsafe {
                    let t = system_ops::to_wide("CricZ TV Setup Error");
                    let m = system_ops::to_wide(&format!(
                        "Embedded payload is missing or corrupt:\n{e}"
                    ));
                    MessageBoxW(std::ptr::null_mut(), m.as_ptr(), t.as_ptr(), MB_OK | MB_ICONERROR);
                }
            } else {
                attach_parent_console_if_needed();
                eprintln!("Payload error: {e}");
            }
            std::process::exit(2);
        }
    };

    if opts.silent {
        attach_parent_console_if_needed();
        println!("Installing CricZ TV MicroRuntime 8.1.0 to {} ...", opts.install_dir.display());
        match run_install_pipeline(&exe_path, &opts.install_dir, opts.apk_path.as_deref(), |msg, pct| {
            println!("[{pct:3}%] {msg}");
            append_setup_log(&format!("[{pct:3}%] {msg}"));
        }) {
            Ok(host_exe) => {
                let _ = system_ops::create_shortcuts(&opts.install_dir, &host_exe, true);
                append_setup_log("Install finished cleanly.");
                println!("[100%] Installation complete.");
                if !opts.no_launch {
                    launch_installed_app(&host_exe, &opts.install_dir);
                }
                std::process::exit(0);
            }
            Err(err) => {
                append_setup_log(&format!("INSTALL_FAILED: {err}"));
                eprintln!("INSTALL_FAILED: {err}");
                std::process::exit(1);
            }
        }
    }

    let code = run_gui(opts, exe_path, bom_summary);
    std::process::exit(code);
}
