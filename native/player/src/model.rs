pub mod artists;
mod catalog;
mod likes;
#[cfg(test)]
mod lyric_tests;
mod wave;
use crate::{
    audio::{Audio, Control, Event, Params},
    net,
    paint::{Design, Rect},
    web::{self, Browser},
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    fs,
    path::{Path, PathBuf},
    sync::{Arc, mpsc::Receiver},
    time::Instant,
};
use vpadlu_core as core;
use windows::{
    Win32::{
        Foundation::{HWND, RECT},
        UI::WindowsAndMessaging::SetWindowTextW,
    },
    core::HSTRING,
};

pub const PRESETS: [&str; 7] = [
    "FLAT",
    "SURROUND",
    "BASS BOOST",
    "VOCAL",
    "ROCK",
    "NIGHT",
    "CUSTOM",
];
pub const SPEEDS: [f64; 9] = [0.5, 0.75, 0.9, 1., 1.1, 1.25, 1.5, 1.75, 2.];
pub const THEMES: [&str; 3] = ["EvaOriginal", "Modern", "Mono"];
pub const EDGES: [i32; 17] = [
    24, 48, 72, 100, 145, 200, 290, 415, 600, 860, 1250, 1800, 2660, 4000, 6200, 9600, 16500,
];
// Rows, playback queues, history and background checkpoints share metadata.
// Detach just one entry if the widget supplies more accurate metadata.
pub type Song = Arc<Track>;
#[derive(Clone, Default, Deserialize, Serialize, Debug, PartialEq, Eq)]
#[serde(default, rename_all = "PascalCase")]
pub struct Track {
    pub name: String,
    pub artist: String,
    pub link: String,
    pub artwork: String,
    pub is_playlist: bool,
    pub is_liked: bool,
}
impl Track {
    pub fn file(path: PathBuf) -> Option<Song> {
        if !path.is_absolute()
            || !matches!(
                path.extension()?.to_str()?.to_lowercase().as_str(),
                "mp3" | "wav"
            )
        {
            return None;
        }
        Some(Arc::new(Self {
            name: path.file_stem()?.to_string_lossy().into_owned(),
            artist: path
                .parent()?
                .file_name()
                .unwrap_or_default()
                .to_string_lossy()
                .into_owned(),
            link: path.to_string_lossy().into_owned(),
            ..Default::default()
        }))
    }
    pub fn local(&self) -> bool {
        !self.link.starts_with("https://soundcloud.com/")
    }
    fn names(&self) -> (String, String) {
        if let Some((a, t)) = self.name.split_once(" - ") {
            return (a.trim().to_owned(), t.trim().to_owned());
        }
        (
            if self.local() {
                String::new()
            } else {
                self.artist.clone()
            },
            self.name.clone(),
        )
    }
}
pub fn hex(s: &str) -> Option<u32> {
    let s = s.trim().trim_start_matches('#');
    if !s.chars().all(|c| c.is_ascii_hexdigit()) {
        return None;
    }
    let s = match s.len() {
        3 => s.chars().flat_map(|x| [x, x]).collect::<String>(),
        6 => s.to_owned(),
        _ => return None,
    };
    Some(u32::from_str_radix(&s, 16).ok()? | 0xff000000)
}
pub(crate) fn handle(s: &str) -> Option<String> {
    let s = s
        .trim()
        .trim_end_matches('/')
        .trim_start_matches("https://soundcloud.com/")
        .trim_start_matches('@')
        .to_ascii_lowercase();
    (!s.is_empty()
        && s.len() <= 100
        && s.bytes()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'_'))
        && !matches!(
            s.as_str(),
            "you"
                | "discover"
                | "search"
                | "signin"
                | "stream"
                | "settings"
                | "register"
                | "upload"
        ))
    .then_some(s)
}
#[derive(Default)]
pub struct Profile {
    pub root: PathBuf,
    pub volume: f64,
    pub theme: usize,
    pub grain: [u8; 3],
    pub glow: [u8; 3],
    pub mono: u32,
    pub mono_dark: Option<bool>,
    pub eq: core::Equalizer,
    pub files: Vec<Song>,
    pub account: String,
}
impl Profile {
    /// Import data on first launch, keeping the previous player and its browser profile intact.
    pub fn migrate(root: &Path) {
        let Some(old) = root.parent() else { return };
        let dir = root.join("Cloud");
        if dir.join("appearance.txt").exists() || fs::create_dir_all(&dir).is_err() {
            return;
        }
        for name in [
            "Cloud/local-tracks.json",
            "Cloud/collection.txt",
            "Cloud/equalizer.json",
            "studio-volume-precise.txt",
            "Cloud/appearance.txt",
        ] {
            let to = root.join(name);
            if !to.exists()
                && let Ok(data) = fs::read(old.join(name))
            {
                let _ = core::save(&to, &data);
            }
        }
        if let Ok(account) = fs::read_to_string(dir.join("collection.txt"))
            && let Some(id) = handle(&account)
        {
            let path = format!("Cloud/wave-user-{id}.json");
            if !root.join(&path).exists()
                && let Ok(data) = fs::read(old.join(&path))
            {
                let _ = core::save(&root.join(path), &data);
            }
        }
    }
    pub fn read(root: PathBuf) -> Self {
        let dir = root.join("Cloud");
        let _ = fs::create_dir_all(&dir);
        let value = fs::read_to_string(dir.join("appearance.txt")).unwrap_or_default();
        let style = core::appearance(&value);
        let mut eq = core::equalizer(&fs::read(dir.join("equalizer.json")).unwrap_or_default())
            .unwrap_or_default();
        if !PRESETS.contains(&eq.preset.as_str()) {
            eq.preset = "FLAT".into()
        }
        let volume = fs::read_to_string(root.join("studio-volume-precise.txt"))
            .ok()
            .and_then(|s| s.trim().parse::<f64>().ok())
            .filter(|v| v.is_finite())
            .unwrap_or(0.5)
            .clamp(0., 300.);
        let files = serde_json::from_slice::<Vec<PathBuf>>(
            &fs::read(dir.join("local-tracks.json")).unwrap_or_default(),
        )
        .unwrap_or_default()
        .into_iter()
        .filter_map(Track::file)
        .collect();
        Self {
            root,
            volume,
            eq,
            theme: style.theme.into(),
            grain: style.grain,
            glow: style.glow,
            mono: hex(style.color).unwrap_or(0xfffafafa),
            mono_dark: match value.lines().nth(4) {
                Some("Dark") => Some(true),
                Some("Light") => Some(false),
                _ => None,
            },
            files,
            account: fs::read_to_string(dir.join("collection.txt"))
                .ok()
                .and_then(|s| handle(&s))
                .unwrap_or_default(),
        }
    }
    pub fn save(&self) -> std::io::Result<()> {
        let dir = self.root.join("Cloud");
        let csv = |a: [u8; 3]| a.map(|n| n.to_string()).join(",");
        let style = format!(
            "{}\n#{:06X}\n{}\n{}\n{}\n",
            THEMES[self.theme],
            self.mono & 0xffffff,
            csv(self.grain),
            csv(self.glow),
            match self.mono_dark {
                Some(true) => "Dark",
                Some(false) => "Light",
                None => "Auto",
            }
        );
        core::save(&dir.join("appearance.txt"), style.as_bytes())?;
        core::save(&dir.join("equalizer.json"), &serde_json::to_vec(&self.eq)?)?;
        core::save(
            &self.root.join("studio-volume-precise.txt"),
            self.volume.to_string().as_bytes(),
        )?;
        core::save(
            &dir.join("local-tracks.json"),
            &serde_json::to_vec(&self.files.iter().map(|t| &t.link).collect::<Vec<_>>())?,
        )?;
        core::save(&dir.join("collection.txt"), self.account.as_bytes())
    }
    pub fn gains(&self) -> [f64; 11] {
        match self.eq.preset.as_str() {
            "BASS BOOST" => [-6., 5., 5.5, 4., 2., 0., -0.5, 0., 0., 0.5, 1.],
            "VOCAL" => [-4., -3., -2., -1., -0.5, 1., 2., 3.5, 2., 1., 0.],
            "ROCK" => [-5., 3., 4., 2., -1., -2., 0., 2.5, 4., 3., 1.],
            "NIGHT" => [-2., -5., -4., -2., -1., 0., 1., 1., 0., -2., -4.],
            "CUSTOM" => self.eq.custom,
            _ => [0.; 11],
        }
    }
    pub fn space(&self) -> i32 {
        if self.eq.enabled && self.eq.preset == "SURROUND" {
            self.eq.space
        } else {
            0
        }
    }
}

