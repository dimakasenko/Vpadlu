//! Recommendations use a separate reader so opening a playlist never interrupts a station.
use super::*;
use std::collections::HashSet;
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Listen {
    link: String,
    name: String,
    artist: String,
    rating: i32,
}
#[derive(Default)]
pub(super) struct Station {
    pub active: bool,
    pub waiting: bool,
    pub blocked: HashSet<String>,
    pub(super) started_mix: Option<i64>,
    roots: Vec<Song>,
    tried: HashSet<String>,
    reader: Browser,
    script: String,
    related: String,
    next: i64,
    started: i64,
    rounds: usize,
    // Snapshot the account when playback starts. A profile change should not
    // attribute the previous song to a different listener.
    current: Option<(Song, PathBuf)>,
    listened: i64,
    last: i64,
    pub(super) prefetch: Option<(String, String, i64)>,
    pub(super) warm: HashSet<String>,
}
fn valid(t: &Song) -> bool {
    !t.is_playlist
        && t.link
            .strip_prefix("https://soundcloud.com/")
            .and_then(|v| v.split_once('/'))
            .is_some_and(|(a, b)| {
                handle(a).is_some() && !b.is_empty() && !b.contains(['/', '?', '#'])
            })
}
fn read(path: &Path) -> Vec<Listen> {
    let mut list = serde_json::from_slice::<Vec<Listen>>(&fs::read(path).unwrap_or_default())
        .unwrap_or_default();
    list.retain(|t| {
        valid(&Song {
            link: t.link.clone(),
            ..Song::default()
        })
    });
    list.truncate(500);
    list
}
fn number(map: &mut HashMap<String, usize>, key: String) -> usize {
    let id = map.len();
    *map.entry(key).or_insert(id)
}
fn title(t: &Song) -> String {
    format!("{}\n{}", t.artist.trim(), t.name.trim()).to_lowercase()
}
impl Player {
    fn history_path(&self) -> PathBuf {
        let name = handle(&self.settings.account)
            .map(|id| format!("user-{id}"))
            .unwrap_or_else(|| "guest".into());
        self.settings.root.join(format!("Cloud/wave-{name}.json"))
    }
    pub fn remember(&mut self, finished: bool, skipped: bool) {
        if let Some((track, path)) = self.station.current.take() {
            let mut list = read(&path);
            let rating = if finished {
                2
            } else if self.station.listened >= 45000 {
                1
            } else if skipped && self.station.listened < 25000 {
                -1
            } else {
                0
            };
            list.retain(|t| t.link != track.link);
            list.insert(
                0,
                Listen {
                    link: track.link,
                    artist: track.artist,
                    name: track.name,
                    rating,
                },
            );
            list.truncate(500);
            if let Ok(data) = serde_json::to_vec(&list) {
                let _ = core::save(&path, &data);
            }
        }
    }
    pub(super) fn listen(&mut self, song: &Song) {
        self.remember(false, false);
        if valid(song) {
            self.station.current = Some((song.clone(), self.history_path()));
            self.station.listened = 0;
            self.station.last = self.now();
        }
    }
    pub(super) fn stop_station(&mut self) {
        self.station.reader.close();
        self.station.started_mix = None;
        self.station.active = false;
        self.station.waiting = false;
        self.station.tried.clear();
        self.station.blocked.clear();
        self.station.roots.clear();
        self.station.rounds = 0;
        self.station.script.clear();
    }
    pub(super) fn wave(&mut self) {
        self.queue_route.clear();
        self.stop_station();
        self.station.roots = self
            .rows
            .iter()
            .filter(|s| valid(s))
            .take(80)
            .cloned()
            .collect();
        if self.station.roots.is_empty() && read(&self.history_path()).is_empty() {
            self.say("Для волны нужны треки в избранном или истории");
            return;
        }
        self.station.active = true;
        self.station.waiting = true;
        self.loading = true;
        self.rows.clear();
        self.route.clear();
        self.seed_station();
    }
    fn seed_station(&mut self) {
        let s = &self.station;
        let mut links = HashMap::new();
        let history: Vec<_> = read(&self.history_path())
            .into_iter()
            .map(|t| (number(&mut links, t.link), t.rating))
            .collect();
        let roots: Vec<_> = s
            .roots
            .iter()
            .map(|t| number(&mut links, t.link.clone()))
            .collect();
        let reserve: Vec<_> = self
            .queue
            .iter()
            .filter(|t| valid(t))
            .map(|t| number(&mut links, t.link.clone()))
            .collect();
        let blocked: Vec<_> = links
            .iter()
            .filter(|(k, _)| s.tried.contains(*k) || s.blocked.contains(*k))
            .map(|(_, i)| *i)
            .collect();
        let q = json!({"history":history,"roots":roots,"reserve":reserve,"blocked":blocked,"seed":self.start.elapsed().as_nanos() as u64});
        let link = core::request(4, q.to_string().as_bytes())
            .and_then(|bytes| serde_json::from_slice::<usize>(&bytes).ok())
            .and_then(|idx| links.into_iter().find(|e| e.1 == idx).map(|e| e.0));
        if let Some(url) = link {
            let path = &url["https://soundcloud.com".len()..];
            self.station.related = format!("{path}/recommended");
            self.station.tried.insert(url.clone());
            self.station.rounds += 1;
            self.station_page(&format!("/stations/track{path}"), "station")
        } else {
            self.station_fallback()
        }
    }
    fn station_page(&mut self, route: &str, mode: &str) {
        self.station.started = self.now();
        self.station.next = self.now() + 450;
        self.station.script = catalog::script(route, mode);
        if self
            .station
            .reader
            .open(
                self.hwnd,
                &self.settings.root.join("Cloud/Site"),
                format!("https://soundcloud.com{route}"),
                false,
            )
            .is_err()
        {
            self.station_fallback()
        }
    }
    fn station_fallback(&mut self) {
        self.station.script.clear();
        self.station.reader.close();
        if self.station.waiting {
            let pool = self.station.roots.clone();
            if !self.extend_station(pool, true) {
                self.station.waiting = false;
                self.station.active = false;
                self.play = false;
                self.loading = false;
                self.say("Не удалось получить новые рекомендации SoundCloud");
            } else {
                self.say("Станция недоступна. Воспроизвожу избранное.")
            }
        } else {
            self.station.rounds = 3
        }
    }
    fn extend_station(&mut self, mut songs: Vec<Song>, fallback: bool) -> bool {
        let recent = read(&self.history_path());
        let mut avoid: HashSet<_> = recent
            .iter()
            .map(|t| t.link.clone())
            .chain(self.station.roots.iter().map(|t| t.link.clone()))
            .collect();
        let initial = self.station.waiting && self.station.started_mix.is_none();
        if !initial {
            avoid.extend(self.queue.iter().map(|t| t.link.clone()))
        }
        for (route, (_, songs, _)) in &self.cache {
            if route.starts_with("/discover/sets/") {
                avoid.extend(songs.iter().map(|t| t.link.clone()))
            }
        }
        let mut titles: HashSet<String> = if initial {
            HashSet::new()
        } else {
            self.queue
                .iter()
                .rev()
                .take(if fallback { 1 } else { 500 })
                .map(title)
                .collect()
        };
        songs.retain(|t| {
            valid(t)
                && !self.station.blocked.contains(&t.link)
                && (fallback || !t.is_liked && !avoid.contains(&t.link))
                && titles.insert(title(t))
        });
        if songs.is_empty() {
            return false;
        }
        let mut artists = HashMap::new();
        let mut id = |a: &str| number(&mut artists, a.trim().to_lowercase());
        let history: Vec<_> = recent.iter().map(|t| (id(&t.artist), t.rating)).collect();
        let previous: Vec<_> = self
            .queue
            .iter()
            .rev()
            .take(4)
            .map(|s| id(&s.artist))
            .collect();
        let pool: Vec<_> = songs
            .iter()
            .enumerate()
            .map(|(i, s)| (id(&s.artist), i))
            .collect();
        let q = json!({"history":history,"previous":previous,"pool":pool,"limit":10,"seed":self.start.elapsed().as_nanos() as u64});
        let Some(order) = core::request(3, q.to_string().as_bytes())
            .and_then(|v| serde_json::from_slice::<Vec<usize>>(&v).ok())
        else {
            return false;
        };
        if initial {
            self.queue.clear();
            self.station.started_mix = Some(self.now())
        }
        let start = self.queue.len();
        self.queue
            .extend(order.into_iter().filter_map(|i| songs.get(i).cloned()));
        if self.tab == "Wave" || self.tab == "Queue" {
            self.rows = self.queue.clone();
            self.loading = false;
        }
        if self.station.waiting {
            self.station.waiting = false;
            self.start_song(start);
        }
        self.station.rounds = if fallback { 3 } else { 0 };
        true
    }
    pub(super) fn station_tick(&mut self, now: i64) {
        if self.play && self.ready {
            self.station.listened += (now - self.station.last).clamp(0, 1500)
        }
        self.station.last = now;
        if !self.station.active {
            return;
        }
        if self.station.script.is_empty() {
            if self.station.waiting
                || self.station.rounds < 3 && self.index.is_some_and(|i| i + 3 >= self.queue.len())
            {
                if self.station.rounds >= 3 {
                    self.station.rounds = 0;
                    self.station.tried.clear()
                }
                self.seed_station()
            }
            return;
        }
        let mut fail = now - self.station.started > 10000;
        for data in self.station.reader.tick() {
            if data == false || data == "WebView2 error" {
                fail = true;
                break;
            }
            if let Ok(list) = serde_json::from_value::<Vec<Song>>(data)
                && !list.is_empty()
                && self.extend_station(list, false)
            {
                self.station.script.clear();
                self.station.reader.close();
                return;
            }
        }
        if fail {
            if !self.station.related.is_empty() {
                let route = std::mem::take(&mut self.station.related);
                self.station_page(&route, "related")
            } else if self.station.rounds < 2 {
                self.seed_station()
            } else {
                self.station_fallback()
            }
        } else if now >= self.station.next {
            self.station.next = now + 400;
            self.station.reader.eval(&self.station.script)
        }
    }
    pub(super) fn warm_collections(&mut self, now: i64, visible: bool) {
        if self.offline
            || !visible
            || self.login
            || self.loading
            || self.connecting
            || self.settings.account.is_empty()
            || self.tab != "Home"
            || now < 2000
        {
            self.station.prefetch = None;
            return;
        }
        if self.station.prefetch.is_none() {
            let account = &self.settings.account;
            for (route, mode) in [
                (format!("/{account}/likes"), "likes"),
                (
                    format!("/discover/sets/new-for-you%3A%3A{account}"),
                    "detail",
                ),
                (format!("/discover/sets/weekly%3A%3A{account}"), "detail"),
            ] {
                if self.cache.contains_key(&route) || !self.station.warm.insert(route.clone()) {
                    continue;
                }
                let js = catalog::script(&route, mode);
                if self
                    .library
                    .open(
                        self.hwnd,
                        &self.settings.root.join("Cloud/Site"),
                        format!("https://soundcloud.com{route}"),
                        false,
                    )
                    .is_ok()
                {
                    self.station.prefetch = Some((route, js, now));
                    self.next_scan = now + 400;
                }
                break;
            }
        }
        if let Some((_, js, at)) = &self.station.prefetch {
            if now - *at > 16000 {
                self.station.prefetch = None
            } else if now >= self.next_scan {
                self.library.eval(js);
                self.next_scan = now + 400
            }
        }
    }
    pub(super) fn preloaded(&mut self, msg: &Value) -> bool {
        if let Some((route, _, _)) = &self.station.prefetch {
            if let Ok(rows) = serde_json::from_value::<Vec<Song>>(msg.clone())
                && !rows.is_empty()
            {
                let mut data = vec![];
                catalog::merge(&mut data, rows);
                self.cache.insert(route.clone(), (self.now(), data, 0));
                self.station.prefetch = None;
            }
            true
        } else {
            false
        }
    }
}
