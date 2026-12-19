//! The likes reader owns its WebView. Navigating the visible catalog or
//! editing the query never cancels a page or sends search text to SoundCloud.
mod store;
use super::*;
use std::borrow::Borrow;
use std::collections::HashSet;
use std::hash::{Hash, Hasher};
use std::time::{SystemTime, UNIX_EPOCH};

// Link-based membership without retaining another copy of every URL.
#[derive(Clone)]
struct ByLink(Song);
impl Borrow<str> for ByLink {
    fn borrow(&self) -> &str {
        &self.0.link
    }
}
impl Hash for ByLink {
    fn hash<H: Hasher>(&self, state: &mut H) {
        self.0.link.hash(state)
    }
}
impl PartialEq for ByLink {
    fn eq(&self, other: &Self) -> bool {
        self.0.link == other.0.link
    }
}
impl Eq for ByLink {}

fn next_sync(synced: i64, now: i64) -> i64 {
    let age = timestamp().saturating_sub(synced);
    if age >= 600 {
        0
    } else {
        now + (600 - age.max(0)) * 1000
    }
}

fn timestamp() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs() as i64
}

#[derive(Default, Deserialize, Serialize, Clone)]
struct Snapshot {
    // Timestamp of a confirmed end, never of a timeout or partial checkpoint.
    complete_at: i64,
    #[serde(default)]
    synced: i64,
    tracks: Vec<Song>,
}

#[derive(Deserialize)]
struct Page {
    items: Vec<Song>,
    end: bool,
    empty: bool,
}

#[derive(Default)]
struct Scan {
    reader: Browser,
    script: String,
    next: i64,
    progress: i64,
    seen: HashSet<ByLink>,
    fresh: Vec<Song>,
    // Changes confirmed in another WebView supersede stale cards in this one.
    changed: HashSet<String>,
    incremental: bool,
}

#[derive(Default)]
pub(super) struct Likes {
    path: PathBuf,
    data: Snapshot,
    known: HashSet<ByLink>,
    scan: Option<Scan>,
    next: i64,
    failed: bool,
    dirty: bool,
    // Never replace an unreadable database with a partial page or a stale JSON backup.
    read_failed: bool,
    checkpoint: i64,
    writer: Option<Receiver<bool>>,
}

fn valid(song: &Song) -> bool {
    !song.name.trim().is_empty()
        && !song.local()
        && url::Url::parse(&song.link).is_ok_and(|url| {
            let path: Vec<_> = url.path().trim_matches('/').split('/').collect();
            matches!(path.as_slice(), [_, _] | [_, "sets", _])
                && handle(path[0]).is_some()
                && path.last().is_some_and(|p| !p.is_empty())
        })
}

impl Snapshot {
    fn save(&self, path: &Path) -> bool {
        store::save(path, self).is_ok()
    }
}
impl Likes {
    fn read(path: PathBuf) -> Self {
        // Import a v1 JSON checkpoint once. Keep it as a rollback copy.
        let (mut data, dirty, read_failed) = match store::load(&path) {
            Ok(data) => (data, false, false),
            Err(_) if path.metadata().is_ok_and(|m| m.len() > 0) => {
                (Snapshot::default(), false, true)
            }
            Err(_) => match fs::File::open(path.with_extension("json"))
                .ok()
                .and_then(|file| serde_json::from_reader(std::io::BufReader::new(file)).ok())
            {
                Some(legacy) => (legacy, true, false),
                None => (Snapshot::default(), false, false),
            },
        };
        let mut known = HashSet::new();
        data.tracks
            .retain(|t| valid(t) && known.insert(ByLink(t.clone())));
        Self {
            path,
            data,
            known,
            dirty,
            read_failed,
            ..Self::default()
        }
    }

    fn flush(&mut self) {
        if let Some(writer) = self.writer.take() {
            self.dirty |= writer.recv() != Ok(true);
        }
        if self.dirty && !self.read_failed && !self.path.as_os_str().is_empty() {
            self.dirty = !self.data.save(&self.path);
        }
    }