#[derive(Default, PartialEq, Eq, Clone, Copy)]
enum LyricStage {
    #[default]
    Idle,
    Lookup,
    AwaitPanel,
    Search,
    Page,
    Fallback,
    Done,
}

#[derive(Default)]
pub struct Lyrics {
    pub data: Option<core::Lyrics>,
    pub scroll: usize,
    pub manual: i64,
    pub hint: String,
    pub source: String,
    pub candidates: usize,
    pub matched: bool,
    job: Option<Receiver<Option<String>>>,
    browser: Browser,
    stage: LyricStage,
    at: i64,
    deadline: i64,
    prefetch_at: i64,
}
pub struct Player {
    pub hwnd: HWND,
    pub settings: Profile,
    pub design: Design,
    pub width: u32,
    pub height: u32,
    pub tab: String,
    pub artists: artists::Artists,
    pub popup: String,
    pub library_tab: String,
    pub expanded: Option<usize>,
    pub wall: bool,
    pub hover: String,
    pub drag: String,
    pub mouse: (f32, f32),
    pub hits: Vec<(Rect, String)>,
    pub query: String,
    pub filter: String,
    pub account: String,
    pub mono: String,
    pub focus: String,
    pub notice: String,
    pub expires: i64,
    pub wave_time: i64,
    last_tick: i64,
    pub elapsed: f64,
    pub length: f64,
    pub repeat: bool,
    pub loops: [bool; 2],
    pub selected: bool,
    pub filtered: Vec<usize>,
    filter_keys: Vec<String>,
    pub detail: Option<Song>,
    pub exhausted: bool,
    pub pages: usize,
    pub cache: HashMap<String, (i64, Vec<Song>, usize)>,
    pub route: String,
    pub previous_scroll: usize,
    last_like_poll: i64,
    meter_on: bool,
    progress_at: i64,
    position_at: i64,
    hidden: bool,
    keep_visible: bool,
    retries: u8,
    pub play: bool,
    pub speed: f64,
    pub queue: Vec<Song>,
    queue_route: String,
    pub index: Option<usize>,
    pub rows: Vec<Song>,
    pub scroll: usize,
    pub lyrics: Lyrics,
    pub shows_next: bool,
    pub start: Instant,
    pub meter: core::Meter,
    pub weather: [String; 4],
    pub connecting: bool,
    pub login: bool,
    pub loading: bool,
    pub ready: bool,
    pub fx_active: bool,
    pub offline: bool,
    station: wave::Station,
    likes: likes::Likes,
    audio: Option<Audio>,
    last_level: f64,
    analyzer: Option<core::Analyzer>,
    samples: Vec<f32>,
    widget: Browser,
    library: Browser,
    like: Browser,
    like_task: Option<(Song, bool, bool)>,
    confirmed_likes: HashMap<String, bool>,
    like_at: i64,
    search_script: String,
    next_scan: i64,
    scans: u32,
    stable_scans: u32,
    replayed: usize,
    revision: u32,
    weather_task: Option<Receiver<[String; 4]>>,
    weather_at: i64,
    lyric_cache: HashMap<String, String>,
    last_tab: String,
    backup: Option<([u8; 3], [u8; 3], u32, Option<bool>)>,
}
impl Player {
    pub fn new(hwnd: HWND, settings: Profile, width: u32, height: u32, offline: bool) -> Self {
        let design = Design::load(Design::index(settings.theme, width as f32, height as f32));
        let account = settings.account.clone();
        let last_level = if settings.volume > 0. {
            settings.volume
        } else {
            0.5
        };
        let mono = format!("#{:06X}", settings.mono & 0xffffff);
        Self {
            hwnd,
            settings,
            design,
            width,
            height,
            tab: "Home".into(),
            artists: Default::default(),
            popup: String::new(),
            library_tab: "Files".into(),
            expanded: None,
            wall: false,
            hover: String::new(),
            drag: String::new(),
            mouse: (0., 0.),
            hits: vec![],
            query: String::new(),
            filter: String::new(),
            account,
            mono,
            focus: String::new(),
            notice: String::new(),
            expires: 0,
            wave_time: 0,
            last_tick: 0,
            elapsed: 0.,
            length: 0.,
            repeat: true,
            loops: [false, true],
            selected: false,
            filtered: vec![],
            filter_keys: vec![],
            detail: None,
            exhausted: false,
            pages: 0,
            cache: HashMap::new(),
            route: String::new(),
            previous_scroll: 0,
            last_like_poll: 0,
            meter_on: false,
            progress_at: 0,
            position_at: 0,
            hidden: false,
            keep_visible: false,
            retries: 0,
            play: false,
            speed: 1.,
            queue: vec![],
            queue_route: String::new(),
            index: None,
            rows: vec![],
            scroll: 0,
            lyrics: Lyrics::default(),
            shows_next: false,
            start: Instant::now(),
            meter: core::Meter::default(),
            weather: ["—°C".into(), "".into(), "—%".into(), "—%".into()],
            connecting: false,
            login: false,
            loading: false,
            ready: false,
            fx_active: false,
            offline,
            station: wave::Station::default(),
            likes: Default::default(),
            audio: None,
            last_level,
            analyzer: None,
            samples: vec![],
            widget: Browser::default(),
            library: Browser::default(),
            like: Browser::default(),
            like_task: None,
            confirmed_likes: HashMap::new(),
            like_at: 0,
            search_script: String::new(),
            next_scan: 0,
            scans: 0,
            stable_scans: 0,
            replayed: 0,
            revision: 0,
            weather_task: None,
            weather_at: 0,
            lyric_cache: HashMap::new(),
            last_tab: "Files".into(),
            backup: None,
        }
    }
    pub fn now(&self) -> i64 {
        self.start.elapsed().as_millis() as i64
    }
    pub fn song(&self) -> Option<&Song> {
        self.index.and_then(|i| self.queue.get(i))
    }
    pub fn local(&self) -> bool {
        self.song().is_some_and(|s| s.local())
    }
    pub fn say(&mut self, s: impl Into<String>) {
        self.notice = s.into();
        self.expires = self.now() + 5000;
    }
    pub fn save(&mut self) {
        if let Err(e) = self.settings.save() {
            self.say(format!("設定を保存できません（{:?}）", e.kind()))
        }
    }
    pub fn page(&self) -> &str {
        if self.connecting {
            return "Connection";
        }
        if self.detail.is_some() {
            return "Detail";
        }
        match self.tab.as_str() {
            "Home" => {
                if self.expanded.is_some() {
                    "Expanded"
                } else {
                    "Home"
                }
            }
            "Artist" => "QueueList",
            "Search" => {
                if self.artists.strip() {
                    return "SearchList";
                }
                if self.rows.is_empty() {
                    "Search"
                } else {
                    "SearchList"
                }
            }
            "Queue" if self.index.is_some() && self.design.screens.contains_key("QueuePlaying") => {
                "QueuePlaying"
            }
            "Queue" | "Wave" => {
                if self.rows.is_empty() {
                    "Queue"
                } else {
                    "QueueList"
                }
            }
            "Likes" => "Likes",
            "Daily" | "Weekly" | "Sets" => "Collection",
            _ => {
                if self.rows.is_empty() {
                    "Files"
                } else {
                    "FilesList"
                }
            }
        }
    }
    pub fn layer(&self) -> &str {
        if self.popup == "Eq" && self.settings.eq.preset == "SURROUND" {
            "Surround"
        } else {
            &self.popup
        }
    }
    pub fn resize(&mut self, w: u32, h: u32, dpi: f32) {
        self.width = w;
        self.height = h;
        let index = Design::index(self.settings.theme, w as f32 / dpi, h as f32 / dpi);
        if index != self.design.index {
            self.design = Design::load(index);
        }
        self.design
            .fit((w as f32 / dpi).round(), (h as f32 / dpi).round());
        self.place_login();
    }
    fn place_login(&self) {
        self.library.login_bounds(if self.login {
            RECT {
                left: 10,
                top: 50,
                right: self.width as i32 - 10,
                bottom: self.height as i32 - 115,
            }
        } else {
            RECT {
                left: -1600,
                top: 0,
                right: -300,
                bottom: 900,
            }
        });
    }
    pub fn add(&mut self, files: Vec<PathBuf>) {
        let mut first = None;
        for path in files {
            if !path.is_file() {
                continue;
            }
            if let Some(track) = Track::file(path) {
                let key = track.link.to_lowercase();
                let index = self
                    .settings
                    .files
                    .iter()
                    .position(|t| t.link.to_lowercase() == key)
                    .unwrap_or_else(|| {
                        self.settings.files.push(track);
                        self.settings.files.len() - 1
                    });
                first.get_or_insert(index);
            }
        }
        if let Some(i) = first {
            self.stop_station();
            self.tab("Files");
            self.queue_route.clear();
            self.queue = self.settings.files.clone();
            self.start_song(i);
            self.save();
        } else {
            self.say("MP3 または WAV を選択してください")
        }
    }
    fn params(&self) -> Params {
        Params {
            play: self.play,
            repeat: self.repeat,
            space: self.settings.space() as f32 / 100.,
            speed: self.speed,
            level: self.settings.volume as f32 / 100.,
        }
    }
    pub fn apply(&mut self) {
        if let Some(audio) = &self.audio {
            audio.send(Control::Set(self.params()));
        }
        if self.ready && !self.local() {
            let level = self.settings.volume;
            self.widget
                .post(json!({"name":"volume","arg":if level==0.{40.}else{level}}));
            self.widget.muted(level == 0.);
            self.widget.post(json!({"name":"speed","arg":self.speed}));
            self.revision += 1;
            let gains = self.settings.gains();
            let enabled = self.settings.eq.enabled
                && (self.settings.space() != 0 || gains.iter().any(|&v| v != 0.));
            self.widget.post(json!({"name":"eq","revision":self.revision,"space":self.settings.space(),"values":enabled.then_some(gains)}));
        }
    }
    pub fn start_song(&mut self, index: usize) {
        let Some(track) = self.queue.get(index).cloned() else {
            return;
        };
        if track.is_playlist {
            self.catalog(&track.link["https://soundcloud.com".len()..], "detail");
            return;
        }
        self.listen(&track);
        self.audio = None;
        self.widget.close();
        self.analyzer = None;
        self.samples.clear();
        self.index = Some(index);
        self.repeat = self.loops[track.local() as usize];
        self.retries = 0;
        self.hidden = false;
        self.keep_visible = false;
        self.meter_on = false;
        self.progress_at = self.now();
        self.play = true;
        self.length = 0.;
        self.elapsed = 0.;
        self.ready = false;
        self.fx_active = false;
        self.meter = core::Meter::default();
        // Dropping the previous receiver and browser isolates late answers.
        self.lyrics = Lyrics {
            prefetch_at: self.now() + 4000,
            ..Default::default()
        };
        self.shows_next = false;
        let _ = unsafe {
            SetWindowTextW(self.hwnd, &HSTRING::from(format!("{} — 面倒", track.name)))
        };
        if track.local() {
            self.audio = Some(Audio::start(PathBuf::from(&track.link), self.params()));
        } else {
            let url = format!(
                "https://{}/index.html#{}",
                web::HOST,
                web::encode(&track.link)
            );
            if let Err(e) = self.widget.open(
                self.hwnd,
                &self.settings.root.join("Cloud/Sound"),
                url,
                true,
            ) {
                self.play = false;
                self.say(format!("SoundCloud の起動に失敗しました（{:?}）", e.code()))
            }
        }
    }
    pub fn step(&mut self, step: i32) {
        self.remember(step == 0, step > 0);
        let blocked: Vec<u8> = if self.station.active {
            self.queue
                .iter()
                .map(|t| u8::from(self.station.blocked.contains(&t.link)))
                .collect()
        } else {
            vec![]
        };
        let n = core::select(
            self.index.map_or(-1, |i| i as i32),
            self.queue.len() as i32,
            step,
            self.repeat,
            self.station.active,
            &blocked,
        );
        if n >= 0 {
            self.start_song(n as usize)
        } else if n == -4 {
            self.station.waiting = true;
            self.widget.close();
            self.play = false;
            self.ready = false;
        } else if n == -2 {
            self.seek(0.)
        } else if n == -3 && self.index.is_some() {
            self.start_song(self.index.unwrap())
        } else {
            self.play = false;
            self.elapsed = self.length;
            self.audio = None;
        }
    }
    pub fn toggle(&mut self) {
        if self.song().is_none() {
            if !self.settings.files.is_empty() {
                self.queue = self.settings.files.clone();
                self.start_song(0)
            }
            return;
        }
        if !self.play && (self.elapsed >= self.length || self.local() && self.audio.is_none()) {
            self.start_song(self.index.unwrap());
            return;
        }
        self.play = !self.play;
        if let Some(a) = &self.audio {
            a.send(Control::Set(self.params()))
        } else {
            self.widget
                .post(json!({"name":if self.play{"play"}else{"pause"}}))
        }
    }
    pub fn seek(&mut self, t: f64) {
        if self.length <= 0. {
            return;
        }
        self.elapsed = t.clamp(0., self.length);
        if let Some(a) = &self.audio {
            a.send(Control::Seek(self.elapsed))
        } else if self.local() {
            let playing = self.play;
            let pos = self.elapsed;
            self.start_song(self.index.unwrap());
            self.play = playing;
            self.apply();
            self.audio.as_ref().unwrap().send(Control::Seek(pos))
        } else {
            self.widget.post(json!({"name":"seek","arg":self.elapsed}));
        }
    }
    pub fn volume(&mut self, v: f64) {
        self.settings.volume = v.clamp(0., 300.);
        if self.settings.volume > 0. {
            self.last_level = self.settings.volume;
        }
        self.apply()
    }
    pub fn volume_step(&mut self, dir: i32) {
        self.volume(core::percent(core::vp_step(
            core::position(self.settings.volume),
            dir,
        )))
    }
    pub fn muted(&mut self) {
        self.volume(if self.settings.volume > 0. {
            0.
        } else {
            self.last_level
        })
    }
    pub fn hit(&self, x: f32, y: f32) -> String {
        self.hits
            .iter()
            .rev()
            .find(|(r, _)| r.hit(x, y))
            .map(|(_, id)| id.clone())
            .unwrap_or_default()
    }
    pub fn popup(&mut self, key: &str) {
        self.focus.clear();
        self.selected = false;
        self.drag.clear();
        if self.popup == "Theme" {
            self.backup = None;
            self.save()
        }
        if self.popup == "Eq" {
            self.save()
        }
        if self.popup == "Lyrics"
            && matches!(self.lyrics.stage, LyricStage::Search | LyricStage::Page)
        {
            self.lyrics.browser.close();
            self.lyrics.stage = LyricStage::AwaitPanel;
        }
        if self.popup == key {
            self.popup.clear()
        } else {
            self.popup = key.to_string()
        }
        if self.popup == "Theme" {
            self.backup = Some((
                self.settings.grain,
                self.settings.glow,
                self.settings.mono,
                self.settings.mono_dark,
            ));
            self.mono = format!("#{:06X}", self.settings.mono & 0xffffff);
        }
        if self.popup == "Lyrics" {
            if self.lyrics.stage == LyricStage::Done && self.lyrics.data.is_none() {
                self.lyrics = Lyrics::default();
            }
            self.lyrics.scroll = 0;
            self.lyrics.manual = 0;
            self.lyric_tick(self.now());
        }
    }
    pub fn escape(&mut self) {
        if self.login {
            self.login = false;
            self.place_login();
            self.connecting = true;
            self.library.close();
            return;
        }
        if let Some((grain, glow, color, dark)) = self.backup.take() {
            self.settings.grain = grain;
            self.settings.glow = glow;
            self.settings.mono = color;
            self.settings.mono_dark = dark;
        }
        if !self.popup.is_empty() {
            self.popup("")
        } else if self.focus == "LikesQuery" {
            self.filter.clear();
            self.focus.clear()
        } else if self.tab == "Artist" {
            self.artist_back()
        } else if self.tab == "Search" && self.artists.all {
            self.artists.all = false;
        } else if self.detail.is_some() {
            self.go_back()
        } else if self.expanded.is_some() {
            self.expanded = None
        } else {
            self.tab("Home")
        }
    }
    pub fn tab(&mut self, tab: &str) {
        self.artists.leave(tab);
        if self.library.target != "about:blank" {
            self.library.close();
        }
        self.expanded = None;
        if self.tab == "Wave" && self.station.started_mix.is_none() && tab != "Wave" {
            self.stop_station()
        }
        self.popup("");
        self.filter.clear();
        self.filtered.clear();
        self.filter_keys = Vec::new();
        self.detail = None;
        self.route.clear();
        self.exhausted = false;
        self.pages = 0;
        self.rows.clear();
        self.scroll = 0;
        self.connecting = false;
        self.login = false;
        self.place_login();
        self.loading = false;
        self.search_script.clear();
        self.tab = tab.to_owned();
        if matches!(tab, "Files" | "Likes" | "Daily" | "Weekly" | "Sets") {
            self.library_tab = tab.to_string();
        }
        match tab {
            "Files" => self.rows = self.settings.files.clone(),
            "Likes" if !self.settings.account.is_empty() => self.show_likes(),
            "Queue" => self.rows = self.queue.clone(),
            "Search" => {
                self.focus = "Query".into();
                self.search();
            }
            "Home" => {}
            "Wave" if self.station.active => {
                self.rows = self.queue.clone();
                self.loading = self.station.waiting;
            }
            "Wave" if !self.settings.account.is_empty() => {
                self.rows = self.wave_likes();
                if self.rows.is_empty() {
                    self.catalog(&format!("/{}/likes", self.settings.account), "likes");
                } else {
                    self.wave();
                }
            }
            _ => {
                let account = &self.settings.account;
                if account.is_empty() {
                    self.connecting = true;
                    return;
                }
                let (route, mode) = match tab {
                    "Weekly" => (format!("/discover/sets/weekly%3A%3A{account}"), "detail"),
                    "Daily" => (
                        format!("/discover/sets/new-for-you%3A%3A{account}"),
                        "detail",
                    ),
                    "Sets" => (format!("/{account}/sets"), "sets"),
                    _ => (format!("/{account}/likes"), "likes"),
                };
                self.catalog(&route, mode);
            }
        }
    }
    pub fn search(&mut self) {
        let query = self.query.clone();
        let q = query.trim();
        if q.is_empty() {
            self.library.close();
            self.find_artists(q);
            self.loading = false;
            self.route.clear();
            self.rows.clear();
            return;
        }
        if let Some(id) = q.strip_prefix("https://soundcloud.com/").and_then(handle) {
            self.query.clear();
            self.open_artist(artists::Artist {
                handle: id.clone(),
                name: id,
                ..Default::default()
            });
            return;
        }
        if let Some(route) = q.strip_prefix("https://soundcloud.com/")
            && route.split('/').count() == 2
        {
            self.stop_station();
            self.queue_route.clear();
            self.query.clear();
            self.queue = vec![Arc::new(Track {
                name: route.split('/').nth(1).unwrap_or("").into(),
                artist: route.split('/').next().unwrap_or("").into(),
                link: q.to_string(),
                ..Default::default()
            })];
            self.start_song(0);
            self.tab("Home");
            return;
        }
        self.find_artists(q);
        self.catalog(&format!("/search/sounds?q={}", web::encode(q)), "search");
    }
    pub fn profile(&mut self) {
        if let Some(name) = handle(&self.account) {
            self.stop_station();
            self.cache.clear();
            self.reset_likes(false);
            self.settings.account = name;
            self.save();
            self.tab(&self.tab.clone())
        } else {
            self.say("SoundCloud の利用者名を入力してください")
        }
    }
    pub fn forget(&mut self) {
        self.filter_keys = Vec::new();
        self.artists = Default::default();
        self.queue_route.clear();
        self.remember(false, false);
        self.stop_station();
        self.reset_likes(true);
        self.cache.clear();
        self.station = wave::Station::default();
        self.loading = false;
        self.login = false;
        self.connecting = true;
        self.rows.clear();
        self.account.clear();
        self.settings.account.clear();
        self.save();
        if self
            .library
            .forget(self.hwnd, &self.settings.root.join("Cloud/Site"))
            .is_err()
        {
            self.say("SoundCloud の認証情報を削除できません")
        }
    }
    pub fn sign_in(&mut self) {
        self.reset_likes(false);
        self.login = true;
        self.connecting = false;
        self.loading = false;
        self.last_tab = self.tab.clone();
        let _ = self.library.open(
            self.hwnd,
            &self.settings.root.join("Cloud/Site"),
            "https://soundcloud.com/signin".into(),
            false,
        );
    }
    // A card can be parsed before SoundCloud initializes its heart. Show
    // pending changes immediately, keeping the underlying data reversible.
    pub fn liked(&self, track: &Track) -> bool {
        if let Some((pending, want, _)) = &self.like_task
            && pending.link == track.link
        {
            return *want;
        }
        self.confirmed_likes
            .get(&track.link)
            .copied()
            .unwrap_or(track.is_liked)
    }

