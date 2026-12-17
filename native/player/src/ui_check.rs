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
    p.rows[0].artist = "Ёлка ＡＢＣ".into();
    p.action("LikesQuery");
    p.type_text("abc елка");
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
