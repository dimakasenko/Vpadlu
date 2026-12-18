//! Headless render pass. Uses the same scene traversal and hit testing as the live window.
use crate::{
    model::{Player, Profile, Song},
    paint::{Canvas, Design},
};
use std::io::Write;
use windows::{Win32::Foundation::HWND, core::*};
fn snapshot(player: &mut Player, c: &Canvas, path: &str) -> Result<()> {
    player.render(c)?;
    let (w, h) = (player.width, player.height);
    let bytes = c.pixels(w, h)?;
    let mut image = std::fs::File::create(format!("{path}.bmp"))?;
    image.write_all(b"BM")?;
    for field in [
        54 + w * h * 4,
        0,
        54,
        40,
        w,
        (-(h as i32)) as u32,
        0x00200001,
        0,
        w * h * 4,
        0,
        0,
        0,
        0,
    ] {
        image.write_all(&field.to_le_bytes())?;
    }
    image.write_all(&bytes)?;
    Ok(())
}

// Exercise the public catalog in a disposable profile. No sign-in or mutations.
pub struct ArtistCheck {
    phase: u8,
    at: i64,
    report: String,
    artist: String,
    flags: u8,
}
impl ArtistCheck {
    pub fn new() -> Self {
        Self {
            phase: 0,
            at: 0,
            report: String::new(),
            artist: String::new(),
            flags: 0,
        }
    }
    fn report(&mut self, line: String) {
        self.report.push_str(&line);
        self.report.push('\n');
        let _ = std::fs::write("artists.log", &self.report);
    }
    pub fn tick(&mut self, p: &mut Player) -> bool {
        if p.now() - self.at > 32000 {
            self.report(format!(
                "timeout phase={} loading={} people={} rows={} notice={}",
                self.phase,
                p.loading,
                p.artists.list.len(),
                p.rows.len(),
                p.notice
            ));
            return true;
        }
        let a = &p.artists.profile;
        match self.phase {
            0 if !p.artists.loading && !p.loading => {
                self.report(format!(
                    "search tracks={} people={}",
                    p.rows.len(),
                    p.artists.list.len()
                ));
                if !p.rows.is_empty() {
                    self.flags |= 1
                }
                let Some(i) = p
                    .artists
                    .list
                    .iter()
                    .position(|a| a.handle == p.query.to_lowercase())
                    .or_else(|| (!p.artists.list.is_empty()).then_some(0))
                else {
                    return true;
                };
                self.artist = p.artists.list[i].handle.clone();
                p.action(&format!("Person{i}"));
                self.phase = 1;
            }
            1..=4 if !p.loading => {
                self.report(format!("section={} account={} name={} rows={} followers={} following={} tracks={} bio={} avatar={} links={} covers={}",self.phase,a.handle,a.name,p.rows.len(),a.followers,a.following,a.tracks,a.bio.len(),!a.avatar.is_empty(),a.links.len(),p.rows.iter().filter(|s|!s.artwork.is_empty()).count()));
                if a.handle != self.artist {
                    return true;
                }
                if !a.followers.is_empty()
                    && !a.links.is_empty()
                    && !a.tracks.is_empty()
                    && !a.bio.is_empty()
                {
                    self.flags |= 32
                }
                if !p.rows.is_empty() {
                    self.flags |= 1 << self.phase
                }
                if self.phase == 2 && !p.rows.is_empty() {
                    self.phase = 6;
                    p.more();
                } else if self.phase == 3 && p.rows.first().is_some_and(|s| s.is_playlist) {
                    p.action("Row0");
                    self.phase = 5;
                } else if self.phase == 4 {
                    p.action("ArtistBack");
                    if p.tab == "Search" && !p.rows.is_empty() {
                        self.flags |= 64
                    }
                    p.action("Row0");
                    self.phase = 7;
                } else {
                    p.action(&format!("Section{}", self.phase));
                    self.phase += 1;
                }
            }
            7 if p.ready && p.play && p.elapsed > 0.3 => {
                let Some(t) = p.song() else { return true };
                self.artist = t.link.clone();
                if let Some((r, _)) = p.hits.iter().find(|(_, id)| id == "ArtistNow").cloned() {
                    p.pointer(r.0 + 4., r.1 + 4.);
                    p.down(false)
                }
                if p.tab != "Artist" {
                    self.report("artist hit failed".into());
                    return true;
                }
                self.phase = 8;
            }
            8 if !p.loading => {
                let playing =
                    p.song().is_some_and(|t| t.link == self.artist) && p.play && p.elapsed > 0.3;
                self.report(format!(
                    "via playing track account={} tracks={} playing={playing}",
                    a.handle,
                    p.rows.len()
                ));
                let valid = playing
                    && self
                        .artist
                        .starts_with(&format!("https://soundcloud.com/{}/", a.handle))
                    && !p.rows.is_empty();
                p.escape();
                self.report(format!(
                    "flags={} {}",
                    self.flags,
                    if self.flags == 127 && valid && p.tab == "Search" {
                        "passed"
                    } else {
                        "incomplete"
                    }
                ));
                return true;
            }
            6 if !p.loading => {
                self.report(format!("next page rows={}", p.rows.len()));
                if p.rows.len() <= 10 {
                    self.flags &= !4
                }
                p.action("Section2");
                self.phase = 3;
            }
            5 if !p.loading => {
                self.report(format!("album tracks={}", p.rows.len()));
                if !p.rows.iter().any(|t| !t.is_playlist) {
                    self.flags &= !8
                }
                p.action("ArtistBack");
                p.action("Section3");
                self.phase = 4;
            }
            _ => return false,
        }
        self.at = p.now();
        false
    }
}
pub fn run() -> Result<()> {
    let hwnd = HWND::default();
    let mut p = Player::new(
        hwnd,
        Profile::read(std::env::current_dir()?.join("Data")),
        1190,
        838,
        true,
    );
    p.settings.volume = 0.;
    if std::env::args_os().any(|a| a == "--bench-filter") {
        p.rows = (0..10_000)
            .map(|i| Song {
                name: format!("Трек {i} — テスト ＡＢＣ"),
                artist: format!("Ёлка {}", i % 50),
                ..Default::default()
            })
            .collect();
        let mut times = vec![];
        for _ in 0..11 {
            let start = std::time::Instant::now();
            for query in [
                "е",
                "ел",
                "елк",
                "елка",
                "елка a",
                "елка ab",
                "елка abc",
                "елка abc 9999",
            ] {
                p.filter = query.into();
                p.filter_input();
            }
            assert_eq!(p.filtered, [9999]);
            times.push(start.elapsed().as_micros());
        }
        std::fs::write("filter.log", format!("{times:?}"))?;
        return Ok(());
    }
    let c = Canvas::new(hwnd, 1190, 838)?;
    snapshot(&mut p, &c, "home")?;
    p.action("EqButton");
    p.action("Preset1");
    snapshot(&mut p, &c, "surround")?;
    p.escape();
    p.action("ThemeButton");
    p.action("MonoTheme");
    snapshot(&mut p, &c, "palette")?;
    p.action("ModernTheme");
    p.popup("");
    snapshot(&mut p, &c, "modern")?;
    p.action("EvaTheme");
    p.queue = vec![Song {
        name: "Signal / テスト — Длинное название трека".into(),
        artist: "Vpadlu".into(),
        link: "https://soundcloud.com/test/signal".into(),
        ..Default::default()
    }];
    p.index = Some(0);
    p.length = 253.;
    p.elapsed = 76.;
    p.ready = true;
    p.play = true;
    p.settings.volume = 35.;
    snapshot(&mut p, &c, "playing")?;
    assert!(p.hits.iter().any(|(_, id)| id == "ArtistNow"));
    p.action("ArtistNow");
    assert_eq!(p.tab, "Artist");
    assert_eq!(p.artists.profile.handle, "test");
    p.escape();
    assert_eq!(p.tab, "Home");
    p.tab("Queue");
    snapshot(&mut p, &c, "queue")?;
    p.settings.mono = 0xfff00012;
    p.settings.glow[2] = 66;
    p.settings.grain[2] = 54;
    p.action("MonoTheme");
    let original_eq = std::mem::take(&mut p.settings.eq);
    p.settings.eq.enabled = true;
    p.settings.eq.preset = "SURROUND".into();
    p.settings.eq.space = 100;
    p.popup = "Eq".into();
    p.play = false;
    snapshot(&mut p, &c, "red-eq")?;
    assert!(p.hits.iter().any(|(_, id)| id == "SpaceSlider"));
    let graph = p.design.bounds(p.layer(), "EqGraph");
    let pixels = c.pixels(p.width, p.height)?;
    let red = |x: usize, y: usize| pixels[(y * p.width as usize + x) * 4 + 2];
    let x = graph.0 as usize + 12;
    let y = (graph.1 + graph.3 / 2.) as usize;
    assert!(red(x, y) > 150);
    assert!(red(x, y + 12) > red(x, y + 105) + 20);
    p.popup.clear();
    p.play = true;
    p.settings.eq = original_eq;
    p.queue[0].is_liked = true;
    p.elapsed = 61.;
    p.length = 64.;
    p.hover = "DockTrack".into();
    snapshot(&mut p, &c, "red-queue")?;
    p.elapsed = 4231.;
    p.length = 9749.;
    snapshot(&mut p, &c, "red-long")?;
    let seek = p.hits.iter().find(|(_, id)| id == "SeekBar").unwrap().0;
    let original = p.design.bounds(p.page(), "SeekBar");
    assert!(seek.0 >= original.0 + 24. && seek.right() <= original.right() - 24.);
    assert_eq!(p.hit(seek.0 + 8., seek.1 + 10.), "SeekBar");
    p.tab("Home");
    p.hover = "BigClock".into();
    p.elapsed = 13.;
    p.length = 77.;
    p.settings.volume = 0.;
    for i in 1..110 {
        let levels =
            std::array::from_fn(|j| -45. + (i as f32 * 0.17 + j as f32 * 0.41).sin() * 14.);
        p.meter.accept(i * 100, &levels);
        p.meter.advance(i * 100, true);
    }
    let original_eq = std::mem::take(&mut p.settings.eq);
    p.settings.eq.preset = "ROCK".into();
    p.popup = "Eq".into();
    snapshot(&mut p, &c, "red-eq-active")?;
    assert!(!p.hits.iter().any(|(_, id)| id == "SpaceSlider"));
    p.popup.clear();
    p.settings.eq = original_eq;
    let mut next = p.queue[0].clone();
    next.name = "Next track".into();
    p.queue.push(next);
    snapshot(&mut p, &c, "red-home")?;
    let button = p.hits.iter().find(|(_, id)| id == "NextList").unwrap().0;
    let queue_button = p.design.bounds(p.page(), "OpenQueue");
    assert_eq!(button.1, queue_button.1);
    assert_eq!(button.3, queue_button.3);
    assert!(button.right() < queue_button.0);
    assert_eq!(p.hit(button.0 + 1., button.1 + 10.), "NextList");
    assert_eq!(p.hit(button.right() - 1., button.1 + 10.), "NextList");
    p.shows_next = true;
    snapshot(&mut p, &c, "red-upcoming")?;
    p.shows_next = false;
    // Render synthetic volume labels only, without sending any gain to audio.
    let percent = p.design.bounds(p.page(), "Percent");
    for volume in [110, 300] {
        p.settings.volume = volume as f64;
        snapshot(&mut p, &c, &format!("red-volume-{volume}"))?;
        let pixels = c.pixels(p.width, p.height)?;
        // The percent sign must extend beyond the original two-character box.
        assert!((percent.1 as usize..percent.bottom() as usize).any(|y| {
            (percent.0 as usize + 26..percent.0 as usize + 36).any(|x| {
                let offset = (y * p.width as usize + x) * 4;
                pixels[offset + 2] > 150 && pixels[offset + 1] < 110
            })
        }));
    }
    p.settings.volume = 0.;
    // The clock is a click target, but hovering must not paint a backdrop.
    let clock = p.design.bounds(p.page(), "BigClock");
    p.settings.grain[2] = 0;
    p.render(&c)?;
    let before = c.pixels(p.width, p.height)?;
    let at = |x: usize, y: usize| (y * p.width as usize + x) * 4;
    let (left, top) = (button.0 as usize, button.1 as usize);
    let mid_y = top + button.3 as usize / 2;
    assert_eq!(before[at(left, mid_y) + 1], before[at(left + 4, mid_y) + 1]);
    let ink_columns: Vec<_> = (left..button.right() as usize)
        .filter(|&x| (top..button.bottom() as usize).any(|y| before[at(x, y) + 2] > 100))
        .collect();
    let center = (ink_columns.first().unwrap() + ink_columns.last().unwrap() + 1) as f32 / 2.;
    assert!((center - button.0 - button.2 / 2.).abs() <= 1.);
    let caption = p.design.screens[p.page()]
        .iter()
        .find(|op| op.id == "HistoryPanel" && op.text.as_deref().is_some_and(|s| s.ends_with('秒')))
        .unwrap()
        .rect;
    let has_ink = |range: std::ops::Range<usize>| {
        range.into_iter().any(|x| {
            (caption.1 as usize..caption.bottom() as usize)
                .any(|y| before[(y * p.width as usize + caption.0 as usize + x) * 4 + 1] > 70)
        })
    };
    assert!(has_ink(64..69) && has_ink(91..105) && has_ink(112..124));
    assert!(!has_ink(46..60) && !has_ink(73..87));
    p.hover.clear();
    p.render(&c)?;
    let after = c.pixels(p.width, p.height)?;
    for y in clock.1 as usize..clock.bottom() as usize {
        let start = (y * p.width as usize + clock.0 as usize) * 4;
        let end = start + clock.2 as usize * 4;
        assert!(before[start..end] == after[start..end]);
    }
    let play = p.design.bounds(p.page(), "PlayButton");
    let sample =
        (((play.1 as usize - 6) * p.width as usize + (play.0 + play.2 / 2.) as usize) * 4) + 2;
    p.queue.truncate(1);
    p.settings.glow[2] = 0;
    p.render(&c)?;
    assert!(after[sample] > c.pixels(p.width, p.height)?[sample] + 25);
    p.settings.glow[2] = 66;
    p.settings.grain[2] = 54;
    for (mode, screen) in ["red-wave", "red-levels", "red-history"]
        .into_iter()
        .enumerate()
    {
        p.expanded = Some(mode);
        snapshot(&mut p, &c, screen)?;
    }
    p.expanded = None;
    p.queue[0].is_liked = false;
    p.elapsed = 76.;
    p.length = 253.;
    p.settings.volume = 35.;
    p.tab("Queue");
    p.tab("Search");
    p.query = "тест".into();
    p.rows = p.queue.clone();
    p.artists.query = "тест".into();
    p.artists.list = ["Vpadlu", "Третья волна", "Koto"]
        .iter()
        .enumerate()
        .map(|(i, name)| crate::model::artists::Artist {
            name: name.to_string(),
            handle: format!("test{i}"),
            followers: "54 754".into(),
            following: "110".into(),
            tracks: "82".into(),
            location: "Tokyo, JP".into(),
            bio: "Музыка из проекта EVA.\n\nНовые релизы и записи живых выступлений.".into(),
            links: vec![crate::model::artists::Link {
                name: "Official".into(),
                url: "https://example.com/".into(),
            }],
            ..Default::default()
        })
        .collect();
    snapshot(&mut p, &c, "search")?;
    p.action("Person0");
    p.rows = p.queue.clone();
    snapshot(&mut p, &c, "red-profile")?;
    p.action("EvaTheme");
    snapshot(&mut p, &c, "profile")?;
    p.action("Section4");
    snapshot(&mut p, &c, "artist-info")?;
    p.action("ArtistBack");
    assert_eq!(p.tab, "Search");
    assert_eq!(p.rows.len(), 1);
    assert_eq!(p.index, Some(0));
    p.action("ShowPeople");
    snapshot(&mut p, &c, "people")?;
    p.action("ShowTracks");
    p.tab("Home");
    // Match the WPF search rules for Unicode, word order and separate loop policies.
    p.tab = "Likes".into();
    p.rows = p.queue.clone();
    p.action("MonoTheme");
    p.rows = (0..10)
        .map(|i| {
            let mut song = p.queue[0].clone();
            if i > 0 {
                song.link = format!("https://soundcloud.com/test/signal-{i}");
            }
            song
        })
        .collect();
    p.hover = "DockTrack".into();
    snapshot(&mut p, &c, "red-likes")?;
    let header = p.design.bounds(p.page(), "LibraryArea");
    assert!(p.row_area().1 >= header.1 + 30.);
    assert_ne!(p.hit(header.0 + 34., header.1 + 20.), "Row0");
    // A hover must not tint any part of the track panel.
    p.settings.grain[2] = 0;
    p.render(&c)?;
    let before = c.pixels(p.width, p.height)?;
    p.hover.clear();
    p.render(&c)?;
    let after = c.pixels(p.width, p.height)?;
    let dock = p.design.bounds(p.page(), "DockTrack");
    assert!(dock.2 > 0.);
    for y in dock.1 as usize..dock.bottom() as usize {
        let start = (y * p.width as usize + dock.0 as usize) * 4;
        let end = start + dock.2 as usize * 4;
        assert!(before[start..end] == after[start..end]);
    }
    p.action("EvaTheme");
    p.rows.truncate(1);
    p.rows[0].artist = "Ёлка ＡＢＣ".into();
    p.action("LikesQuery");
    p.type_text("abc елка");
    assert_eq!(p.display_len(), 1);
    p.rows[0].artist = "Other".into();
    p.refilter();
    assert_eq!(p.display_len(), 0);
    p.rows[0].artist = "Ёлка ＡＢＣ".into();
    p.refilter();
    assert_eq!(p.display_len(), 1);
    p.key(65, true, false);
    p.type_text("другой");
    assert_eq!(p.display_len(), 0);
    p.action("ClearLikesQuery");
    assert_eq!(p.display_len(), 1);
    p.action("RepeatButton");
    assert_eq!(p.loops, [false, true]);
    p.tab("Home");
    for i in 0..15 {
        p.design = Design::load(i);
        assert!(p.design.bounds("Home", "BigClock").2 > 0.);
        for (page, ops) in &p.design.screens {
            assert!(
                !ops.iter()
                    .any(|op| matches!(op.id.as_str(), "MonitorSpace" | "Digital")),
                "unexpected header clock on {page}"
            );
        }
        p.settings.theme = i / 5;
        p.width = p.design.w as u32;
        p.height = p.design.h as u32;
        let target = Canvas::new(hwnd, p.width, p.height)?;
        for page in ["", "Eq", "Speed", "Theme", "Lyrics"] {
            p.popup = page.into();
            p.render(&target)?;
            if p.hits
                .iter()
                .any(|(r, _)| !r.0.is_finite() || !r.1.is_finite())
            {
                return Err(Error::from_hresult(HRESULT(-1)));
            }
        }
        p.popup.clear();
        for section in [
            "Files", "Queue", "Likes", "Daily", "Weekly", "Sets", "Search", "Wave",
        ] {
            p.tab = section.into();
            p.rows = p.queue.clone();
            p.render(&target)?;
            let r = p.row_area();
            if r.2 <= 0. || r.3 <= 0. || p.hit(r.0 + 32., r.1 + 24.) != "Row0" {
                return Err(Error::new(HRESULT(-1), format!("{} {}", section, i)));
            }
        }
        p.open_artist(p.artists.list[0].clone());
        p.rows = p.queue.clone();
        for n in 0..5 {
            p.artist_section(n);
            p.render(&target)?;
            assert!(p.hits.iter().any(|(_, id)| id == "ArtistBack"));
            assert!(p.hits.iter().any(|(_, id)| id == "Section4"));
            if n == 0 && i % 5 == 0 {
                snapshot(&mut p, &target, &format!("profile-{i}"))?
            }
        }
        p.tab("Home");
        if i % 5 == 0 {
            snapshot(&mut p, &target, &format!("small-{i}"))?;
        }
    }
    std::fs::write("ui.log", "15 layouts x 18 panels passed")?;
    Ok(())
}