    fn checkpoint(&mut self, now: i64) {
        if let Some(writer) = &self.writer {
            match writer.try_recv() {
                Err(std::sync::mpsc::TryRecvError::Empty) => return,
                result => {
                    self.dirty |= result != Ok(true);
                    self.writer = None;
                }
            }
        }
        if self.dirty && !self.read_failed && now >= self.checkpoint {
            let snapshot = self.data.clone();
            let path = self.path.clone();
            self.writer = Some(net::job(move || snapshot.save(&path)));
            self.dirty = false;
            self.checkpoint = now + 15000;
        }
    }

    fn begin(&mut self, hwnd: HWND, profile: &Profile, now: i64, force: bool) {
        let route = format!("/{}/likes", profile.account);
        let list = catalog::script(&route, "likes").replace(
            "document.querySelectorAll(selector)",
            "pending(selector, rows)",
        );
        let mut scan = Scan {
            script: include_str!("likes.js")
                .replace("ROUTE", &json!(route).to_string())
                .replace("LIST;", &format!("({list});")),
            next: now + 200,
            progress: now,
            incremental: !force
                && self.data.complete_at != 0
                && timestamp().saturating_sub(self.data.complete_at) < 86400,
            ..Default::default()
        };
        if scan
            .reader
            .open(
                hwnd,
                &profile.root.join("Cloud/Site"),
                format!("https://soundcloud.com{route}"),
                false,
            )
            .is_err()
        {
            self.stall(now);
            return;
        }
        self.failed = false;
        self.scan = Some(scan);
    }

    fn stall(&mut self, now: i64) {
        // Keep all previously searchable tracks. A stalled page is not proof
        // that older likes were deleted.
        self.scan = None;
        self.failed = true;
        self.next = now + 300000;
        self.checkpoint = 0;
    }

    fn change(&mut self, mut song: Song, liked: bool) {
        if !valid(&song) {
            return;
        }
        self.data.tracks.retain(|t| t.link != song.link);
        if song.is_liked != liked {
            Arc::make_mut(&mut song).is_liked = liked;
        }
        if let Some(scan) = &mut self.scan {
            scan.changed.insert(song.link.clone());
            scan.fresh.retain(|t| t.link != song.link);
            if liked {
                scan.fresh.insert(0, song.clone());
            }
        }
        if liked {
            self.known.replace(ByLink(song.clone()));
            self.data.tracks.insert(0, song);
        } else {
            self.known.remove(song.link.as_str());
        }
        self.dirty = true;
        self.checkpoint = 0;
    }

