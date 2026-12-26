#![windows_subsystem = "windows"]
mod artist_view;
mod audio;
mod controls;
mod cover_view;
mod covers;
mod media;
mod model;
mod net;
mod paint;
mod scopes;
mod ui_check;
mod view;
mod web;
use model::{Player, Profile};
use paint::Canvas;
use std::{
    cell::{Cell, RefCell},
    ffi::OsString,
    os::windows::ffi::OsStringExt,
    path::PathBuf,
};
use windows::{
    Win32::{
        Foundation::*,
        Graphics::Gdi::*,
        System::{Com::*, DataExchange::*, LibraryLoader::GetModuleHandleW, Memory::*},
        UI::{
            Controls::Dialogs::*, HiDpi::*, Input::KeyboardAndMouse::*, Shell::*,
            WindowsAndMessaging::*,
        },
    },
    core::*,
};

fn choose(p: &mut Player) {
    let mut buffer = vec![0u16; 65536];
    let filters = "MP3, WAV\0*.mp3;*.wav\0\0"
        .encode_utf16()
        .collect::<Vec<_>>();
    let mut dialog = OPENFILENAMEW {
        lStructSize: size_of::<OPENFILENAMEW>() as u32,
        hwndOwner: p.hwnd,
        lpstrFilter: PCWSTR(filters.as_ptr()),
        lpstrFile: PWSTR(buffer.as_mut_ptr()),
        nMaxFile: buffer.len() as u32,
        Flags: OFN_ALLOWMULTISELECT | OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_NOCHANGEDIR,
        ..Default::default()
    };
    if unsafe { GetOpenFileNameW(&mut dialog) }.as_bool() {
        let mut parts = buffer
            .split(|&v| v == 0)
            .take_while(|a| !a.is_empty())
            .map(|a| PathBuf::from(OsString::from_wide(a)));
        if let Some(first) = parts.next() {
            let mut paths: Vec<_> = parts.map(|file| first.join(file)).collect();
            if paths.is_empty() {
                paths.push(first)
            }
            p.add(paths);
        }
    }
}
fn paste(hwnd: HWND) -> Option<String> {
    unsafe {
        OpenClipboard(Some(hwnd)).ok()?;
        let answer = GetClipboardData(13).ok().and_then(|h| {
            let mem = HGLOBAL(h.0);
            let n = GlobalSize(mem) / 2;
            let ptr = GlobalLock(mem).cast::<u16>();
            if ptr.is_null() {
                return None;
            }
            let input = std::slice::from_raw_parts(ptr, n.min(4096));
            let s = String::from_utf16_lossy(
                &input[..input.iter().position(|&x| x == 0).unwrap_or(input.len())],
            );
            let _ = GlobalUnlock(mem);
            Some(s)
        });
        let _ = CloseClipboard();
        answer
    }
}
fn files(drop: HDROP, owned: bool) -> Vec<PathBuf> {
    unsafe {
        let result = (0..DragQueryFileW(drop, u32::MAX, None))
            .map(|i| {
                let mut path = vec![0; DragQueryFileW(drop, i, None) as usize + 1];
                let n = DragQueryFileW(drop, i, Some(&mut path));
                PathBuf::from(OsString::from_wide(&path[..n as usize]))
            })
            .collect();
        if owned {
            DragFinish(drop);
        }
        result
    }
}
fn clipboard_files(hwnd: HWND) -> Vec<PathBuf> {
    unsafe {
        if OpenClipboard(Some(hwnd)).is_err() {
            return vec![];
        }
        let result = GetClipboardData(15)
            .map(|h| files(HDROP(h.0), false))
            .unwrap_or_default();
        let _ = CloseClipboard();
        result
    }
}
fn context_menu(p: &mut Player) {
    if p.hover == "LibraryTab" {
        p.tab("Likes");
        p.loading = false;
        p.connecting = true;
        return;
    }
    let Some(i) = p
        .hover
        .strip_prefix("Row")
        .and_then(|v| v.parse::<usize>().ok())
    else {
        return;
    };
    if !matches!(p.tab.as_str(), "Files" | "Queue") || !p.rows.get(i).is_some_and(|s| s.local()) {
        return;
    }
    unsafe {
        if let Ok(menu) = CreatePopupMenu() {
            let mut pt = POINT::default();
            let _ = GetCursorPos(&mut pt);
            let _ = AppendMenuW(menu, MF_STRING, 1, w!("一覧から削除"));
            let action = TrackPopupMenu(
                menu,
                TPM_RETURNCMD | TPM_RIGHTBUTTON,
                pt.x,
                pt.y,
                Some(0),
                p.hwnd,
                None,
            );
            let _ = DestroyMenu(menu);
            if action.0 == 1 {
                p.remove_local(i);
            }
        }
    }
}
// The OS can reenter the procedure while a native dialog is open. Never lend
// it a mutable Player. Dispatch input once the outer message handler returns.
thread_local! {
    static ACTIVE:Cell<bool>=const{Cell::new(false)};
    static QUEUE:RefCell<Vec<(u32,usize,isize)>>=const{RefCell::new(Vec::new())};
    static HAND:Cell<bool>=const{Cell::new(false)};
    static DRAG_AREA:Cell<(i32,i32,i32)>=const{Cell::new((500,796,44))};
}
fn coords(value: isize) -> (i32, i32) {
    (value as i16 as i32, (value >> 16) as i16 as i32)
}
unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    unsafe {
        match msg {
            WM_SETCURSOR if l.0 as u16 == HTCLIENT as u16 && HAND.get() => {
                if let Ok(cursor) = LoadCursorW(None, IDC_HAND) {
                    SetCursor(Some(cursor));
                    return LRESULT(1);
                }
            }
            WM_ERASEBKGND => return LRESULT(1),
            WM_NCCALCSIZE if w.0 != 0 => return LRESULT(0),
            WM_PAINT => {
                let _ = ValidateRect(Some(hwnd), None);
                return LRESULT(0);
            }
            WM_DESTROY => {
                PostQuitMessage(0);
                return LRESULT(0);
            }
            WM_GETMINMAXINFO => {
                let mm = &mut *(l.0 as *mut MINMAXINFO);
                let scale = GetDpiForWindow(hwnd).max(96) as f32 / 96.;
                mm.ptMinTrackSize = POINT {
                    x: (794. * scale) as i32,
                    y: (575. * scale) as i32,
                };
                let monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                let mut mi = MONITORINFO {
                    cbSize: size_of::<MONITORINFO>() as u32,
                    ..Default::default()
                };
                if GetMonitorInfoW(monitor, &mut mi).as_bool() {
                    mm.ptMaxPosition = POINT {
                        x: mi.rcWork.left - mi.rcMonitor.left,
                        y: mi.rcWork.top - mi.rcMonitor.top,
                    };
                    mm.ptMaxSize = POINT {
                        x: mi.rcWork.right - mi.rcWork.left,
                        y: mi.rcWork.bottom - mi.rcWork.top,
                    };
                }
                return LRESULT(0);
            }
            WM_DPICHANGED => {
                let r = *(l.0 as *const RECT);
                let _ = SetWindowPos(
                    hwnd,
                    None,
                    r.left,
                    r.top,
                    r.right - r.left,
                    r.bottom - r.top,
                    SWP_NOZORDER | SWP_NOACTIVATE,
                );
                return LRESULT(0);
            }
            WM_NCHITTEST => {
                let mut rect = RECT::default();
                let _ = GetWindowRect(hwnd, &mut rect);
                let (x, y) = coords(l.0);
                let (a, b, h) = DRAG_AREA.get();
                let caption = y - rect.top < h
                    && (x - rect.left < a.min(h * 2) || (a..b).contains(&(x - rect.left)));
                let hit = if IsZoomed(hwnd).as_bool() {
                    if caption { HTCAPTION } else { HTCLIENT }
                } else {
                    match (
                        x - rect.left < 6,
                        rect.right - x < 6,
                        y - rect.top < 6,
                        rect.bottom - y < 6,
                    ) {
                        (true, _, true, _) => HTTOPLEFT,
                        (_, true, true, _) => HTTOPRIGHT,
                        (true, _, _, true) => HTBOTTOMLEFT,
                        (_, true, _, true) => HTBOTTOMRIGHT,
                        (true, _, _, _) => HTLEFT,
                        (_, true, _, _) => HTRIGHT,
                        (_, _, true, _) => HTTOP,
                        (_, _, _, true) => HTBOTTOM,
                        _ if caption => HTCAPTION,
                        _ => HTCLIENT,
                    }
                };
                return LRESULT(hit as isize);
            }
            WM_LBUTTONDOWN | WM_LBUTTONDBLCLK | WM_LBUTTONUP | WM_MOUSEMOVE | WM_MOUSEWHEEL
            | WM_KEYDOWN | WM_CHAR | WM_HOTKEY | WM_SIZE | WM_DROPFILES | WM_CLOSE | WM_TIMER
            | WM_XBUTTONUP | WM_RBUTTONUP | WM_CAPTURECHANGED => {
                if ACTIVE.get() {
                    QUEUE.with_borrow_mut(|q| {
                        if msg == WM_MOUSEMOVE && q.last().is_some_and(|t| t.0 == msg) {
                            q.pop();
                        }
                        if msg != WM_TIMER || q.last().is_none_or(|t| t.0 != msg) {
                            q.push((msg, w.0, l.0));
                        }
                    });
                    return LRESULT(0);
                }
            }
            _ => {}
        }
        DefWindowProcW(hwnd, msg, w, l)
    }
}
fn run() -> Result<()> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    if args.iter().any(|a| a == "--check-ui") {
        return ui_check::run();
    }
    let test = args.iter().any(|a| a == "--check");
    let artists = args.iter().any(|a| a == "--check-artists");
    let collection = args.iter().any(|a| a == "--check-collection");
    let likes = args.iter().any(|a| a == "--check-likes");
    let online = likes || artists || collection || args.iter().any(|a| a == "--check-online");
    let mut artist_check = ui_check::ArtistCheck::new();
    let genius = args.iter().any(|a| a == "--genius");
    let root = if test || online {
        std::env::current_dir()?.join("Data")
    } else if args.iter().any(|a| a == "--portable") {
        std::env::current_exe()?.parent().unwrap().join("Data")
    } else {
        PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap_or_default())
            .join("NaPovtore")
            .join("Native")
    };
    if !test && !online && !args.iter().any(|a| a == "--portable") {
        Profile::migrate(&root)
    }
    let mut profile = Profile::read(root);
    if test || online {
        profile.volume = 0.;
    }
    unsafe {
        let _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let hinst = HINSTANCE(GetModuleHandleW(None)?.0);
        let name = w!("VpadluNative");
        let class = WNDCLASSW {
            hInstance: hinst,
            lpszClassName: name,
            style: CS_DBLCLKS,
            hCursor: LoadCursorW(None, IDC_ARROW)?,
            hIcon: LoadIconW(Some(hinst), PCWSTR(1usize as _)).unwrap_or_default(),
            lpfnWndProc: Some(procedure),
            ..Default::default()
        };
        if RegisterClassW(&class) == 0 {
            return Err(Error::from_thread());
        }
        let mut area = RECT::default();
        SystemParametersInfoW(
            SPI_GETWORKAREA,
            0,
            Some((&mut area as *mut RECT).cast()),
            SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS(0),
        )?;
        let scale = GetDpiForSystem() as f32 / 96.;
        let w = (1190. * scale) as i32;
        let h = (838. * scale) as i32;
        let (w, h) = if test || online {
            (1190, 838)
        } else {
            (
                w.min(area.right - area.left - 16),
                h.min(area.bottom - area.top - 18),
            )
        };
        let offscreen = (test || online) && !args.iter().any(|s| s == "--show");
        let hwnd = CreateWindowExW(
            WS_EX_ACCEPTFILES
                | if offscreen {
                    WS_EX_TOOLWINDOW
                } else {
                    WINDOW_EX_STYLE(0)
                },
            name,
            w!("面倒"),
            WS_POPUP
                | WS_THICKFRAME
                | WS_SYSMENU
                | WS_MINIMIZEBOX
                | WS_MAXIMIZEBOX
                | WS_CLIPCHILDREN,
            if offscreen {
                -10000
            } else {
                (area.right + area.left - w) / 2
            },
            if offscreen {
                -10000
            } else {
                (area.bottom + area.top - h) / 2
            },
            w,
            h,
            None,
            None,
            Some(hinst),
            None,
        )?;
        let mut canvas = Canvas::new(hwnd, w as u32, h as u32)?;
        let mut p = Player::new(hwnd, profile, w as u32, h as u32, test && !genius);
        if !p.offline {
            canvas.covers.get_mut().enable(&p.settings.root);
        }
        p.resize(w as u32, h as u32, GetDpiForWindow(hwnd) as f32 / 96.);
        let keys = [0xc0, 0x31, 0x32, 0x33, 0x34];
        if !test && !online {
            for (i, key) in keys.into_iter().enumerate() {
                if RegisterHotKey(
                    Some(hwnd),
                    i as i32,
                    if i < 3 {
                        MOD_ALT | MOD_NOREPEAT
                    } else {
                        MOD_ALT
                    },
                    key,
                )
                .is_err()
                {
                    p.say("Alt の組み合わせは他のアプリで使用中です")
                }
            }
        }
        let paths: Vec<_> = args
            .iter()
            .map(PathBuf::from)
            .filter(|p| p.is_file())
            .filter_map(|p| std::path::absolute(p).ok())
            .collect();
        if !paths.is_empty() {
            p.add(paths)
        }
        if collection || likes {
            p.tab("Likes");
            p.account = "forss".into();
            p.profile();
        } else if online {
            p.tab("Search");
            p.query = if artists { "odesza" } else { "ambient music" }.into();
            p.search()
        }
        ACTIVE.set(true);
        let _ = ShowWindow(
            hwnd,
            if test || online {
                SW_SHOWNOACTIVATE
            } else {
                SW_SHOW
            },
        );
        let mut msg = MSG::default();
        let mut interval = 33;
        SetTimer(Some(hwnd), 1, interval, None);
        let mut quit = false;
        let mut last_volume = 0;
        let mut last_frame = -1000;
        let mut last_update = p.now();
        let mut pointer_dirty = false;
        let mut verified = 0;
        let mut collection_likes = std::collections::HashSet::new();
        let mut smtc = if !test && !online || args.iter().any(|a| a == "--check-media") {
            media::Media::new(hwnd).ok()
        } else {
            None
        };
        if test && genius {
            p.popup("Lyrics");
        }
        while !quit && GetMessageW(&mut msg, None, 0, 0).as_bool() {
            let _ = TranslateMessage(&msg);
            DispatchMessageW(&msg);
            let mut redraw = false;
            let mut tick = false;
            for (m, key, l) in QUEUE.with_borrow_mut(std::mem::take) {
                match m {
                    WM_CLOSE => {
                        quit = true;
                        break;
                    }
                    WM_TIMER => {
                        tick = true;
                        continue;
                    }
                    WM_SIZE => {
                        let (a, b) = coords(l);
                        if key != SIZE_MINIMIZED as usize && a > 0 && b > 0 {
                            p.resize(a as u32, b as u32, GetDpiForWindow(hwnd) as f32 / 96.);
                            canvas.resize(p.width, p.height)?;
                        }
                    }
                    WM_XBUTTONUP
                        if (key >> 16) == 1
                            && (p.cover_view.is_some()
                                || p.tab == "Artist"
                                || p.detail.is_some()
                                || p.tab == "Search" && p.artists.all) =>
                    {
                        p.escape()
                    }
                    WM_KEYDOWN => p.key(
                        key as u32,
                        GetKeyState(VK_CONTROL.0 as i32) < 0,
                        l & (1 << 30) != 0,
                    ),
                    WM_HOTKEY => {
                        if key < 3 || p.now() - last_volume >= 90 {
                            p.hotkey(key);
                            if key >= 3 {
                                last_volume = p.now()
                            }
                        }
                    }
                    WM_CHAR => {
                        if let Some(ch) = char::from_u32(key as u32) {
                            p.type_text(&ch.to_string())
                        }
                    }
                    WM_DROPFILES => p.add(files(HDROP(key as *mut _), true)),
                    WM_RBUTTONUP => context_menu(&mut p),
                    WM_CAPTURECHANGED => p.drag.clear(),
                    WM_MOUSEWHEEL => {
                        let (x, y) = coords(l);
                        let mut pt = POINT { x, y };
                        let _ = ScreenToClient(hwnd, &mut pt);
                        p.pointer(
                            pt.x as f32 * p.design.w / p.width as f32,
                            pt.y as f32 * p.design.h / p.height as f32,
                        );
                        p.adjust(((key >> 16) as i16).signum() as i32, false)
                    }
                    WM_LBUTTONDOWN | WM_LBUTTONDBLCLK | WM_LBUTTONUP | WM_MOUSEMOVE => {
                        let (x, y) = coords(l);
                        let changed = p.pointer(
                            x as f32 * p.design.w / p.width as f32,
                            y as f32 * p.design.h / p.height as f32,
                        );
                        HAND.set(
                            !p.hover.is_empty()
                                && !matches!(p.hover.as_str(), "CoverMain" | "CoverClose")
                                && !matches!(
                                    p.hover.as_str(),
                                    "Query" | "Profile" | "LikesQuery" | "MonoHex"
                                ),
                        );
                        if m == WM_MOUSEMOVE {
                            pointer_dirty |= changed;
                            continue;
                        }
                        if m == WM_LBUTTONDOWN || m == WM_LBUTTONDBLCLK {
                            p.down(m == WM_LBUTTONDBLCLK);
                            if !p.drag.is_empty() {
                                SetCapture(hwnd);
                            }
                        } else if m == WM_LBUTTONUP {
                            p.drag.clear();
                            let _ = ReleaseCapture();
                        }
                    }
                    _ => {}
                }
                redraw = true;
            }
            if quit {
                break;
            }
            // WM_TIMER has lower priority than mouse input. Keep the meter moving
            // even when the queue never empties, and draw hover changes once per tick.
            let now = p.now();
            let elapsed = now - last_update;
            // If presenting the previous frame took longer than the interval,
            // give queued input a chance to drain before another fallback frame.
            let period = i64::from(interval);
            tick = (tick && elapsed >= period / 2) || (elapsed >= period && now - last_frame >= 2);
            if !tick && !redraw {
                continue;
            }
            let visible = test || online || (!IsIconic(hwnd).as_bool() && !canvas.covered());
            if !visible {
                let mut covers = canvas.covers.borrow_mut();
                covers.release_preview();
                covers.poll(&canvas.rt);
                covers.trim(16);
            }
            let cover_motion = p.animating_cover() || canvas.covers.borrow().blending();
            let next = if !visible {
                180
            } else if cover_motion || p.tab == "Home" && p.play && p.popup.is_empty() {
                15
            } else {
                33
            };
            if next != interval {
                SetTimer(Some(hwnd), 1, next, None);
                interval = next
            }
            if tick {
                last_update = now;
                p.tick(visible);
                if let Some(media) = smtc.as_mut() {
                    let state = media.update(&mut p);
                    if test
                        && p.ready
                        && p.now() > 1000
                        && !std::path::Path::new("media.log").exists()
                    {
                        let _ = std::fs::write("media.log", format!("{state:?}"));
                    }
                }
                if visible
                    && (pointer_dirty || cover_motion || p.tab == "Home"
                        || p.play
                        || p.loading
                        || !p.popup.is_empty()
                        || p.settings.grain[p.settings.theme] > 0
                        // On idle pages, show completed artwork and start the
                        // next batch without waiting for the 500 ms refresh.
                        || canvas.covers.borrow_mut().poll(&canvas.rt)
                        || p.now() - last_frame >= 500)
                {
                    redraw = true
                }
                if test && genius {
                    if p.lyrics.data.is_some() || p.now() > 68000 {
                        std::fs::write(
                            "lyrics.log",
                            format!(
                                "lines={} hint={} source={} candidates={} matched={}",
                                p.lyrics.data.as_ref().map_or(0, |v| v.lines.len()),
                                p.lyrics.hint,
                                p.lyrics.source,
                                p.lyrics.candidates,
                                p.lyrics.matched
                            ),
                        )?;
                        quit = true;
                    }
                } else if test {
                    if p.ready && p.elapsed > 0.1 {
                        verified |= 1
                    }
                    if p.meter.energy > 0. {
                        verified |= 2;
                    }
                    if p.now() > 1000 && verified & 4 == 0 {
                        p.popup("Eq");
                        p.action("Preset1");
                        verified |= 4;
                    }
                    if p.now() > 1800 && verified & 8 == 0 {
                        p.popup("");
                        p.action("SpeedButton");
                        p.action("Speed5");
                        if p.ready && p.length > 6. {
                            p.seek(5.);
                            p.hotkey(1);
                            assert_eq!(p.elapsed, 0.);
                            p.meter = Default::default();
                        } else {
                            p.seek(0.2);
                        }
                        verified |= 8;
                    }
                    if p.now() > 2700 && verified & 16 == 0 {
                        p.tab("Files");
                        p.action("LyricsButton");
                        verified |= 16;
                    }
                    if p.now() > 3800 {
                        std::fs::write(
                            "check.log",
                            format!(
                                "flags={verified} ready={} play={} duration={} elapsed={} speed={} eq={} energy={} notice={}\n",
                                p.ready,
                                p.play,
                                p.length,
                                p.elapsed,
                                p.speed,
                                p.settings.eq.preset,
                                p.meter.energy,
                                p.notice
                            ),
                        )?;
                        if p.ready && p.length > 6. {
                            assert!(
                                p.elapsed > 0. && p.meter.energy > 0.,
                                "no output after Alt+1"
                            );
                            ui_check::check_previous(&mut p);
                        }
                        quit = true;
                    }
                }
                if likes {
                    if verified == 0 && !p.rows.is_empty() {
                        verified = p.rows.len();
                        p.action("LikesQuery");
                        p.type_text("vpadlu-not-in-first-page");
                    }
                    if p.now() > 90000 || !p.syncing_likes() {
                        ui_check::check_likes(&mut p, verified)?;
                        quit = true;
                    }
                } else if collection {
                    if p.tab == "Likes" && (!p.rows.is_empty() || p.likes_stalled()) {
                        verified = p.rows.len();
                        collection_likes.extend(p.rows.iter().map(|t| t.link.clone()));
                        p.tab("Wave");
                    }
                    if p.now() > 73000
                        || p.tab == "Wave" && !p.loading && p.ready && p.elapsed > 0.3
                    {
                        let fresh = p
                            .queue
                            .iter()
                            .filter(|s| !collection_likes.contains(&s.link))
                            .count();
                        std::fs::write(
                            "collection.log",
                            format!(
                                "likes={verified} recommendations={fresh} queue={} playing={} ready={} notice={}",
                                p.queue.len(),
                                p.play,
                                p.ready,
                                p.notice
                            ),
                        )?;
                        quit = true;
                    }
                } else if artists {
                    quit = artist_check.tick(&mut p);
                } else if online {
                    if p.now() > 1000 && !p.loading && !p.rows.is_empty() && p.song().is_none() {
                        p.settings.eq.preset = "SURROUND".into();
                        // Exercise the same click as a user choosing the first track by its thumbnail.
                        p.render(&canvas)?;
                        let list = p.row_area();
                        p.pointer(list.0 + 32., list.1 + 29.);
                        assert_eq!(p.hover, "Row0");
                        p.down(false);
                        assert!(p.cover_view.is_none());
                        p.tab("Home");
                    }
                    if p.elapsed > 0.2 {
                        verified |= 1
                    }
                    if p.meter.energy > 0. {
                        verified |= 2;
                    }
                    if p.fx_active {
                        verified |= 4
                    }
                    if !p.notice.is_empty() && verified & 8 == 0 {
                        let _ = std::fs::write("notice.log", &p.notice);
                        verified |= 8;
                    }
                    if p.now() > 50000 || verified & 7 == 7 && p.elapsed > 2.0 {
                        std::fs::write(
                            "artwork.log",
                            format!(
                                "URLs={} usable={} queued={}",
                                p.queue.iter().filter(|t| !t.artwork.is_empty()).count(),
                                p.queue
                                    .iter()
                                    .filter(|t| covers::validate(&t.artwork).is_some())
                                    .count(),
                                p.queue.len()
                            ),
                        )?;
                        std::fs::write(
                            "online.log",
                            format!(
                                "covers={} rows={} ready={} playback={} position={} eq={} flags={verified} notice={}",
                                canvas.covers.borrow().count(),
                                p.queue.len(),
                                p.ready,
                                p.play,
                                p.elapsed,
                                p.fx_active,
                                p.notice
                            ),
                        )?;
                        quit = true;
                    }
                }
            }
            if visible && redraw {
                pointer_dirty = false;
                let r = p.design.bounds(p.page(), "Caption");
                DRAG_AREA.set((
                    (r.0 * p.width as f32 / p.design.w) as i32,
                    (r.right() * p.width as f32 / p.design.w) as i32,
                    if p.cover_view.is_some() {
                        0
                    } else {
                        (44. * p.height as f32 / p.design.h) as i32
                    },
                ));
                if p.render(&canvas).is_err() {
                    let mut replacement = Canvas::new(hwnd, p.width, p.height)?;
                    canvas.covers.get_mut().reset_target();
                    replacement.covers = std::mem::take(&mut canvas.covers);
                    canvas = replacement;
                }
                last_frame = p.now()
            }
        }
        ACTIVE.set(false);
        for id in 0..5 {
            let _ = UnregisterHotKey(Some(hwnd), id);
        }
        let _ = KillTimer(Some(hwnd), 1);
        p.remember(false, false);
        p.flush_likes();
        p.save();
        drop(smtc);
        drop(p);
        drop(canvas);
        DestroyWindow(hwnd)?;
    }
    Ok(())
}
fn main() {
    let result = unsafe {
        CoInitializeEx(None, COINIT_APARTMENTTHREADED)
            .ok()
            .and_then(|_| {
                let result = run();
                CoUninitialize();
                result
            })
    };
    if let Err(e) = result {
        if std::env::args_os().any(|a| {
            a == "--check"
                || a == "--check-online"
                || a == "--check-artists"
                || a == "--check-likes"
                || a == "--check-collection"
                || a == "--check-ui"
        }) {
            let _ = std::fs::write("error.log", format!("{e:?}"));
        } else {
            unsafe {
                MessageBoxW(
                    None,
                    &HSTRING::from(e.to_string()),
                    w!("面倒"),
                    MB_ICONERROR,
                );
            }
        }
        std::process::exit(1)
    }
}
