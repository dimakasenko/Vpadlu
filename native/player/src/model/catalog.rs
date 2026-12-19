use super::*;
use windows::Win32::Globalization::{NormalizationKC, NormalizeString};

fn fold(text: &str) -> String {
    let input: Vec<_> = text.encode_utf16().collect();
    let mut dst = vec![0; input.len() * 3 + 8];
    let len = unsafe { NormalizeString(NormalizationKC, &input, Some(&mut dst)) };
    let text = if len > 0 {
        String::from_utf16_lossy(&dst[..len as usize])
    } else {
        text.to_string()
    };
    text.to_lowercase().replace('ё', "е")
}

pub(super) fn script(route: &str, mode: &str) -> String {
    let expected = route.split('?').next().unwrap().replace("%3A", ":");
    let list = web::LIST
        .replace(
            "const art=img?.style",
            "const art=row.querySelector('img[src*=\"sndcdn.com\"]')?.src||img?.style",
        )
        .replace("EXPECTED", &json!(expected).to_string())
        .replace("MODE", &json!(mode).to_string());
    if let Some((_, query)) = route.split_once('?') {
        format!(
            "location.search==={} ? ({}) : null",
            json!(format!("?{query}")),
            list
        )
    } else {
        list
    }
}

pub(super) fn merge(items: &mut Vec<Song>, rows: Vec<Song>) {
    let mut map: HashMap<_, _> = items
        .iter()
        .enumerate()
        .map(|(i, s)| (s.link.clone(), i))
        .collect();
    for mut song in rows {
        if song.name.is_empty() || !song.link.starts_with("https://soundcloud.com/") {
            continue;
        }
        if let Some(&idx) = map.get(&song.link) {
            if song.artwork.is_empty() {
                Arc::make_mut(&mut song)
                    .artwork
                    .clone_from(&items[idx].artwork)
            }
            if items[idx] != song {
                items[idx] = song;
            }
        } else {
            map.insert(song.link.clone(), items.len());
            items.push(song);
        }
    }
}