    fn accept(&mut self, page: Page, now: i64) {
        let Some(scan) = &mut self.scan else { return };
        for mut song in page.items {
            if !valid(&song) || scan.changed.contains(&song.link) {
                continue;
            }
            if !song.artwork.is_empty() && crate::covers::validate(&song.artwork).is_none() {
                Arc::make_mut(&mut song).artwork.clear();
            }
            if let Some(old) = self.known.get(song.link.as_str()) {
                if song.artwork.is_empty() && !old.0.artwork.is_empty() {
                    Arc::make_mut(&mut song).artwork.clone_from(&old.0.artwork);
                }
                if old.0 == song {
                    song = old.0.clone();
                }
            }
            // The same DOM card can receive its image after the title.
            // Patch both the in-flight ordering and the checkpoint so a
            // timeout never loses an address already observed.
            if !song.artwork.is_empty()
                && let Some(old) = self.known.get(song.link.as_str())
                && old.0.artwork.is_empty()
            {
                let mut patched = old.0.clone();
                Arc::make_mut(&mut patched)
                    .artwork
                    .clone_from(&song.artwork);
                if let Some(t) = self.data.tracks.iter_mut().find(|t| t.link == song.link) {
                    *t = patched.clone();
                }
                self.known.replace(ByLink(patched.clone()));
                self.dirty = true;
                if patched == song {
                    song = patched;
                }
            }
            if !scan.seen.insert(ByLink(song.clone())) {
                if !song.artwork.is_empty()
                    && let Some(t) = scan.fresh.iter_mut().find(|t| t.link == song.link)
                    && t.artwork.is_empty()
                {
                    if t.name == song.name
                        && t.artist == song.artist
                        && t.is_liked == song.is_liked
                        && t.is_playlist == song.is_playlist
                    {
                        *t = song;
                    } else {
                        Arc::make_mut(t).artwork.clone_from(&song.artwork);
                    }
                    scan.seen.replace(ByLink(t.clone()));
                }
                continue;
            }
            scan.progress = now;
            if self.known.insert(ByLink(song.clone())) {
                self.data.tracks.push(song.clone());
                self.dirty = true;
            }
            scan.fresh.push(song);
        }
        let end = page.end && !scan.fresh.is_empty() || page.empty && scan.fresh.is_empty();
        if !end {
            // A recent complete cache needs only the new prefix. Require a
            // consecutive match with the old head, not just a single duplicate.
            if !scan.incremental || scan.fresh.len() < 10 {
                return;
            }
            let Some(head) = self.data.tracks.get(..10) else {
                return;
            };
            if !scan
                .fresh
                .windows(10)
                .any(|window| window.iter().zip(head).all(|(a, b)| a.link == b.link))
            {
                return;
            }
            scan.fresh.extend(
                self.data
                    .tracks
                    .iter()
                    .skip(10)
                    .filter(|s| {
                        !scan.seen.contains(s.link.as_str()) && !scan.changed.contains(&s.link)
                    })
                    .cloned(),
            );
        } else {
            self.read_failed = false;
            self.data.complete_at = timestamp();
        }
        self.data.tracks = std::mem::take(&mut scan.fresh);
        self.data.synced = timestamp();
        self.known = self.data.tracks.iter().cloned().map(ByLink).collect();
        self.scan = None;
        self.next = now + 600000;
        self.dirty = true;
        self.checkpoint = 0;
    }

    fn poll(&mut self, now: i64) {
        let Some(scan) = &mut self.scan else { return };
        for message in scan.reader.tick() {
            if message == "WebView2 error" {
                self.stall(now);
                return;
            }
            if let Ok(page) = serde_json::from_value(message) {
                self.accept(page, now);
            }
        }
        let Some(scan) = &mut self.scan else { return };
        if now - scan.progress > 25000 {
            self.stall(now);
        } else if now >= scan.next {
            scan.next = now + 450;
            scan.reader.eval(&scan.script);
        }
    }
}