    pub fn like(&mut self, track: Song) {
        if track.local() || track.is_playlist || self.like_task.is_some() {
            return;
        }
        let url = track.link.clone();
        if self
            .like
            .open(
                self.hwnd,
                &self.settings.root.join("Cloud/Site"),
                url.clone(),
                false,
            )
            .is_ok()
        {
            let want = !self.liked(&track);
            self.like_task = Some((track, want, false));
            self.like_at = self.now();
            self.last_like_poll = self.like_at;
        }
    }
}
impl Player {
    fn begin_lyrics(&mut self, now: i64) {
        let Some(song) = self.song().cloned() else {
            self.lyrics.hint = "楽曲選択".into();
            return;
        };
        if let Some(data) = self.lyric_cache.get(&song.link) {
            self.lyrics.data = core::parse(data);
            self.lyrics.hint.clear();
            return;
        }
        if song.local()
            && let Ok(raw) = fs::read_to_string(Path::new(&song.link).with_extension("lrc"))
            && let Some(data) = core::parse(raw.trim_start_matches('\u{feff}'))
        {
            self.lyrics.data = Some(data);
            self.lyrics.source = "LRC".into();
            self.lyrics.hint.clear();
            return;
        }
        self.lyrics.hint = "歌詞を検索中…".into();
        // The first opened file can still be waiting for its decoder. Zero
        // duration would accept an unrelated version with the same title.
        if !self.ready {
            return;
        }
        self.lyrics.source = "LRCLIB".into();
        if self.offline {
            self.lyrics.hint = "歌詞が見つかりません".into();
            self.lyrics.stage = LyricStage::Done;
            return;
        }
        let (a, t) = song.names();
        let seconds = self.length;
        self.lyrics.job = Some(net::job(move || net::lrclib(&a, &t, seconds)));
        self.lyrics.stage = LyricStage::Lookup;
        self.lyrics.deadline = now + 2500;
    }
    fn finish_lyrics(&mut self, value: Option<String>) {
        self.lyrics.browser.close();
        self.lyrics.job = None;
        self.lyrics.stage = LyricStage::Done;
        if let Some(data) = value
            && let Some(lines) = core::parse(&data)
        {
            self.lyrics.data = Some(lines);
            self.lyrics.hint.clear();
            if self.lyric_cache.len() >= 50
                && let Some(k) = self.lyric_cache.keys().next().cloned()
            {
                self.lyric_cache.remove(&k);
            }
            if let Some(song) = self.song() {
                self.lyric_cache.insert(song.link.clone(), data);
            }
        } else {
            self.lyrics.hint = "歌詞が見つかりません".into();
        }
    }
    fn fallback(&mut self) {
        self.lyrics.browser.close();
        if let Some((a, t)) = self.song().map(|s| s.names())
            && !a.is_empty()
        {
            self.lyrics.stage = LyricStage::Fallback;
            self.lyrics.deadline = self.now() + 6000;
            self.lyrics.source = "lyrics.ovh".into();
            self.lyrics.job = Some(net::job(move || net::ovh(&a, &t)));
        } else {
            self.finish_lyrics(None)
        }
    }
    fn lyric_tick(&mut self, now: i64) {
        use LyricStage::*;
        let panel = self.popup == "Lyrics";
        if self.lyrics.data.is_some() || self.lyrics.stage == Done {
            return;
        }
        if self.lyrics.stage == Idle {
            if panel
                || (!self.offline
                    && self.play
                    && self.ready
                    && self.elapsed >= 4.
                    && now >= self.lyrics.prefetch_at
                    && self.song().is_some())
            {
                self.begin_lyrics(now);
            }
            return;
        }
        // Only the small HTTP lookup runs speculatively. Keep its receiver
        // while opening Genius so a late valid result can still win.
        if let Some(job) = &self.lyrics.job {
            let result = match job.try_recv() {
                Ok(value) => Some(value),
                Err(std::sync::mpsc::TryRecvError::Disconnected) => Some(None),
                Err(_) => None,
            };
            if let Some(answer) = result {
                self.lyrics.job = None;
                if self.lyrics.stage == Fallback
                    || answer.as_deref().is_some_and(|s| core::parse(s).is_some())
                {
                    self.finish_lyrics(answer);
                    return;
                }
                if self.lyrics.stage == Lookup {
                    self.lyrics.stage = AwaitPanel;
                }
            }
        }
        if self.lyrics.stage == Fallback {
            if now >= self.lyrics.deadline {
                self.finish_lyrics(None);
            }
            return;
        }
        if !panel {
            return;
        }
        if self.lyrics.stage == Lookup && now < self.lyrics.deadline {
            return;
        }
        if matches!(self.lyrics.stage, Lookup | AwaitPanel) {
            let Some((a, t)) = self.song().map(|s| s.names()) else {
                return;
            };
            let url = format!(
                "https://genius.com/search?q={}",
                web::encode(&format!("{a} {t}"))
            );
            if a.is_empty()
                || self
                    .lyrics
                    .browser
                    .open(self.hwnd, &self.settings.root.join("Genius"), url, false)
                    .is_err()
            {
                self.fallback();
                return;
            }
            self.lyrics.stage = Search;
            self.lyrics.at = now;
            self.lyrics.deadline = now + 12000;
        }
        for v in self.lyrics.browser.tick() {
            if v.is_null() {
                continue;
            }
            if self.lyrics.stage == Search {
                let Some((a, t)) = self.song().map(|s| s.names()) else {
                    return;
                };
                self.lyrics.candidates = v.as_array().map_or(0, Vec::len);
                if let Some(url) = v.as_array().and_then(|list| net::genius(&a, &t, list))
                    && self
                        .lyrics
                        .browser
                        .open(self.hwnd, &self.settings.root.join("Genius"), url, false)
                        .is_ok()
                {
                    self.lyrics.matched = true;
                    self.lyrics.stage = Page;
                    self.lyrics.deadline = now + 8000;
                    self.lyrics.at = now + 100;
                } else {
                    self.fallback();
                }
                return;
            }
            if let Some(s) = v.as_str() {
                if s.is_empty() || s == "WebView2 error" {
                    self.fallback();
                } else {
                    self.lyrics.source = "Genius".into();
                    self.finish_lyrics(Some(s.to_owned()));
                }
                return;
            }
        }
        // Bound each navigation by elapsed wall time, even at background tick rates.
        if now >= self.lyrics.deadline {
            self.fallback();
        } else if now >= self.lyrics.at {
            self.lyrics.at = now + 200;
            self.lyrics.browser.eval(if self.lyrics.stage == Search {
                web::CARDS
            } else {
                web::LINES
            });
        }
    }
    fn library_tick(&mut self, now: i64) {
        self.catalog_tick(now);
        if let Some((track, want, sent)) = self.like_task.clone() {
            let link = &track.link;
            for value in self.like.tick() {
                match net::text(&value) {
                    "login" | "WebView2 error" => {
                        self.say(if value == "login" {
                            "音楽庫から SoundCloud にログインしてください"
                        } else {
                            "SoundCloud で愛聴曲の変更を確認できません"
                        });
                        self.like_task = None;
                        break;
                    }
                    "sent" => self.like_task = Some((track.clone(), want, true)),
                    s if s == if want { "liked" } else { "clear" } => {
                        let mut updated = track.clone();
                        Arc::make_mut(&mut updated).is_liked = want;
                        for t in self
                            .rows
                            .iter_mut()
                            .chain(self.queue.iter_mut())
                            .filter(|t| &t.link == link)
                        {
                            if *t == track {
                                *t = updated.clone();
                            } else if t.is_liked != want {
                                // Playback may have supplied more recent metadata.
                                Arc::make_mut(t).is_liked = want;
                            }
                        }
                        self.cache.clear();
                        self.update_like(updated, want);
                        self.like_task = None;
                        break;
                    }
                    _ => {}
                }
            }
            if self.like_task.is_none() {
                self.like.close();
            } else if now - self.like_at > 14000 {
                self.like.close();
                self.like_task = None;
                self.say("SoundCloud で愛聴曲の変更を確認できません")
            } else if now - self.like_at > 450 && now - self.last_like_poll >= 320 {
                self.last_like_poll = now;
                let target = if sent { Value::Null } else { json!(want) };
                self.like.eval(&format!(
                    "({})(document,location,{},{target},false,false)",
                    web::LIKE,
                    json!(&link["https://soundcloud.com".len()..])
                ));
            }
        }
    }
    pub fn tick(&mut self, visible: bool) {
        let now = self.now();
        if visible
            && self.tab == "Home"
            && (self.play || self.index.is_none())
            && self.expanded.unwrap_or(0) == 0
            && !matches!(self.popup.as_str(), "Eq" | "Lyrics")
        {
            self.wave_time += (now - self.last_tick).clamp(0, 100);
        }
        self.last_tick = now;
        if now > self.expires {
            self.notice.clear()
        }
        if let Some(job) = &self.weather_task
            && let Ok(fields) = job.try_recv()
        {
            self.weather = fields;
            self.weather_task = None
        }
        if visible && !self.offline && self.tab == "Home" && now >= self.weather_at {
            self.weather_at = now + 900000;
            self.weather_task = Some(net::job(net::weather));
        }
        self.people_tick(now);
        self.library_tick(now);
        self.likes_tick(now);
        self.sync_artist_queue();
        self.station_tick(now);
        self.lyric_tick(now);
        let mut ended = false;
        while let Some(event) = self.audio.as_ref().and_then(|a| a.rx.try_recv().ok()) {
            match event {
                Event::Ready(seconds, rate) => {
                    self.ready = true;
                    self.length = seconds;
                    self.analyzer = Some(core::Analyzer::new(rate as usize, &EDGES));
                }
                Event::Time(t) => self.elapsed = t,
                Event::DeviceLost if self.retries < 3 => {
                    self.retries += 1;
                    if let Some(t) = self.song() {
                        let audio = Audio::start(t.link.clone().into(), self.params());
                        audio.send(Control::Seek(self.elapsed));
                        self.audio = Some(audio);
                        self.meter_on = false;
                        self.ready = false;
                    }
                }
                Event::DeviceLost => {
                    self.play = false;
                    self.audio = None;
                    self.say("再生機器がありません")
                }
                Event::Failed(s) => {
                    eprintln!("{s}");
                    self.say("音声ファイルを再生できません");
                    self.play = false;
                    self.audio = None;
                }
                Event::End => ended = true,
            }
        }
        if let Some(audio) = &self.audio {
            for chunk in audio.samples.try_iter() {
                if visible {
                    self.samples.extend(chunk)
                }
            }
        }
        if self.samples.len() >= 4096
            && let Some(plan) = &mut self.analyzer
        {
            let mut bands = [-200.; 16];
            if plan.analyze(&self.samples[self.samples.len() - 4096..], &mut bands) {
                self.meter.accept(now, &bands);
            }
            let start = self.samples.len() - 3072;
            self.samples.copy_within(start.., 0);
            self.samples.truncate(3072);
        }
        for msg in self.widget.tick() {
            let arg = &msg[1];
            let n = arg.as_f64().unwrap_or_default();
            match net::text(&msg[0]) {
                "ready" => {
                    self.length = n;
                    self.ready = true;
                    self.apply();
                    self.progress_at = now;
                    if self.play {
                        self.widget.post(json!({"name":"play"}))
                    }
                }
                "position" => {
                    if self.elapsed != n {
                        self.progress_at = now;
                    }
                    self.elapsed = n
                }
                "duration" => self.length = n,
                "play" => self.play = true,
                "pause" if self.ready => self.play = false,
                "end" => ended = true,
                "noBoost" => {
                    if self.settings.volume > 100. {
                        self.volume(100.)
                    }
                }
                "noSpeed" => self.speed = 1.,
                "eqApplied" if n == self.revision as f64 => self.fx_active = true,
                "noEq" if n == self.revision as f64 => {
                    self.fx_active = false;
                    if self.settings.eq.enabled && self.settings.eq.preset != "FLAT" {
                        self.say("この楽曲では音響効果を使用できません")
                    }
                }
                "blocked" if self.station.active => {
                    if let Some(link) = self.song().map(|s| s.link.clone()) {
                        self.station.blocked.insert(link);
                    }
                    self.step(1);
                    break;
                }
                "WebView2 error" => {
                    self.say("SoundCloud の再生機能を起動できません");
                    self.play = false;
                }
                "blocked" => {
                    self.say("SoundCloud で再生が制限されています");
                    self.play = false
                }
                "trackInfo" => {
                    if let Some(i) = self.index
                        && let Some(t) = self.queue.get_mut(i)
                    {
                        let name = net::text(&arg[0]);
                        let artist = net::text(&arg[1]);
                        if !name.is_empty() && t.name != name {
                            Arc::make_mut(t).name = name.into()
                        }
                        if !artist.is_empty() && t.artist != artist {
                            Arc::make_mut(t).artist = artist.into()
                        }
                        if let Some(url) = arg.get(2).and_then(|v| v.as_str())
                            && t.artwork != url
                            && crate::covers::validate(url).is_some()
                        {
                            Arc::make_mut(t).artwork = url.into()
                        }
                    }
                }
                "spectrum" => {
                    if let Ok(levels) = serde_json::from_value::<[f32; 16]>(arg.clone()) {
                        self.meter.accept(now, &levels)
                    }
                }
                _ => {}
            }
        }
        if self.play && !self.local() && !self.ready && now - self.progress_at > 30000 {
            self.widget.close();
            self.play = false;
            self.say("再生できません。もう一度押してください");
        }
        let meter =
            visible && self.play && (self.tab == "Home" || self.popup == "Eq" || self.offline);
        if self.ready && self.meter_on != meter {
            self.meter_on = meter;
            if let Some(a) = &self.audio {
                a.send(Control::Analyze(meter))
            } else {
                self.widget
                    .post(json!({"name":"meter","edges":meter.then_some(EDGES)}));
            }
        }
        if self.ready && !self.local() {
            if meter {
                self.widget.post(json!({"name":"sample"}))
            }
            if self.hidden && self.play && now - self.progress_at > 3000 {
                self.keep_visible = true;
            }
            let hidden = !self.keep_visible && (!self.play || self.elapsed > 1.);
            if hidden != self.hidden {
                self.widget.visible(!hidden);
                self.hidden = hidden;
                self.progress_at = now;
            }
            if self.play && self.hidden && now >= self.position_at {
                self.position_at = now
                    + if !visible {
                        1000
                    } else if meter {
                        110
                    } else {
                        240
                    };
                self.widget.post(json!({"name":"position"}));
            }
        }
        if ended {
            self.step(0)
        }
        if visible {
            self.meter.advance(now, self.play)
        }
    }
    pub fn open_row(&mut self, i: usize) {
        if let Some(t) = self.rows.get(i).cloned() {
            if self.station.active && matches!(self.tab.as_str(), "Wave" | "Queue") {
                self.start_song(i);
                return;
            }
            if t.is_playlist {
                if self.tab == "Artist" {
                    self.open_album(t);
                    return;
                }
                self.previous_scroll = self.scroll;
                self.detail = Some(t.clone());
                self.catalog(&t.link.clone()["https://soundcloud.com".len()..], "detail");
                return;
            }
            self.stop_station();
            if self.tab != "Queue" {
                self.queue_route = if self.tab == "Artist" {
                    self.route.clone()
                } else {
                    String::new()
                };
            }
            self.queue = self
                .display_rows()
                .filter(|(_, s)| !s.is_playlist)
                .map(|(_, s)| s.clone())
                .collect();
            let index = self
                .queue
                .iter()
                .position(|s| s.link == t.link)
                .unwrap_or_default();
            self.start_song(index)
        }
    }
}