impl Player {
    pub fn refilter(&mut self) {
        // A refresh, unlike, or navigation can replace rows without changing
        // their count. Invalidate the index even when no filter is active.
        self.filter_keys.clear();
        self.filter_input();
    }
    pub fn filter_input(&mut self) {
        self.filtered.clear();
        if self.filter.trim().is_empty() {
            return;
        }
        let needle = fold(&self.filter);
        // Pages append to the current list. Reuse keys for earlier pages;
        // replacements and removals invalidate the keys in refilter().
        self.filter_keys.truncate(self.rows.len());
        self.filter_keys.extend(
            self.rows[self.filter_keys.len()..]
                .iter()
                .map(|t| fold(&format!("{} {}", t.artist, t.name))),
        );
        let words: Vec<_> = needle.split_whitespace().collect();
        if words.is_empty() {
            return;
        }
        self.filtered.extend(
            self.filter_keys
                .iter()
                .enumerate()
                .filter_map(|(i, haystack)| {
                    words
                        .iter()
                        .copied()
                        .all(|word| haystack.contains(word))
                        .then_some(i)
                }),
        );
    }
    pub fn display_len(&self) -> usize {
        if self.filter.trim().is_empty() {
            self.rows.len()
        } else {
            self.filtered.len()
        }
    }
    pub fn display_rows(&self) -> impl Iterator<Item = (usize, &Song)> {
        (0..self.display_len()).filter_map(|n| {
            let i = if self.filter.trim().is_empty() {
                n
            } else {
                self.filtered[n]
            };
            self.rows.get(i).map(|s| (i, s))
        })
    }
    pub fn play_first(&mut self) {
        let first = self.display_rows().next().map(|s| s.0);
        if let Some(i) = first {
            self.open_row(i)
        }
    }
    pub fn remove_local(&mut self, i: usize) {
        let Some(t) = self.rows.get(i).filter(|s| s.local()) else {
            return;
        };
        let key = t.link.clone();
        let current = self.song().map(|t| t.link.clone());
        self.settings.files.retain(|t| t.link != key);
        self.rows.retain(|t| t.link != key);
        self.queue.retain(|t| t.link != key);
        self.index = self
            .queue
            .iter()
            .position(|t| Some(&t.link) == current.as_ref());
        if current == Some(key) {
            self.audio = None;
            self.ready = false;
            self.play = false;
            self.elapsed = 0.;
            self.length = 0.;
            self.lyrics = Lyrics::default();
            self.meter = core::Meter::default();
            let _ = unsafe { SetWindowTextW(self.hwnd, &HSTRING::from("面倒")) };
        }
        self.scroll = self.scroll.min(self.rows.len().saturating_sub(1));
        self.save();
    }
    pub fn go_back(&mut self) {
        let offset = self.previous_scroll;
        self.tab(&self.tab.clone());
        self.scroll = offset.min(self.rows.len().saturating_sub(1));
    }
    pub fn reload(&mut self) {
        if self.likes_page() {
            self.refresh_likes();
            return;
        }
        self.cache.remove(&self.route);
        if self.tab == "Wave" {
            self.stop_station()
        }
        if let Some(t) = &self.detail {
            self.catalog(&t.link.clone()["https://soundcloud.com".len()..], "detail")
        } else {
            self.tab(&self.tab.clone())
        }
    }
    pub(super) fn catalog(&mut self, route: &str, mode: &str) {
        self.library.close();
        self.scroll = 0;
        self.scans = 0;
        self.route = route.to_owned();
        self.search_script = script(route, mode);
        self.rows.clear();
        self.loading = false;
        self.exhausted = false;
        self.pages = 0;
        if let Some((at, data, page)) = self.cache.get(route)
            && self.now() - at < if mode == "search" { 180000 } else { 600000 }
        {
            self.rows = data.clone();
            self.pages = *page;
            self.refilter();
            if self.tab == "Wave" {
                self.wave()
            }
            return;
        }
        self.navigate();
    }
    pub(super) fn navigate(&mut self) {
        self.loading = true;
        self.replayed = 0;
        self.stable_scans = 0;
        self.next_scan = self.now() + 120;
        self.scans = 0;
        if let Err(e) = self.library.open(
            self.hwnd,
            &self.settings.root.join("Cloud/Site"),
            format!("https://soundcloud.com{}", self.route),
            false,
        ) {
            self.loading = false;
            self.say(format!("SoundCloud の起動に失敗しました（{:?}）", e.code()))
        }
    }
    pub fn more(&mut self) {
        if self.likes_page() {
            if self.likes_stalled() {
                self.refresh_likes()
            }
            return;
        }
        if self.loading
            || self.route.is_empty()
            || self.login
            || self.connecting
            || self.tab == "Wave"
        {
            return;
        }
        self.stable_scans = 0;
        self.pages = self.rows.len();
        self.exhausted = false;
        // The old document was released after the previous page. Reopen
        // and scroll past the known prefix while keeping the rows visible.
        self.navigate();
    }
    fn completed(&mut self) {
        self.library.close();
        self.loading = false;
        self.exhausted = self.rows.len() <= self.pages;
        if self.tab == "Wave" && self.rows.is_empty() {
            self.wave();
            return;
        }
        if self.rows.is_empty()
            && (self.tab == "Artist" || self.tab == "Search" && self.artists.strip())
        {
            return;
        }
        if self.rows.is_empty() {
            self.say(if self.tab == "Search" {
                "該当する楽曲はありません"
            } else {
                "楽曲を取得できません。接続と利用者名を確認してください"
            });
            return;
        }
        if self.cache.len() >= 12
            && let Some(old) = self
                .cache
                .iter()
                .min_by_key(|(_, v)| v.0)
                .map(|(k, _)| k.clone())
        {
            self.cache.remove(&old);
        }
        self.cache.insert(
            self.route.clone(),
            (self.now(), self.rows.clone(), self.pages),
        );
        if self.tab == "Wave" {
            self.wave()
        }
    }
    pub(super) fn catalog_tick(&mut self, now: i64) {
        for msg in self.library.tick() {
            if msg == "cleared" || msg == "clear failed" {
                self.library.close();
                self.say(if msg == "cleared" {
                    "認証情報を削除しました"
                } else {
                    "SoundCloud の認証情報を削除できません"
                });
                return;
            }
            if msg == "WebView2 error" {
                self.loading = false;
                self.login = false;
                self.say("SoundCloud を開けません");
                return;
            }
            let msg = self.artist_results(msg);
            if self.login {
                self.place_login();
                if let Some(user) = msg.as_str().and_then(handle) {
                    self.reset_likes(false);
                    self.hearts.signed_in = true;
                    self.settings.account = user.clone();
                    self.account = user;
                    self.cache.clear();
                    self.save();
                    self.tab(&self.last_tab.clone());
                    break;
                }
            } else if self.loading
                && !(self.tab == "Wave" && self.station.active)
                && let Ok(rows) = serde_json::from_value::<Vec<Song>>(msg)
            {
                let before = self.rows.len();
                let count = rows.len();
                // Reopening a deep list can take many scrolls. Time out only
                // when the document stops recovering the known prefix.
                if self.pages > 0 && count > self.replayed && count <= self.pages {
                    self.replayed = count;
                    self.scans = 0;
                    self.stable_scans = 0;
                }
                merge(&mut self.rows, rows);
                self.refilter();
                // SoundCloud first exposes a short album preview. A bottom scroll
                // wakes its lazy track list. Wait for several identical counts.
                self.stable_scans = if before == self.rows.len() && count > 0 {
                    self.stable_scans + 1
                } else {
                    0
                };
                let detail = self.detail.is_some() || self.artists.album.is_some();
                if detail && self.stable_scans == 1 {
                    self.library.eval(web::SCROLL)
                }
                if self.rows.len() > self.pages
                    && self.scans >= 5
                    && self.stable_scans >= if detail { 6 } else { 2 }
                {
                    self.completed();
                    break;
                }
                if self.pages > 0
                    && self.rows.len() <= self.pages
                    && count > 0
                    && self.scans % 3 == 0
                {
                    self.library.eval(web::SCROLL)
                }
                if self.scans >= 16
                    && self.stable_scans >= 3
                    && self.pages > 0
                    && count >= self.pages
                    && before == self.rows.len()
                {
                    self.completed();
                    break;
                }
            }
        }
        if self.login {
            self.place_login()
        }
        if now >= self.next_scan
            && (self.login || self.loading && !(self.tab == "Wave" && self.station.active))
        {
            // Probe a warm search/list sooner. Preserve the slower settling
            // interval for lazy album tracks, pagination and artist metadata.
            let first_page = !self.login
                && self.pages == 0
                && self.detail.is_none()
                && matches!(
                    self.tab.as_str(),
                    "Search" | "Likes" | "Daily" | "Weekly" | "Sets"
                );
            self.next_scan = now
                + if first_page && self.scans < 4 && self.rows.is_empty() {
                    160
                } else {
                    350
                };
            if self.login {
                self.library.eval("location.origin==='https://soundcloud.com' ? document.querySelector('a.header__userNavUsername,a.userNav__username,.header__userNav a[href^=\"/\"]')?.pathname?.slice(1) : null")
            } else if self.scans > 54 {
                self.completed()
            } else {
                self.scans += 1;
                self.library.eval(&self.search_script)
            }
        }
        // Empty artist pages, cancelled navigation and failed loads may
        // finish without completed(). Let the asynchronous sign-out finish.
        if !self.loading
            && !self.login
            && self.library.target != "about:blank"
            && !self.library.target.is_empty()
        {
            self.library.close();
        }
    }
}