impl Player {
    pub fn likes_page(&self) -> bool {
        self.tab == "Likes" && self.detail.is_none() && !self.connecting && !self.login
    }
    pub fn syncing_likes(&self) -> bool {
        self.likes.scan.is_some()
    }
    pub fn likes_stalled(&self) -> bool {
        self.likes.failed
    }
    pub fn flush_likes(&mut self) {
        self.likes.flush();
    }
    pub(super) fn reset_likes(&mut self, forget: bool) {
        self.like.close();
        self.like_task = None;
        self.confirmed_likes.clear();
        self.likes.flush();
        if forget && let Some(path) = self.likes_path() {
            let _ = fs::remove_file(path.with_extension("json"));
            let _ = fs::remove_file(path);
        }
        self.likes = Likes::default();
    }
    fn likes_path(&self) -> Option<PathBuf> {
        handle(&self.settings.account)
            .map(|id| self.settings.root.join(format!("Cloud/likes-{id}.sqlite3")))
    }
    fn ensure_likes(&mut self) {
        if self.likes.path.as_os_str().is_empty()
            && let Some(path) = self.likes_path()
        {
            let next = self.likes.next;
            let failed = self.likes.failed;
            self.likes = Likes::read(path);
            self.likes.failed = failed;
            self.likes.next = if self.likes.read_failed {
                0
            } else {
                next.max(next_sync(self.likes.data.synced, self.now()))
            };
            // The queue may still own tracks after the list was evicted.
            if !self.queue.is_empty() && !self.likes.data.tracks.is_empty() {
                let queue: HashMap<_, _> =
                    self.queue.iter().map(|s| (s.link.as_str(), s)).collect();
                for song in &mut self.likes.data.tracks {
                    if let Some(&shared) = queue.get(song.link.as_str())
                        && shared == song
                    {
                        *song = shared.clone();
                        self.likes.known.replace(ByLink(shared.clone()));
                    }
                }
            }
        }
    }
    pub(super) fn wave_likes(&self) -> Vec<Song> {
        if !self.likes.path.as_os_str().is_empty() {
            return self
                .likes
                .data
                .tracks
                .iter()
                .filter(|s| !s.is_playlist)
                .take(80)
                .cloned()
                .collect();
        }
        self.likes_path()
            .and_then(|p| store::seeds(&p).ok())
            .unwrap_or_default()
    }
    pub(super) fn show_likes(&mut self) {
        self.ensure_likes();
        self.route = format!("/{}/likes", self.settings.account);
        self.loading = false;
        self.exhausted = true;
        self.rows.clone_from(&self.likes.data.tracks);
        self.refilter();
        self.scroll = self.scroll.min(self.display_len().saturating_sub(1));
    }
    pub(super) fn refresh_likes(&mut self) {
        self.ensure_likes();
        if !self.offline && !self.settings.account.is_empty() {
            self.likes
                .begin(self.hwnd, &self.settings, self.now(), true);
        }
    }
    pub(super) fn update_like(&mut self, song: Song, liked: bool) {
        self.confirmed_likes.insert(song.link.clone(), liked);
        self.ensure_likes();
        if self.likes.path.as_os_str().is_empty() {
            return;
        }
        self.likes.change(song, liked);
        if self.likes_page() {
            self.show_likes();
        }
    }
    pub(super) fn likes_tick(&mut self, now: i64) {
        if self.offline || self.login || self.settings.account.is_empty() {
            return;
        }
        if now < 2000 && !self.likes_page() {
            return;
        }
        if self.likes.path.as_os_str().is_empty() {
            if self.connecting || now < self.likes.next {
                return;
            }
            if let Some(path) = self.likes_path()
                && let Some(synced) = store::last_sync(&path)
            {
                self.likes.next = next_sync(synced, now);
                if self.likes.next > now {
                    return;
                }
            }
            self.ensure_likes();
        }
        if self.likes.scan.is_none() && now >= self.likes.next && !self.connecting {
            self.likes.begin(self.hwnd, &self.settings, now, false);
        }
        let before = self.likes.data.tracks.len();
        let scanning = self.syncing_likes();
        self.likes.poll(now);
        if self.likes_page() && scanning {
            if !self.syncing_likes() {
                self.show_likes();
            } else if self.likes.data.tracks.len() > before {
                self.rows
                    .extend_from_slice(&self.likes.data.tracks[before..]);
                self.filter_input();
            }
        }
        self.likes.checkpoint(now);
        // No resident catalog between syncs unless the user is browsing it.
        if !self.likes_page()
            && self.likes.scan.is_none()
            && !self.likes.dirty
            && !self.likes.read_failed
            && self.likes.writer.is_none()
            && self.likes.next > now
        {
            self.likes = Likes {
                next: self.likes.next,
                failed: self.likes.failed,
                ..Likes::default()
            };
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn track(n: usize) -> Song {
        Arc::new(Track {
            name: format!("Трек {n}"),
            artist: "Ёлка".into(),
            link: format!("https://soundcloud.com/example/song-{n}"),
            ..Default::default()
        })
    }

    fn page(range: std::ops::Range<usize>, end: bool) -> Page {
        Page {
            items: range.map(track).collect(),
            end,
            empty: false,
        }
    }

    #[test]
    fn heart_follows_pending_and_confirmed_changes_across_lists() {
        let mut p = Player::new(HWND::default(), Profile::default(), 1190, 838, true);
        let stale = track(1);
        p.like_task = Some((track(1), true, false));
        assert!(p.liked(&stale));
        assert!(!p.liked(&track(2)));
        p.like_task = None;
        assert!(!p.liked(&stale));
        p.update_like(track(1), true);
        assert!(p.liked(&stale));
        p.like_task = Some((track(1), false, true));
        assert!(!p.liked(&stale));
        p.like_task = None;
        assert!(p.liked(&stale));
        p.update_like(track(1), false);
        assert!(!p.liked(&stale));
        p.update_like(track(1), true);
        p.reset_likes(false);
        assert!(!p.liked(&stale));
    }

    #[test]
    fn search_across_pages_cache_and_profiles() {
        let root = std::env::temp_dir().join(format!(
            "vpadlu-likes-{}-{}",
            std::process::id(),
            timestamp()
        ));
        let mut settings = Profile::read(root.clone());
        settings.account = "first".into();
        let mut p = Player::new(HWND::default(), settings, 1190, 838, true);
        p.tab("Likes");
        p.likes.scan = Some(Scan::default());
        p.likes.accept(page(0..10, false), 10);
        p.show_likes();
        p.action("LikesQuery");
        p.type_text("елка 9999");
        assert_eq!(p.display_len(), 0);
        p.likes.accept(page(9..10000, true), 20);
        p.show_likes();
        assert_eq!(p.rows.len(), 10000);
        assert_eq!(p.filtered, [9999]);
        p.queue = p.rows.clone();
        assert!(
            p.rows
                .iter()
                .zip(&p.likes.data.tracks)
                .all(|(a, b)| Arc::ptr_eq(a, b))
        );
        assert!(p.rows.iter().zip(&p.queue).all(|(a, b)| Arc::ptr_eq(a, b)));
        p.likes.checkpoint(21);
        p.flush_likes();
        assert_eq!(store::seeds(&p.likes.path).unwrap().len(), 80);
        p.tab("Home");
        p.offline = false;
        p.likes_tick(3000);
        p.offline = true;
        assert!(p.likes.data.tracks.is_empty());
        assert!(p.likes.known.is_empty());
        assert_eq!(p.queue.len(), 10000);
        p.tab("Likes");
        assert_eq!(p.rows.len(), 10000);
        assert!(p.rows.iter().zip(&p.queue).all(|(a, b)| Arc::ptr_eq(a, b)));
        Arc::make_mut(&mut p.queue[0]).name = "Updated".into();
        assert_eq!(p.rows[0].name, "Трек 0");
        assert!(Arc::ptr_eq(&p.queue[1], &p.rows[1]));
        p.queue.clear();
        p.reset_likes(false);
        p.settings.account = "second".into();
        p.tab("Likes");
        assert!(p.rows.is_empty());
        p.reset_likes(false);
        p.settings.account = "first".into();
        p.tab("Likes");
        assert_eq!(p.rows[9999].link, track(9999).link);
        p.action("LikesQuery");
        p.type_text("9999");
        p.update_like(track(9999), false);
        assert_eq!(p.display_len(), 0);
        p.update_like(track(9999), true);
        assert_eq!(p.filtered, [0]);
        p.reset_likes(true);
        assert!(!p.likes_path().unwrap().exists());
        let _ = fs::remove_dir(root.join("Cloud"));
        let _ = fs::remove_dir(root);
    }

    #[test]
    fn migrate_once_and_rollback_failed_write() {
        let root = std::env::temp_dir().join(format!(
            "vpadlu-migrate-{}-{}",
            std::process::id(),
            timestamp()
        ));
        fs::create_dir(&root).unwrap();
        let db = root.join("likes-first.sqlite3");
        let legacy = db.with_extension("json");
        fs::write(
            &legacy,
            serde_json::to_vec(&json!({
                "complete_at": 123, "tracks": [track(0), track(1), track(1)]
            }))
            .unwrap(),
        )
        .unwrap();
        let mut likes = Likes::read(db.clone());
        assert!(likes.dirty);
        likes.flush();
        assert!(!likes.dirty);
        assert_eq!(store::load(&db).unwrap().tracks.len(), 2);
        likes.change(track(0), false);
        likes.flush();
        let mut likes = Likes::read(db.clone());
        assert_eq!(likes.data.tracks, vec![track(1)]);
        assert_eq!(likes.data.complete_at, 123);
        rusqlite::Connection::open(&db)
            .unwrap()
            .execute_batch(
                "CREATE TRIGGER reject_update BEFORE INSERT ON state
             BEGIN SELECT RAISE(ABORT, 'test'); END;",
            )
            .unwrap();
        likes.change(track(2), true);
        likes.flush();
        assert!(likes.dirty);
        assert_eq!(store::load(&db).unwrap().tracks, vec![track(1)]);
        fs::write(&db, b"broken database").unwrap();
        let mut broken = Likes::read(db.clone());
        assert!(broken.read_failed && broken.data.tracks.is_empty());
        broken.change(track(3), true);
        broken.flush();
        assert_eq!(fs::read(&db).unwrap(), b"broken database");
        fs::remove_file(db).unwrap();
        fs::remove_file(legacy).unwrap();
        fs::remove_dir(root).unwrap();
    }

    #[test]
    fn late_artwork_upgrades_the_existing_card() {
        let mut likes = Likes {
            scan: Some(Scan::default()),
            ..Default::default()
        };
        likes.accept(page(0..3, false), 0);
        let mut patch = page(1..2, false);
        let url = "https://i1.sndcdn.com/test-large.jpg";
        Arc::make_mut(&mut patch.items[0]).artwork = url.into();
        likes.accept(patch, 1);
        assert_eq!(likes.data.tracks[1].artwork, url);
        likes.accept(page(2..4, true), 2);
        assert_eq!(likes.data.tracks.len(), 4);
        assert_eq!(likes.data.tracks[1].artwork, url);
        assert_eq!(likes.data.tracks[1].link, track(1).link);
    }

    #[test]
    fn no_lost_tail_or_resurrected_unlikes() {
        let mut likes = Likes {
            scan: Some(Scan::default()),
            ..Default::default()
        };
        likes.accept(page(0..80, true), 10);
        likes.scan = Some(Scan::default());
        likes.accept(page(0..10, false), 20);
        likes.stall(30);
        assert_eq!(likes.data.tracks.len(), 80);
        likes.scan = Some(Scan {
            incremental: true,
            ..Default::default()
        });
        likes.accept(page(80..83, false), 40);
        likes.accept(page(0..13, false), 50);
        assert!(likes.scan.is_none());
        assert_eq!(likes.data.tracks.len(), 83);
        assert_eq!(likes.data.tracks[0].link, track(80).link);
        assert_eq!(likes.data.tracks[82].link, track(79).link);
        likes.scan = Some(Scan::default());
        likes.accept(page(0..10, false), 60);
        likes.change(track(12), false);
        likes.change(track(88), true);
        likes.accept(page(8..20, true), 70);
        assert_eq!(likes.data.tracks.len(), 20);
        assert_eq!(likes.data.tracks[0].link, track(88).link);
        assert!(!likes.known.contains(track(12).link.as_str()));
        assert!(!likes.known.contains(track(79).link.as_str()));
        likes.scan = Some(Scan::default());
        likes.accept(
            Page {
                items: vec![],
                empty: true,
                end: false,
            },
            80,
        );
        assert!(likes.data.tracks.is_empty());
    }
}
