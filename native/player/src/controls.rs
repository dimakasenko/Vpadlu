use crate::model::artists::Artist;
use crate::{
    model::{PRESETS, Player, SPEEDS, hex},
    paint::Rect,
};
use vpadlu_core as core;
use windows::Win32::UI::WindowsAndMessaging::*;

fn num(id: &str, prefix: &str) -> Option<usize> {
    id.strip_prefix(prefix)?.parse().ok()
}
impl Player {
    pub fn edit(&mut self) -> Option<&mut String> {
        match self.focus.as_str() {
            "Query" => Some(&mut self.query),
            "Profile" => Some(&mut self.account),
            "LikesQuery" => Some(&mut self.filter),
            "MonoHex" => Some(&mut self.mono),
            _ => None,
        }
    }
    pub fn type_text(&mut self, s: &str) {
        if self.selected && s.chars().any(|ch| !ch.is_control() || ch == '\u{8}') {
            self.selected = false;
            if let Some(t) = self.edit() {
                t.clear()
            }
        }
        if let Some(t) = self.edit() {
            for ch in s.chars() {
                if ch == '\u{8}' {
                    t.pop();
                } else if !ch.is_control() && t.chars().count() < 380 {
                    t.push(ch)
                }
            }
        }
        if self.focus == "MonoHex"
            && let Some(color) = hex(&self.mono)
        {
            self.settings.mono = color
        }
        if self.focus == "LikesQuery" {
            self.filter_input();
            self.scroll = 0
        }
    }
    pub fn hotkey(&mut self, i: usize) {
        match i {
            0 if self.index.is_some() => self.toggle(),
            1 => self.step(-1),
            2 => self.step(1),
            3 => self.volume_step(1),
            4 => self.volume_step(-1),
            _ => {}
        }
    }
    pub fn key(&mut self, k: u32, ctrl: bool, repeated: bool) {
        if k == 27 {
            self.escape();
            return;
        }
        if self.cover_view.is_some() && (ctrl || !matches!(k, 32 | 37..=40 | 77 | 82)) {
            return;
        }
        if ctrl && !repeated {
            match k {
                79 => crate::choose(self),
                75 => self.tab("Search"),
                70 if self.tab == "Likes" && self.detail.is_none() && !self.connecting => {
                    self.focus = "LikesQuery".into();
                    self.selected = true
                }
                86 => {
                    let paths = crate::clipboard_files(self.hwnd);
                    if !paths.is_empty() {
                        self.add(paths);
                        return;
                    }
                    if let Some(s) = crate::paste(self.hwnd) {
                        if self.focus.is_empty() {
                            self.tab("Search");
                            self.query.clear()
                        }
                        self.type_text(&s);
                    }
                }
                65 => self.selected = self.edit().is_some(),
                _ => {}
            }
            return;
        }
        if !self.focus.is_empty() {
            if k == 46 && self.selected {
                self.type_text("\u{8}");
                return;
            }
            if matches!(k, 35..=39) {
                self.selected = false;
            }
            if k == 13 {
                match self.focus.as_str() {
                    "Query" => self.search(),
                    "LikesQuery" => self.play_first(),
                    "Profile" => self.profile(),
                    "MonoHex" => self.action("MonoApply"),
                    _ => {}
                }
            }
            return;
        }
        match k {
            32 if !repeated => self.action("PlayButton"),
            77 if !repeated => self.muted(),
            82 if !repeated => self.action("RepeatButton"),
            36 => self.seek(0.),
            37 => self.seek(self.elapsed - 5.),
            39 => self.seek(self.elapsed + 5.),
            38 => self.volume_step(1),
            40 => self.volume_step(-1),
            _ => {}
        }
    }
    pub fn action(&mut self, id: &str) {
        self.focus.clear();
        self.selected = false;
        match id {
            "CloseButton" => unsafe {
                let _ = PostMessageW(
                    Some(self.hwnd),
                    WM_CLOSE,
                    Default::default(),
                    Default::default(),
                );
            },
            "MinButton" => unsafe {
                let _ = ShowWindow(self.hwnd, SW_MINIMIZE);
            },
            "MaxButton" => unsafe {
                let _ = ShowWindow(
                    self.hwnd,
                    if IsZoomed(self.hwnd).as_bool() {
                        SW_RESTORE
                    } else {
                        SW_MAXIMIZE
                    },
                );
            },
            "AddFileButton" => crate::choose(self),
            "EmptyAction" => {
                if self.tab == "Files" {
                    crate::choose(self)
                } else {
                    self.tab("Search")
                }
            }
            "StartSearch" | "SearchTab" => self.tab("Search"),
            "SearchButton" => self.search(),
            "ClearQuery" => {
                self.query.clear();
                self.tab("Search")
            }
            "ClearLikesQuery" => {
                self.filter.clear();
                self.scroll = 0;
            }
            "Profile" | "Query" | "LikesQuery" | "MonoHex" => self.focus = id.into(),
            "ArtistNow" => {
                if let Some(a) = self.song().and_then(Artist::from_track) {
                    self.open_artist(a)
                }
            }
            "ArtistBack" => self.artist_back(),
            "ShowPeople" => self.artists.all = true,
            "ShowTracks" => self.artists.all = false,
            "ArtistCloud" => self.open_artist_link(None),
            "ArtistRetry" => {
                self.cache.remove(&self.route);
                if let Some(t) = self.artists.album.clone() {
                    self.open_album(t)
                } else {
                    self.artist_section(self.artists.section)
                }
            }
            "ProfileGo" => self.profile(),
            "Login" => self.sign_in(),
            "Forget" => self.forget(),
            "LibraryTab" => self.tab(&self.library_tab.clone()),
            "HomeTab" | "DockTrack" | "QueueConsole" => self.tab("Home"),
            "QueueTab" | "DockQueue" | "OpenQueue" => self.tab("Queue"),
            "WaveTab" | "RandomSource" => self.tab("Wave"),
            "FilesTab" | "LikesTab" | "DailyTab" | "WeeklyTab" | "SetsTab" | "DailySource"
            | "LikesSource" | "WeeklySource" => {
                self.tab(id.trim_end_matches("Tab").trim_end_matches("Source"))
            }
            "Reload" => self.reload(),
            "Up" => self.go_back(),
            "More" => self.more(),
            "NextList" => self.shows_next = !self.shows_next,
            "PlayAll" => self.play_first(),
            "PlayButton" => {
                if self.index.is_none() && self.settings.files.is_empty() {
                    crate::choose(self)
                } else {
                    self.toggle()
                }
            }
            "RepeatButton" => {
                self.repeat = !self.repeat;
                let local = self.local() as usize;
                self.loops[local] = self.repeat;
                self.apply()
            }
            "Prev" => self.step(-1),
            "Next" => self.step(1),
            "MuteButton" => self.muted(),
            "NowLike" => {
                if let Some(t) = self.song().cloned() {
                    self.like(t)
                }
            }
            "TrackTime" => self.wall = false,
            "LocalTime" => self.wall = true,
            "BigClock" => self.wall = !self.wall,
            "PhaseMode" | "FullScope" | "Meters" | "LevelsMode" | "Traces" | "HistoryMode" => {
                let mode = match id {
                    "Meters" | "LevelsMode" => 1,
                    "Traces" | "HistoryMode" => 2,
                    _ => 0,
                };
                self.expanded = if self.expanded.is_some() {
                    None
                } else {
                    Some(mode)
                };
            }
            "LyricsButton" => self.popup("Lyrics"),
            "SpeedButton" => self.popup("Speed"),
            "EqButton" => self.popup("Eq"),
            "ThemeButton" => self.popup("Theme"),
            "CloseTheme" | "CloseLyrics" | "EqClose" => self.popup(""),
            "EqPower" => {
                self.settings.eq.enabled = !self.settings.eq.enabled;
                self.apply();
            }
            "EqReset" => {
                if self.settings.eq.preset == "SURROUND" {
                    self.settings.eq.space = 60
                } else {
                    self.settings.eq.preset = "CUSTOM".into();
                    self.settings.eq.custom = [0.; 11]
                };
                self.apply();
            }
            "EvaTheme" | "ModernTheme" | "MonoTheme" => {
                let i = match id {
                    "EvaTheme" => 0,
                    "ModernTheme" => 1,
                    _ => 2,
                };
                self.settings.theme = i;
                let (w, h) = (self.design.w, self.design.h);
                self.design = crate::paint::Design::load(crate::paint::Design::index(i, w, h));
                self.design.fit(w, h);
                self.save();
            }
            "MonoDark" => self.settings.mono_dark = Some(true),
            "MonoLight" => self.settings.mono_dark = Some(false),
            "MonoAuto" => self.settings.mono_dark = None,
            "MonoApply" => {
                if let Some(color) = hex(&self.mono) {
                    self.settings.mono = color;
                    self.popup("")
                } else {
                    self.say("#RGB または #RRGGBB を入力してください")
                }
            }
            _ => {
                if let Some(i) = num(id, "Person")
                    && let Some(a) = self.artists.list.get(i).cloned()
                {
                    self.open_artist(a)
                }
                if let Some(i) = num(id, "Author")
                    && let Some(a) = self.rows.get(i).and_then(Artist::from_track)
                {
                    self.open_artist(a)
                }
                if let Some(i) = num(id, "Section") {
                    self.artist_section(i)
                }
                if let Some(i) = num(id, "External") {
                    self.open_artist_link(Some(i))
                }
                if let Some(i) = num(id, "Speed") {
                    self.speed = SPEEDS[i];
                    self.apply();
                    self.popup("");
                }
                if let Some(i) = num(id, "Preset") {
                    self.settings.eq.preset = PRESETS[i].into();
                    self.apply();
                }
                if let Some(i) = num(id, "Row") {
                    self.open_row(i)
                }
                if let Some(i) = num(id, "Like")
                    && let Some(t) = self.rows.get(i)
                {
                    self.like(t.clone())
                }
                if let Some(i) = num(id, "Jump") {
                    self.start_song(i)
                }
                if let Some(i) = num(id, "Line")
                    && let Some(l) = &self.lyrics.data
                    && let Some(row) = l.lines.get(i)
                {
                    let t = (row.at - l.offset as i64) as f64 / 1000.;
                    self.lyrics.manual = 0;
                    self.seek(t)
                }
            }
        }
    }
    // Only the seek tooltip and active drags follow motion inside a single hit area.
    pub fn pointer(&mut self, x: f32, y: f32) -> bool {
        let hit = self.hit(x, y);
        let changed = hit != self.hover || (hit == "SeekBar" && x != self.mouse.0);
        self.mouse = (x, y);
        self.hover = hit;
        if !self.drag.is_empty() {
            self.adjust(0, false);
            return true;
        }
        changed
    }
    pub fn down(&mut self, double: bool) {
        let id = self.hover.clone();
        if self.cover_view.is_some() {
            self.close_cover();
            return;
        }
        if id == "CoverMain" {
            self.focus.clear();
            self.selected = false;
            self.open_cover();
            return;
        }
        if id == "Volume" || id.ends_with("Slider") || id == "SeekBar" || id.starts_with("Band") {
            self.drag = id;
            self.adjust(0, double);
            return;
        }
        if id.is_empty() && !self.popup.is_empty() {
            let (x, y) = self.mouse;
            let inside = match self.popup.as_str() {
                "Eq" => self.design.bounds("Eq", "EqPanel").hit(x, y),
                "Theme" => Rect(
                    self.design.w - 468.,
                    48.,
                    336.,
                    if self.settings.theme == 2 { 520. } else { 380. },
                )
                .hit(x, y),
                "Speed" => self.design.bounds("Speed", "SpeedPanel").hit(x, y),
                "Lyrics" => true,
                _ => false,
            };
            if !inside {
                self.popup("")
            }
        }
        self.action(&id);
    }
    pub fn adjust(&mut self, delta: i32, reset: bool) {
        if self.cover_view.is_some() {
            return;
        }
        let id = if self.drag.is_empty() {
            self.hover.clone()
        } else {
            self.drag.clone()
        };
        let r = self
            .hits
            .iter()
            .rev()
            .find(|h| h.1 == id)
            .map(|h| h.0)
            .unwrap_or_default();
        let pct = crate::view::slider_fraction(&id, r, self.mouse.0);
        let change = |v: &mut u8, initial| {
            *v = if reset {
                initial
            } else if delta != 0 {
                (*v as i32 + delta).clamp(0, 100) as u8
            } else {
                (pct * 100.).round() as u8
            }
        };
        let theme = self.settings.theme;
        match id.as_str() {
            "Volume" | "MuteButton" => {
                if delta != 0 {
                    self.volume_step(delta)
                } else {
                    self.volume(core::percent((113. * pct as f64).round()))
                }
            }
            "SeekBar" => self.seek(pct as f64 * self.length),
            "GrainSlider" => change(
                &mut self.settings.grain[theme],
                if theme == 0 { 0 } else { 50 },
            ),
            "GlowSlider" => change(&mut self.settings.glow[theme], 50),
            "SpaceSlider" => {
                let mut n = self.settings.eq.space as u8;
                change(&mut n, 60);
                self.settings.eq.space = n as i32;
                self.apply();
            }
            _ => {
                if let Some(i) = num(&id, "Band") {
                    let mut gains = self.settings.gains();
                    gains[i] = if reset {
                        0.
                    } else if delta != 0 {
                        (gains[i] + delta as f64 / 2.).clamp(-12., 12.)
                    } else {
                        let t = ((self.mouse.1 - r.1 - 7.) / (r.3 - 14.).max(1.)).clamp(0., 1.);
                        (24. - 48. * t).round() as f64 / 2.
                    };
                    self.settings.eq.custom = gains;
                    self.settings.eq.preset = "CUSTOM".into();
                    self.apply();
                } else if self.popup == "Lyrics" {
                    let max = self
                        .lyrics
                        .data
                        .as_ref()
                        .map_or(0, |l| l.lines.len().saturating_sub(1));
                    self.lyrics.scroll = (self.lyrics.scroll as i32 - 3 * delta)
                        .max(0)
                        .min(max as i32) as usize;
                    self.lyrics.manual = self.now() + 5000;
                } else if self.popup.is_empty() && self.tab != "Home" {
                    let count = (self.row_area().3 / 58.).floor().max(1.) as usize;
                    if self.tab == "Search" && self.artists.all {
                        self.artists.offset = (self.artists.offset as i32 - delta * 3)
                            .max(0)
                            .min(self.artists.list.len().saturating_sub(count) as i32)
                            as usize;
                        if self.artists.offset + count + 2 >= self.artists.list.len() {
                            self.people_more()
                        }
                        return;
                    }
                    if self.tab == "Artist" && self.artists.info() {
                        self.artists.info_offset = ((self.artists.info_offset as i32 - 3 * delta)
                            .max(0) as usize)
                            .min(self.info_max());
                        return;
                    }
                    let len = self.display_len();
                    self.scroll = (self.scroll as i32 - delta * 3)
                        .max(0)
                        .min(len.saturating_sub(count) as i32)
                        as usize;
                    if delta < 0
                        && self.scroll + count + 2 >= len
                        && !self.exhausted
                        && !self.loading
                    {
                        self.more()
                    }
                } else if self.popup.is_empty() {
                    self.volume_step(delta)
                }
            }
        }
    }
}
