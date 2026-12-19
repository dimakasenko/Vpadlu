//! Public SoundCloud artist pages. A search never changes the playback queue.
use super::*;
use windows::Win32::UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL};
use windows::core::w;
const PEOPLE: &str = include_str!("people.js");
const PROFILE: &str = include_str!("profile.js");
#[derive(Default, Deserialize, Clone)]
#[serde(default)]
pub struct Link {
    pub name: String,
    pub url: String,
}
#[derive(Default, Deserialize, Clone)]
#[serde(default)]
pub struct Artist {
    pub handle: String,
    pub name: String,
    pub avatar: String,
    pub location: String,
    pub followers: String,
    pub following: String,
    pub tracks: String,
    pub links: Vec<Link>,
    pub bio: String,
}
impl Artist {
    pub fn from_track(track: &Song) -> Option<Self> {
        let path = track.link.strip_prefix("https://soundcloud.com/")?;
        let (user, slug) = path.split_once('/')?;
        if slug.is_empty() {
            return None;
        }
        let handle = handle(user)?;
        let name = if track.artist.is_empty() {
            handle.clone()
        } else {
            track.artist.clone()
        };
        Some(Self {
            handle,
            name,
            ..Default::default()
        })
    }
    fn update(&mut self, mut data: Self) {
        if data.handle != self.handle {
            return;
        }
        macro_rules! field{($($f:ident),*)=>{$(if !data.$f.is_empty(){self.$f=data.$f;})*}}
        field!(name, avatar, location, followers, following, tracks, bio);
        data.links.retain(|l| external(&l.url).is_some());
        if !data.links.is_empty() {
            self.links = data.links
        }
    }
}
fn external(s: &str) -> Option<url::Url> {
    if s.len() > 2048 || s.chars().any(|c| c.is_control()) {
        return None;
    }
    let u = url::Url::parse(s).ok()?;
    (matches!(u.scheme(), "https" | "http")
        && u.host_str().is_some()
        && u.username().is_empty()
        && u.password().is_none())
    .then_some(u)
}
struct History {
    tab: String,
    detail: Option<Song>,
    rows: Vec<Song>,
    scroll: usize,
    prev: usize,
    filter: String,
    route: String,
    script: String,
    loading: bool,
    exhausted: bool,
    profile: Artist,
    section: usize,
    album: Option<Song>,
    info_offset: usize,
    album_offset: usize,
    expanded: Option<usize>,
}
#[derive(Default)]
pub struct Artists {
    pub list: Vec<Artist>,
    pub all: bool,
    pub offset: usize,
    pub loading: bool,
    pub query: String,
    pub profile: Artist,
    pub section: usize,
    pub album: Option<Song>,
    pub info_offset: usize,
    pub album_offset: usize,
    reader: Browser,
    at: i64,
    scans: u32,
    known: usize,
    replayed: usize,
    done: bool,
    script: String,
    history: Vec<History>,
}
impl Artists {
    pub(super) fn leave(&mut self, tab: &str) {
        self.history.clear();
        self.album = None;
        if tab != "Search" {
            self.reader.close();
            self.loading = false;
        }
    }
    pub fn strip(&self) -> bool {
        !self.query.is_empty() && (self.loading || !self.list.is_empty())
    }
    pub fn info(&self) -> bool {
        self.section == 4 && self.album.is_none()
    }
}
impl Player {
    pub(crate) fn catalog_closed(&self) -> bool {
        self.artists.reader.target.is_empty() && self.library.target.is_empty()
    }
    pub(super) fn find_artists(&mut self, q: &str) {
        let s = &mut self.artists;
        if q.is_empty() {
            *s = Artists::default();
            return;
        }
        if q == s.query && (!s.list.is_empty() || s.loading) {
            return;
        }
        s.query = q.to_owned();
        s.list.clear();
        s.loading = true;
        s.done = false;
        s.offset = 0;
        s.scans = 0;
        s.known = 0;
        s.all = false;
        s.script = PEOPLE.replace("QUERY", &json!(q).to_string());
        self.load_people();
    }
    fn load_people(&mut self) {
        let now = self.now();
        let s = &mut self.artists;
        let url = format!(
            "https://soundcloud.com/search/people?q={}",
            web::encode(&s.query)
        );
        s.known = s.list.len();
        s.replayed = 0;
        s.at = now + 450;
        s.scans = 0;
        s.loading = true;
        if self.offline
            || s.reader
                .open(
                    self.hwnd,
                    &self.settings.root.join("Cloud/Site"),
                    url,
                    false,
                )
                .is_err()
        {
            s.loading = false;
        }
    }
    pub fn people_more(&mut self) {
        if !self.artists.done && !self.artists.loading {
            self.load_people()
        }
    }
    pub(super) fn people_tick(&mut self, now: i64) {
        if self.tab != "Search" {
            return;
        }
        let s = &mut self.artists;
        if !s.loading {
            return;
        }
        for msg in s.reader.tick() {
            if msg == "WebView2 error" {
                s.loading = false;
                s.reader.close();
                break;
            }
            let Some(items) = msg.get("people") else {
                continue;
            };
            if let Some(page) = items.as_array()
                && page.len() > s.replayed
                && page.len() <= s.known
            {
                s.replayed = page.len();
                s.scans = 0;
            }
            let before = s.list.len();
            if let Ok(people) = serde_json::from_value::<Vec<Artist>>(items.clone()) {
                for mut a in people {
                    let Some(id) = handle(&a.handle) else {
                        continue;
                    };
                    a.handle = id;
                    if let Some(old) = s.list.iter_mut().find(|t| t.handle == a.handle) {
                        old.update(a)
                    } else {
                        s.list.push(a)
                    }
                }
            }
            if msg["empty"] == true && s.list.is_empty() {
                s.all = false;
            }
            if s.list.len() > s.known && before == s.list.len() && s.scans >= 6
                || msg["empty"] == true
            {
                s.loading = false;
                s.reader.close();
                break;
            }
            if s.scans % 4 == 0 && s.known > 0 && s.list.len() <= s.known {
                s.reader.eval(web::SCROLL)
            }
        }
        if now >= s.at && s.loading {
            if s.scans > 54 || s.known > 0 && s.scans > 22 {
                s.loading = false;
                s.done = true;
                s.reader.close();
                if s.list.is_empty() {
                    s.all = false
                }
            } else {
                s.scans += 1;
                s.at = now + 370;
                s.reader.eval(&s.script)
            }
        }
    }
    pub fn open_artist(&mut self, artist: Artist) {
        if handle(&artist.handle).as_deref() != Some(artist.handle.as_str())
            || self.tab == "Artist" && self.artists.profile.handle == artist.handle
        {
            return;
        }
        self.popup("");
        self.library.close();
        // Back to Likes always reads the current index, never this snapshot.
        if self.likes_page() {
            self.rows = Vec::new();
            self.filter_keys = Vec::new();
        }
        let s = &mut self.artists;
        if s.history.len() >= 8 {
            s.history.remove(0);
        }
        s.history.push(History {
            tab: self.tab.clone(),
            rows: std::mem::take(&mut self.rows),
            scroll: self.scroll,
            prev: self.previous_scroll,
            route: std::mem::take(&mut self.route),
            script: std::mem::take(&mut self.search_script),
            detail: self.detail.take(),
            filter: std::mem::take(&mut self.filter),
            loading: self.loading,
            exhausted: self.exhausted,
            profile: std::mem::take(&mut s.profile),
            section: s.section,
            album: s.album.take(),
            info_offset: s.info_offset,
            album_offset: s.album_offset,
            expanded: self.expanded.take(),
        });
        s.reader.close();
        s.loading = false;
        self.tab = "Artist".into();
        self.connecting = false;
        self.loading = false;
        s.profile = artist;
        self.notice.clear();
        self.artist_section(0);
    }
    pub fn artist_section(&mut self, section: usize) {
        let s = &mut self.artists;
        let Some(route) = ["popular-tracks", "tracks", "albums", "sets", "about"].get(section)
        else {
            return;
        };
        let path = format!("/{}/{}", s.profile.handle, route);
        s.section = section;
        s.album = None;
        s.info_offset = 0;
        self.notice.clear();
        if section == 4 {
            self.scroll = 0;
            if !self.loading {
                self.route.clear();
                self.rows.clear()
            }
            return;
        }
        if self.offline {
            self.scroll = 0;
            return;
        }
        self.catalog(&path, if section >= 2 { "sets" } else { "artist" });
        // Populate the artist header even when tracks were already in the list cache.
        if !self.loading
            && self.artists.profile.bio.is_empty()
            && self.artists.profile.links.is_empty()
            && self.artists.profile.tracks.is_empty()
        {
            self.navigate()
        }
        self.search_script = PROFILE
            .replace("ROUTE", &json!(path).to_string())
            .replace("LIST;", &format!("({});", self.search_script));
    }
    pub fn open_album(&mut self, t: Song) {
        let Some(path) = t.link.strip_prefix("https://soundcloud.com/") else {
            return;
        };
        if !path.contains("/sets/") {
            return;
        }
        let path = format!("/{path}");
        self.artists.album_offset = self.scroll;
        self.artists.album = Some(t);
        self.catalog(&path, "detail");
    }
    pub fn artist_back(&mut self) {
        if self.artists.album.is_some() {
            let offset = self.artists.album_offset;
            self.artist_section(self.artists.section);
            self.scroll = offset.min(self.rows.len().saturating_sub(1));
            return;
        }
        let Some(h) = self.artists.history.pop() else {
            self.tab("Home");
            return;
        };
        self.notice.clear();
        self.tab = h.tab;
        self.filter = h.filter;
        self.rows = h.rows;
        self.scroll = h.scroll;
        self.previous_scroll = h.prev;
        self.detail = h.detail;
        self.route = h.route;
        self.search_script = h.script;
        self.exhausted = h.exhausted;
        self.loading = false;
        self.artists.profile = h.profile;
        self.artists.section = h.section;
        self.artists.album = h.album;
        self.artists.info_offset = h.info_offset;
        self.artists.album_offset = h.album_offset;
        self.expanded = h.expanded;
        if self.tab == "Queue" || self.tab == "Wave" && self.station.active {
            self.rows = self.queue.clone()
        }
        if self.likes_page() {
            self.show_likes();
        } else if h.loading && !self.route.is_empty() {
            self.navigate()
        }
        if self.tab == "Search"
            && self.artists.list.is_empty()
            && !self.artists.query.is_empty()
            && !self.offline
        {
            self.load_people()
        }
        self.refilter();
    }
    pub(super) fn artist_results(&mut self, mut msg: Value) -> Value {
        if self.tab != "Artist" || self.artists.album.is_some() {
            return msg;
        }
        if let Some(data) = msg.get_mut("profile")
            && let Ok(profile) = serde_json::from_value::<Artist>(data.take())
        {
            self.artists.profile.update(profile)
        }
        if self.artists.info() {
            if msg["ready"] == true && self.scans >= 6 {
                self.loading = false;
                self.route.clear();
                self.rows.clear()
            }
            return Value::Null;
        }
        // The header can already be cached while a new WebView is still
        // fetching albums. Only an explicit empty state may end the wait
        // before the regular catalog timeout.
        if msg["ready"] == true
            && self.scans >= 12
            && msg["items"].as_array().is_some_and(|v| v.is_empty())
            && msg["empty"] == true
        {
            self.loading = false;
            self.exhausted = true;
        }
        let prefix = format!("https://soundcloud.com/{}/", self.artists.profile.handle);
        if let Some(items) = msg.get_mut("items").and_then(Value::as_array_mut) {
            items.retain(|s| {
                s["Link"].as_str().is_some_and(|v| v.starts_with(&prefix))
                    && (s["IsPlaylist"] == true) == (self.artists.section >= 2)
            });
            return Value::Array(std::mem::take(items));
        }
        Value::Null
    }
    // Only the active artist list may grow its own queue. Opening an album or
    // switching tabs leaves the current track and its transport untouched.
    pub(super) fn sync_artist_queue(&mut self) {
        if self.tab != "Artist"
            || self.queue_route.is_empty()
            || self.queue_route != self.route
            || self.artists.info()
            || self.station.active
        {
            return;
        }
        if self.rows.len() > self.queue.len()
            && self
                .rows
                .iter()
                .zip(&self.queue)
                .all(|(a, b)| a.link == b.link)
        {
            self.queue.extend_from_slice(&self.rows[self.queue.len()..]);
        }
        if self.play
            && self.ready
            && !self.loading
            && !self.exhausted
            && self.index.is_some_and(|i| i + 3 >= self.queue.len())
            && self.rows.len() >= 8
        {
            self.more()
        }
    }
    pub fn open_artist_link(&mut self, index: Option<usize>) {
        let artist = &self.artists.profile;
        let url = if let Some(i) = index {
            let Some(link) = artist.links.get(i) else {
                return;
            };
            link.url.clone()
        } else {
            format!("https://soundcloud.com/{}", artist.handle)
        };
        if let Some(target) = external(&url) {
            let rc = unsafe {
                ShellExecuteW(
                    Some(self.hwnd),
                    w!("open"),
                    &HSTRING::from(target.as_str()),
                    None,
                    None,
                    SW_SHOWNORMAL,
                )
            };
            if rc.0 as usize <= 32 {
                self.say("関連先を開けません")
            }
        }
    }
}
