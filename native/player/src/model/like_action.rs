//! Serialize heart changes in one temporary catalogue WebView. Only a
//! stable, read-only observation may be committed to the local collection.
use super::*;
use std::collections::VecDeque;

#[derive(Default)]
pub(super) struct Hearts {
    pub(super) signed_in: bool,
    queue: VecDeque<(Song, bool)>,
    active: Option<Change>,
    page: Browser,
}

#[derive(Debug, PartialEq, Eq, Clone, Copy)]
enum Phase {
    Read,
    AwaitClick,
    Settle,
    Verify,
}

struct Change {
    song: Song,
    want: bool,
    path: String,
    search: bool,
    phase: Phase,
    since: i64,
    next: i64,
    last: String,
    stable: u8,
}

#[derive(Debug, PartialEq, Eq)]
enum Step {
    Wait,
    Click,
    Open,
    Done,
    Fail(&'static str),
}

const LOGIN: &str = "音楽庫から SoundCloud にログインしてください";
const UNAVAILABLE: &str = "この曲では SoundCloud のいいねを利用できません";
const NOT_FOUND: &str = "SoundCloud でこの曲のいいねボタンが見つかりません";
const UNCONFIRMED: &str = "SoundCloud に変更が反映されませんでした。愛聴曲を更新してください";
const WEB_ERROR: &str = "SoundCloud を開けません";

impl Change {
    fn new(song: Song, want: bool, now: i64) -> Option<Self> {
        let url = url::Url::parse(&song.link).ok()?;
        let path = url.path().trim_end_matches('/').to_owned();
        if path.split('/').count() != 3 || path.contains("//") {
            return None;
        }
        Some(Self {
            song,
            want,
            path,
            search: false,
            phase: Phase::Read,
            since: now,
            next: now + 250,
            last: String::new(),
            stable: 0,
        })
    }

    fn url(&self) -> String {
        if self.search {
            format!(
                "https://soundcloud.com/search/sounds?q={}",
                web::encode(&self.song.name)
            )
        } else {
            self.song.link.clone()
        }
    }

    fn script(&self, signed_in: bool, click: bool) -> String {
        // LikeControl rechecks the exact permalink and current value in
        // the same JS turn as the click. A null desired value only reads.
        let desired = click.then_some(self.want);
        format!(
            "({})(document,location,{},{},{signed_in},{})",
            web::LIKE,
            json!(self.path),
            json!(desired),
            self.search
        )
    }

    fn reopen(&mut self, now: i64) -> Step {
        self.since = now;
        self.next = now + 250;
        self.stable = 0;
        self.last.clear();
        Step::Open
    }

    fn advance(&mut self, now: i64, result: Option<&str>) -> Step {
        if result == Some("WebView2 error") {
            return Step::Fail(WEB_ERROR);
        }
        let elapsed = now - self.since;
        match self.phase {
            Phase::AwaitClick => {
                // Older read callbacks can still arrive. Only a click can
                // return "sent". A missing callback never permits a retry.
                if result == Some("sent") || elapsed >= 3000 {
                    self.phase = Phase::Settle;
                    self.since = now;
                }
                return Step::Wait;
            }
            Phase::Settle if elapsed < 1500 => return Step::Wait,
            Phase::Settle => {
                self.phase = Phase::Verify;
                return self.reopen(now);
            }
            Phase::Read | Phase::Verify => {}
        }
        if let Some(state) = result {
            if state != self.last {
                self.last = state.to_owned();
                self.stable = 0;
            }
            self.stable = self.stable.saturating_add(1);
            match state {
                "login" if self.stable >= 10 => return Step::Fail(LOGIN),
                "disabled" if self.stable >= 8 => return Step::Fail(UNAVAILABLE),
                "liked" | "clear" if self.stable >= 3 && (state == "liked" || elapsed >= 1800) => {
                    if (state == "liked") == self.want {
                        return Step::Done;
                    }
                    if self.phase == Phase::Read {
                        self.phase = Phase::AwaitClick;
                        self.since = now;
                        return Step::Click;
                    }
                }
                _ => {}
            }
        }
        if elapsed < 10000 {
            return Step::Wait;
        }
        match self.last.as_str() {
            "login" => Step::Fail(LOGIN),
            "disabled" => Step::Fail(UNAVAILABLE),
            _ if !self.search && !self.song.name.trim().is_empty() => {
                self.search = true;
                self.reopen(now)
            }
            _ if self.phase == Phase::Read => Step::Fail(NOT_FOUND),
            _ => Step::Fail(UNCONFIRMED),
        }
    }
}

impl Player {
    pub fn liked(&self, track: &Track) -> bool {
        if let Some((_, want)) = self.hearts.queue.iter().find(|(t, _)| t.link == track.link) {
            return *want;
        }
        if let Some(change) = &self.hearts.active
            && change.song.link == track.link
        {
            return change.want;
        }
        self.confirmed_likes
            .get(&track.link)
            .copied()
            .unwrap_or(track.is_liked)
    }

    pub fn like(&mut self, song: Song) {
        if song.local() || song.is_playlist {
            return;
        }
        // Two opposite requests waiting for the same track cancel out.
        if let Some(i) = self
            .hearts
            .queue
            .iter()
            .position(|(t, _)| t.link == song.link)
        {
            self.hearts.queue.remove(i);
        } else {
            let want = !self.liked(&song);
            self.hearts.queue.push_back((song, want));
        }
    }

    fn confirm_heart(&mut self, song: Song, want: bool) {
        let mut updated = song.clone();
        Arc::make_mut(&mut updated).is_liked = want;
        for t in self
            .rows
            .iter_mut()
            .chain(self.queue.iter_mut())
            .filter(|t| t.link == song.link)
        {
            if *t == song {
                *t = updated.clone();
            } else if t.is_liked != want {
                Arc::make_mut(t).is_liked = want;
            }
        }
        self.cache.clear();
        self.update_like(updated, want);
    }

    pub(super) fn heart_tick(&mut self, now: i64) {
        let hearts = &mut self.hearts;
        let (mut change, mut step) = if let Some(mut change) = hearts.active.take() {
            let results = hearts.page.tick();
            let step = change.advance(now, results.last().map(net::text));
            (change, step)
        } else if let Some((song, want)) = hearts.queue.pop_front() {
            let Some(change) = Change::new(song, want, now) else {
                self.say(NOT_FOUND);
                return;
            };
            (change, Step::Open)
        } else {
            return;
        };
        if step == Step::Open {
            // A new document cannot return an optimistic button state or
            // an outstanding callback from the previous page.
            hearts.page.close();
            if hearts
                .page
                .open(
                    self.hwnd,
                    &self.settings.root.join("Cloud/Site"),
                    change.url(),
                    false,
                )
                .is_err()
            {
                step = Step::Fail(WEB_ERROR);
            }
        }
        match step {
            Step::Done => {
                hearts.signed_in = true;
                hearts.page.close();
                self.confirm_heart(change.song, change.want);
                return;
            }
            Step::Fail(message) => {
                hearts.page.close();
                if message == LOGIN || message == WEB_ERROR {
                    *hearts = Hearts::default();
                }
                self.say(message);
                return;
            }
            Step::Click => hearts.page.eval(&change.script(hearts.signed_in, true)),
            Step::Wait
                if matches!(change.phase, Phase::Read | Phase::Verify) && now >= change.next =>
            {
                change.next = now + 260;
                hearts.page.eval(&change.script(hearts.signed_in, false));
            }
            _ => {}
        }
        hearts.active = Some(change);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn track(id: &str) -> Song {
        Arc::new(Track {
            name: "same name".into(),
            link: format!("https://soundcloud.com/artist/{id}?in=playlist#time"),
            ..Default::default()
        })
    }

    fn sample(job: &mut Change, start: i64, state: &str) -> Step {
        for i in [0, 260] {
            assert_eq!(job.advance(start + i, Some(state)), Step::Wait);
        }
        job.advance(start + 520, Some(state))
    }

    #[test]
    fn both_directions_click_once_and_require_a_fresh_page() {
        for (want, before, after) in [(true, "clear", "liked"), (false, "liked", "clear")] {
            let mut job = Change::new(track("song"), want, 0).unwrap();
            assert_eq!(job.path, "/artist/song");
            assert_eq!(sample(&mut job, 250, "login"), Step::Wait);
            assert_eq!(sample(&mut job, 1000, "clear"), Step::Wait);
            assert_eq!(job.advance(1650, Some("wait")), Step::Wait);
            assert_eq!(sample(&mut job, 1900, before), Step::Click);
            assert_eq!(job.advance(2500, Some("sent")), Step::Wait);
            assert_eq!(sample(&mut job, 2850, after), Step::Wait);
            assert_eq!(job.advance(4100, None), Step::Open);
            assert_eq!(sample(&mut job, 6000, before), Step::Wait);
            assert_eq!(sample(&mut job, 7000, after), Step::Done);
        }
    }

    #[test]
    fn fallback_matches_exact_link_and_missing_click_reply_never_retries() {
        let mut job = Change::new(track("song"), true, 0).unwrap();
        assert_eq!(job.advance(10000, Some("wait")), Step::Open);
        assert!(job.url().ends_with("/search/sounds?q=same%20name"));
        assert!(
            job.script(false, false)
                .ends_with(r#"(document,location,"/artist/song",null,false,true)"#)
        );
        assert_eq!(sample(&mut job, 12000, "clear"), Step::Click);
        assert_eq!(job.advance(15600, None), Step::Wait);
        assert_eq!(job.advance(17200, None), Step::Open);
        assert_eq!(sample(&mut job, 20000, "clear"), Step::Wait);
        assert_eq!(job.advance(27500, None), Step::Fail(UNCONFIRMED));
    }

    #[test]
    fn already_saved_guest_and_disabled_do_not_click() {
        for (state, count, expected) in [
            ("liked", 3, Step::Done),
            ("login", 10, Step::Fail(LOGIN)),
            ("disabled", 8, Step::Fail(UNAVAILABLE)),
        ] {
            let mut job = Change::new(track("song"), true, 0).unwrap();
            for i in 1..count {
                assert_eq!(job.advance(260 * i, Some(state)), Step::Wait);
            }
            assert_eq!(job.advance(260 * count, Some(state)), expected);
        }
    }

    #[test]
    fn pending_changes_coalesce_and_reset_on_account_switch() {
        let mut p = Player::new(HWND::default(), Profile::default(), 1190, 838, true);
        let a = track("a");
        let b = track("b");
        p.hearts.active = Change::new(a.clone(), true, 0);
        p.like(b.clone());
        assert!(p.liked(&a) && p.liked(&b));
        p.like(a.clone());
        assert!(!p.liked(&a) && p.liked(&b));
        p.like(a.clone());
        assert_eq!(p.hearts.queue.len(), 1);
        assert!(p.liked(&a));
        p.reset_likes(false);
        assert!(!p.liked(&a) && !p.liked(&b));
    }
}
