use crate::{
    model::{PRESETS, Player, SPEEDS},
    paint::{Canvas, Op, Rect, point},
    scopes,
};
use vpadlu_core as core;

fn timestamp(t: f64) -> String {
    let n = t.max(0.) as u64;
    if n >= 3600 {
        format!("{}:{:02}:{:02}", n / 3600, n / 60 % 60, n % 60)
    } else {
        format!("{}:{:02}", n / 60, n % 60)
    }
}
fn number(s: &str, prefix: &str) -> Option<usize> {
    s.strip_prefix(prefix)?.parse().ok()
}
pub fn slider(c: &Canvas, p: &Player, r: Rect, v: f32) {
    let a = r.0 + 6.;
    let b = r.1 + r.3 / 2.;
    let width = r.2 - 12.;
    let ink = p.color("Accent");
    c.rect(Rect(a, b - 2., width, 4.), p.color("Trough"));
    c.rect(Rect(a, b - 2., width * v, 4.), ink);
    let knob = Rect(a + width * v - 5., b - 8., 10., 16.);
    p.glow(c, knob, ink, 6.);
    c.rect(knob, 0xfffff8f2);
    c.rim(knob, ink, 2.);
}
impl Player {
    pub fn color(&self, id: &str) -> u32 {
        self.tint(self.design.color(id))
    }
    fn tint(&self, ink: u32) -> u32 {
        if self.settings.theme != 2 || ink >> 24 == 0 {
            return ink;
        }
        let accent = self.settings.mono;
        let linear = |x: u32| {
            let v = (x & 255) as f32 / 255.;
            if v <= 0.04045 {
                v / 12.92
            } else {
                ((v + 0.055) / 1.055).powf(2.4)
            }
        };
        let dark =
            0.2126 * linear(accent >> 16) + 0.7152 * linear(accent >> 8) + 0.0722 * linear(accent)
                >= 0.179;
        let (paper, text) = if dark { (9., 250.) } else { (250., 10.) };
        let tone = |amount: f32, target: u32| -> u32 {
            let channel =
                |k: u32| (paper + (((target >> k) & 255) as f32 - paper) * amount).round() as u32;
            (ink & 0xff000000) | (channel(16) << 16) | (channel(8) << 8) | channel(0)
        };
        let rgb = ink & 0xffffff;
        let base = |key| self.design.color(key) & 0xffffff;
        if rgb == base("Accent") {
            return (ink & 0xff000000) | (accent & 0xffffff);
        }
        for (key, t) in [("Tile", 0.11), ("Selected", 0.17), ("OnHover", 0.08)] {
            if rgb == base(key) {
                return tone(t, accent);
            }
        }
        if rgb & 255 == (rgb >> 8) & 255 && rgb & 255 == rgb >> 16 {
            let ratio = ((rgb & 255) as f32 - 9.) / 241.;
            return (ink & 0xff000000)
                | (((paper + (text - paper) * ratio).round().clamp(0., 255.) as u32) * 0x10101);
        }
        ink
    }
    fn glow(&self, c: &Canvas, r: Rect, color: u32, radius: f32) {
        let power = self.settings.glow[self.settings.theme] as f32 / 50.;
        if power == 0. {
            return;
        }
        for step in (1..=6).rev() {
            let size = radius * step as f32 / 6. * (0.65 + 0.35 * power);
            let alpha = ((7 - step) as f32 * 3.2 * power) as u32;
            c.rect(
                Rect(r.0 - size, r.1 - size, r.2 + 2. * size, r.3 + 2. * size),
                (color & 0xffffff) | (alpha << 24),
            );
        }
    }
    fn frac(&self) -> f32 {
        if self.length > 0. {
            (self.elapsed / self.length).clamp(0., 1.) as f32
        } else {
            0.
        }
    }
    fn volume_text(&self) -> String {
        format!("{}%", self.settings.volume)
    }
    fn dynamic(&self, id: &str, old: &str) -> String {
        let song = self.song();
        match id {
            "DashboardTitle" | "LyricTitle" | "NowTitle" if song.is_some() => {
                song.unwrap().name.clone()
            }
            "DashboardArtist" | "NowBy" if song.is_some() => song.unwrap().artist.clone(),
            "CurrentOrigin" if song.is_some() => {
                if self.local() {
                    if song.unwrap().link.to_lowercase().ends_with(".wav") {
                        "WAV".into()
                    } else {
                        "MP3".into()
                    }
                } else {
                    "SoundCloud".into()
                }
            }
            "ProgressValue" => format!("{:.0}%", self.frac() * 100.),
            "Gauges" if old == "0%" => self.volume_text(),
            "Percent" => self.volume_text(),
            "ReadGain" => format!("{}×", (self.settings.volume * 100.).round() / 10000.),
            "Elapsed" => timestamp(self.elapsed),
            "Duration" => timestamp(self.length),
            "QueueSummary" => format!("再生順  /  {:02}", self.queue.len()),
            "SpaceValue" => format!("{}%", self.settings.eq.space),
            "GrainValue" => format!("{}%", self.settings.grain[self.settings.theme]),
            "GlowValue" => format!("{}%", self.settings.glow[self.settings.theme]),
            "EqSource" if self.local() => "LOCAL  /  FX".into(),
            "EqPower" => if self.settings.eq.enabled {
                "●  ON"
            } else {
                "○  OFF"
            }
            .into(),
            "EqStatus" => {
                if !self.settings.eq.enabled || self.local() && self.settings.space() == 0 {
                    "BYPASS"
                } else if self.settings.eq.preset == "FLAT" {
                    "FLAT"
                } else if self.local() && self.ready || self.fx_active {
                    "LIVE"
                } else {
                    "STANDBY"
                }
                .into()
            }
            "OpenQueue" => "再生順 ›".into(),
            "QueueConsole" if old == "楽曲選択" => {
                self.song().map_or_else(String::new, |t| t.name.clone())
            }
            "QueueConsole" if old.contains("サウンドクラウド") => {
                self.song().map_or_else(String::new, |t| t.artist.clone())
            }
            "ClockLabel" if self.length > 0. && !self.wall => "経過時間".into(),
            "ScopeTitle" => {
                ["同調波形", "出力強度", "周波数履歴"][self.expanded.unwrap_or(0)].into()
            }
            "MoscowTemperature" => self.weather[0].clone(),
            "MoscowCondition" => self.weather[1].clone(),
            "RainChance" => self.weather[2].clone(),
            "SnowChance" => self.weather[3].clone(),
            "SearchHint" if !self.query.is_empty() => String::new(),
            "ProfileHint" if !self.account.is_empty() => String::new(),
            "LikesPlaceholder" if !self.filter.is_empty() => String::new(),
            "TitleText" if self.detail.is_some() => self.detail.as_ref().unwrap().name.clone(),
            "TitleText" => match self.tab.as_str() {
                "Likes" => "愛聴曲",
                "Wave" => "自動選曲",
                "Daily" => "DAILY DROPS",
                "Weekly" => "WEEKLY WAVE",
                "Sets" => "プレイリスト",
                _ => old,
            }
            .into(),
            "Sub" if self.tab == "Search" && self.artists.all => {
                format!("ARTISTS    /    {:02}", self.artists.list.len())
            }
            "Sub" if !self.rows.is_empty() => format!(
                "{}   ·   {}",
                if self.tab == "Files" {
                    "MP3 / WAV"
                } else if self.tab == "Queue" {
                    "再生順"
                } else {
                    "SoundCloud"
                },
                self.display_len()
            ),
            "LyricHint" => self.lyrics.hint.clone(),
            _ => old.to_string(),
        }
    }
    fn op(&self, c: &Canvas, o: &Op) {
        let id = o.id.as_str();
        let mut r = o.rect;
        let mut ink = self.tint(o.fill);
        let edge = self.tint(o.stroke);
        let accent = self.color("Accent");
        let quiet = self.color("Quiet");
        let text = self.color("Text");
        let selected = self.color("PlayInk");
        if o.bounds {
            match id {
                "FullScope" => scopes::draw(self, c, r, self.expanded.unwrap_or(0), false),
                "Meters" => scopes::draw(self, c, r, 1, true),
                "Traces" => scopes::draw(self, c, r, 2, true),
                "LargeScope" => scopes::draw(self, c, r, 0, true),
                "BigClock" | "Digital" => scopes::clock(self, c, r),
                "Volume" => slider(
                    c,
                    self,
                    r,
                    (core::position(self.settings.volume) / 113.) as f32,
                ),
                "SeekBar" => slider(c, self, r, self.frac()),
                "GrainSlider" => slider(
                    c,
                    self,
                    r,
                    self.settings.grain[self.settings.theme] as f32 / 100.,
                ),
                "GlowSlider" => slider(
                    c,
                    self,
                    r,
                    self.settings.glow[self.settings.theme] as f32 / 100.,
                ),
                "SpaceSlider" => slider(c, self, r, self.settings.eq.space as f32 / 100.),
                "Profile" | "Query" | "LikesQuery" | "MonoHex" => {
                    let value = match id {
                        "Query" => &self.query,
                        "Profile" => &self.account,
                        "LikesQuery" => &self.filter,
                        _ => &self.mono,
                    };
                    if self.selected && id == self.focus {
                        c.rect(r, self.color("Selected"));
                    }
                    c.label(Rect(r.0 + 3., r.1, r.2 - 6., r.3), value, 15., text);
                    if id == self.focus {
                        c.rect(Rect(r.0, r.bottom() - 1., r.2, 1.), accent)
                    }
                }
                "RepeatButton" if self.repeat => c.rect(r, self.color("OnRepeat")),
                "EqGraph" => {
                    let mut line = vec![];
                    for (i, &v) in self.settings.gains()[1..].iter().enumerate() {
                        line.push(point(
                            r.0 + r.2 * (i as f32 + 0.5) / 10.,
                            r.1 + r.3 * (0.5 - v as f32 / 24.),
                        ))
                    }
                    c.poly(&line, accent, 2.);
                }
                "MonoSwatch" => c.rect(
                    r,
                    crate::model::hex(&self.mono).unwrap_or(self.settings.mono),
                ),
                _ => {
                    if let Some(i) = number(id, "Band") {
                        let value = self.settings.gains()[i];
                        let x = r.0 + r.2 * 0.5;
                        c.rect(Rect(x - 1., r.1 + 7., 2., r.3 - 14.), self.color("Line"));
                        let y = r.1 + 7. + (r.3 - 14.) * (0.5 - value as f32 / 24.);
                        c.rect(Rect(x - 12., y - 4., 24., 8.), accent);
                        c.line((x - 10., y), (x + 10., y), selected, 1.);
                    }
                }
            }
            return;
        }
        let clock = matches!(id, "LocalTime" | "TrackTime");
        let wall = self.length <= 0. || self.wall;
        let choice = if id == "EqPower" {
            Some(self.settings.eq.enabled)
        } else if let Some(i) = number(id, "Preset") {
            Some(self.settings.eq.preset == PRESETS[i])
        } else if let Some(i) = number(id, "Speed") {
            Some(self.speed == SPEEDS[i])
        } else {
            None
        };
        let nav = match id {
            "FilesTab" | "DailyTab" | "WeeklyTab" | "LikesTab" | "SetsTab" | "QueueTab"
            | "WaveTab" => Some(id.trim_end_matches("Tab") == self.tab),
            _ => None,
        };
        if let Some(old) = &o.text {
            let mut s = self.dynamic(id, old);
            if matches!(id, "DashboardArtist" | "NowBy") && self.hover == "ArtistNow" {
                ink = accent;
            }
            if let Some(on) = choice {
                let key = if id.starts_with("Speed") {
                    "Speed"
                } else {
                    self.layer()
                };
                let area = self.design.bounds(key, id);
                c.text(
                    area,
                    &s,
                    &o.font,
                    o.size,
                    o.weight,
                    if on { selected } else { self.color("Neutral") },
                    2,
                );
                return;
            }
            if clock {
                ink = if (id == "LocalTime") == wall {
                    selected
                } else {
                    self.color("ClockFrame")
                }
            }
            if id == "QueueConsole" && old == "0:00" {
                let b = self.design.bounds("QueuePlaying", "QueueConsole");
                let current = r.0 < b.right() - 173.;
                s = timestamp(if current { self.elapsed } else { self.length });
                r = Rect(
                    if current {
                        b.right() - 244.
                    } else {
                        b.right() - 168.
                    },
                    r.1,
                    62.,
                    r.3,
                );
                c.text(
                    r,
                    &s,
                    &o.font,
                    o.size,
                    o.weight,
                    ink,
                    if current { 1 } else { 0 },
                );
                return;
            }
            if let Some(on) = nav {
                ink = if on { self.color("NavText") } else { quiet }
            }
            match id {
                "ReadGain" | "Percent" if self.settings.volume > 100. => {
                    ink = if self.settings.volume > 200. {
                        0xffff4431
                    } else {
                        accent
                    }
                }
                "EqButton" if self.settings.space() > 0 => ink = accent,
                "EqBands" | "EqPreamp" if old == "0" => {
                    let pos = r.0 + r.2 / 2.;
                    let gains = self.settings.gains();
                    let index = (0..11)
                        .find(|i| {
                            let band = self.design.bounds(self.layer(), &format!("Band{i}"));
                            pos >= band.0 && pos <= band.right()
                        })
                        .unwrap_or_default();
                    let value = gains[index];
                    if value != 0. {
                        ink = accent
                    }
                    r.0 -= 22.;
                    r.2 += 44.;
                    s = if value == 0. {
                        "0".into()
                    } else {
                        format!("{value:+}")
                    };
                    c.text(r, &s, &o.font, o.size, o.weight, ink, 2);
                    return;
                }
                "Percent" | "Elapsed" | "ReadGain" | "SpaceValue" | "GrainValue" | "GlowValue"
                | "QueueSummary" | "EqStatus" | "EqPower" | "MoscowCondition"
                | "MoscowTemperature" | "CurrentOrigin" | "TitleText" | "Sub" => {
                    r.2 = r.2.max(match id {
                        "Sub" | "TitleText" => 350.,
                        "CurrentOrigin" => 160.,
                        "ReadGain" => 100.,
                        "MoscowCondition" => 90.,
                        "MoscowTemperature" => 46.,
                        "EqPower" => 53.,
                        _ => 62.,
                    });
                }
                "Duration" | "ProgressValue" | "Gauges" if old == "0%" || id == "Duration" => {
                    r.0 -= 44.;
                    r.2 += 44.;
                    c.text(r, &s, &o.font, o.size, o.weight, ink, 1);
                    return;
                }
                "LyricHint" if self.lyrics.data.is_some() => return,
                _ => {}
            }
            if r.2 <= 0. {
                return;
            }
            if matches!(
                id,
                "RandomSource" | "DailySource" | "WeeklySource" | "SourcePaths"
            ) {
                let stretch = if o.font == "Barlow Condensed" {
                    0.72
                } else {
                    1.
                };
                c.text(
                    Rect(r.0 - 10., r.1 - 3., r.2 + 20., r.3 + 6.),
                    &s,
                    &o.font,
                    o.size * stretch,
                    o.weight,
                    ink,
                    2,
                );
                return;
            }
            if id == "WeatherCell" && s.is_empty() {
                s = "MSK 気温".into()
            }
            c.text(
                Rect(r.0, r.1 - 2., r.2 + 2., r.3 + 4.),
                &s,
                &o.font,
                o.size,
                o.weight,
                ink,
                o.align,
            );
        } else {
            if ink == 0x6effffff || id == "BeatAlarm" {
                let color = if id == "BeatAlarm" {
                    self.color("ClockFrame")
                } else {
                    accent
                };
                c.clip(r);
                for i in -1..(r.2 / 12.) as i32 + 1 {
                    let x = r.0 + i as f32 * 12.;
                    c.line((x, r.bottom()), (x + r.3, r.1), color, 4.)
                }
                c.pop();
                return;
            }
            if clock && ink >> 24 != 0 {
                return;
            }
            if id == "PlayButton" && o.path.is_empty() {
                self.glow(c, r, accent, 12.)
            }
            if id == "PlayButton" && !o.path.is_empty() && self.play {
                c.rect(Rect(r.0 - 2., r.1, 6., r.3), selected);
                c.rect(Rect(r.0 + 9., r.1, 6., r.3), selected);
                return;
            }
            if id == "MuteButton" && self.settings.volume > 0. {
                let x = r.0;
                let y = r.1;
                c.poly(
                    &[
                        point(x, y + 4.),
                        point(x + 3., y + 4.),
                        point(x + 8., y),
                        point(x + 8., y + 12.),
                        point(x + 3., y + 8.),
                        point(x, y + 8.),
                        point(x, y + 4.),
                    ],
                    accent,
                    1.5,
                );
                c.poly(
                    &[
                        point(x + 11., y + 2.),
                        point(x + 13., y + 6.),
                        point(x + 11., y + 10.),
                    ],
                    accent,
                    1.4,
                );
                return;
            }
            if id == "SpeedButton" && self.speed != 1. {
                let b = self.design.bounds(self.page(), "SpeedButton");
                c.label(b, &format!("{}×", self.speed), 12., accent);
                return;
            }
            if id == "Gauges" && r.2 == 0. && r.3 > 0. {
                let b = self.design.bounds(self.page(), "Gauges");
                r.2 = (b.2 - 2.)
                    * if r.1 < b.1 + b.3 / 2. {
                        self.frac()
                    } else {
                        (self.settings.volume as f32 / 100.).min(1.)
                    };
                c.rect(r, ink);
                return;
            }
            if id == "NowLike" && self.song().is_some_and(|s| s.is_liked) {
                ink = self.color("Liked")
            }
            if let Some(on) = choice
                && ink >> 24 > 0
            {
                ink = if on { accent } else { self.color("Raised") }
            }
            if let Some(on) = nav
                && ink >> 24 > 0
            {
                ink = if on { accent } else { self.color("Ground") }
            }
            if id.starts_with("Pulse") {
                let shift = ((self.now() % 2200) as f32 / 2200. - 0.5) * 35.;
                match id {
                    "PulseTop" => r.1 += shift,
                    "PulseLeft" => r.0 += shift,
                    _ => r.0 -= shift,
                }
                c.rect(r, ink);
                return;
            }
            c.shape(o, ink, edge);
        }
    }
    fn scene(&self, c: &Canvas, key: &str, hits: &mut Vec<(Rect, String)>) {
        let mut replacing = false;
        for o in &self.design.screens[key] {
            if o.bounds && o.id == "Instruments" {
                replacing = false
            }
            if replacing {
                continue;
            }
            if o.bounds && o.id == "TrackModule" && self.song().is_some() && key != "Track" {
                self.scene(c, "Track", hits);
                replacing = true;
                continue;
            }
            if o.hit
                && matches!(o.id.as_str(), "LocalTime" | "TrackTime")
                && (o.id == "LocalTime") == (self.wall || self.length <= 0.)
            {
                c.rect(o.rect, self.color("ClockFrame"))
            }
            if o.hit {
                hits.push((o.rect, o.id.clone()));
                if matches!(
                    o.id.as_str(),
                    "FilesTab"
                        | "LikesTab"
                        | "DailyTab"
                        | "WeeklyTab"
                        | "SetsTab"
                        | "QueueTab"
                        | "WaveTab"
                ) && o.id.trim_end_matches("Tab") == self.tab
                {
                    c.rect(o.rect, self.color("Accent"))
                }
            }
            self.op(c, o);
        }
    }
    pub fn row_area(&self) -> Rect {
        if self.tab == "Artist" {
            return self.artist_area();
        }
        let mut r = self.design.bounds(self.page(), "LibraryArea");
        if self.tab == "Search" && self.artists.strip() && !self.artists.all {
            r.1 += 80.;
            r.3 -= 80.
        }
        r
    }
    fn draw_rows(&self, c: &Canvas, hits: &mut Vec<(Rect, String)>) {
        let r = self.row_area();
        c.clip(r);
        for (i, (index, t)) in self
            .display_rows()
            .skip(self.scroll)
            .take((r.3 / 58.).ceil() as usize)
            .enumerate()
        {
            let row = Rect(r.0, r.1 + 58. * i as f32, r.2, 58.);
            let active = self.song().is_some_and(|s| s.link == t.link);
            if active {
                c.rect(row, self.color("Selected"));
                c.rect(Rect(row.0, row.1 + 13., 3., 32.), self.color("Positive"))
            }
            c.rect(
                Rect(row.0, row.bottom() - 1., r.2, 1.),
                self.color("Divider"),
            );
            c.label(
                Rect(row.0 + 14., row.1, 35., 58.),
                &format!("{:02}", index + 1),
                12.,
                self.color("Faint"),
            );
            c.rect(Rect(row.0 + 47., row.1 + 7., 44., 44.), self.color("Tile"));
            c.label(
                Rect(row.0 + 63., row.1 + 8., 28., 40.),
                if active && self.play { "▶" } else { "♫" },
                16.,
                self.color("Accent"),
            );
            c.cover(&t.artwork, Rect(row.0 + 47., row.1 + 7., 44., 44.));
            c.text(
                Rect(row.0 + 106., row.1 + 5., r.2 - 280., 25.),
                &t.name,
                "Segoe UI",
                14.,
                600,
                self.color("Text"),
                0,
            );
            let by = Rect(row.0 + 106., row.1 + 28., r.2 - 280., 22.);
            c.label(
                by,
                &t.artist,
                12.,
                if self.hover == format!("Author{index}") {
                    self.color("Accent")
                } else {
                    self.color("Quiet")
                },
            );
            c.label(
                Rect(row.right() - 150., row.1, 98., 58.),
                if t.is_playlist && self.tab == "Artist" {
                    if self.artists.section == 2 {
                        "ALBUM"
                    } else {
                        "PLAYLIST"
                    }
                } else if t.local() {
                    if t.link.to_lowercase().ends_with("mp3") {
                        "MP3"
                    } else {
                        "WAV"
                    }
                } else {
                    "SoundCloud"
                },
                12.,
                self.color("Quiet"),
            );
            hits.push((
                Rect(row.0, row.1, row.2, row.3.min(r.bottom() - row.1)),
                format!("Row{index}"),
            ));
            if !t.local() {
                if by.1 < r.bottom() && self.tab != "Artist" && !t.is_playlist {
                    let width = (t.artist.chars().count() as f32 * 8. + 12.).min(by.2);
                    hits.push((
                        Rect(by.0, by.1, width, by.3.min(r.bottom() - by.1)),
                        format!("Author{index}"),
                    ))
                }
                let heart = Rect(row.right() - 44., row.1 + 5., 38., 48.);
                c.label(
                    heart,
                    if t.is_playlist {
                        "›"
                    } else if t.is_liked {
                        "♥"
                    } else {
                        "♡"
                    },
                    22.,
                    if t.is_liked {
                        self.color("Liked")
                    } else {
                        self.color("Quiet")
                    },
                );
                if !t.is_playlist {
                    if heart.1 < r.bottom() {
                        hits.push((
                            Rect(heart.0, heart.1, heart.2, heart.3.min(r.bottom() - heart.1)),
                            format!("Like{index}"),
                        ))
                    }
                }
            }
        }
        c.pop()
    }
    fn draw_lyrics(&self, c: &Canvas, hits: &mut Vec<(Rect, String)>) {
        let Some(data) = &self.lyrics.data else {
            return;
        };
        let r = self.design.bounds("Lyrics", "LyricScroll");
        let active = data
            .lines
            .partition_point(|l| {
                l.at >= 0 && l.at <= (self.elapsed * 1000.) as i64 + data.offset as i64
            })
            .checked_sub(1);
        let size = (r.2 * 0.034).clamp(26., 48.);
        let pitch = size * 1.6;
        let scroll = if self.lyrics.manual < self.now() && active.is_some() {
            active.unwrap().saturating_sub((r.3 / pitch / 2.) as usize)
        } else {
            self.lyrics.scroll
        };
        c.clip(r);
        for (i, line) in data
            .lines
            .iter()
            .enumerate()
            .skip(scroll)
            .take((r.3 / pitch).ceil() as usize)
        {
            let bounds = Rect(
                r.0 + 20.,
                r.1 + pitch * (i - scroll) as f32,
                r.2 - 40.,
                pitch,
            );
            c.text(
                bounds,
                &line.text,
                "Segoe UI",
                size.min(bounds.2 / (0.56 * line.text.chars().count().max(1) as f32)),
                600,
                if active == Some(i) {
                    self.color("Accent")
                } else {
                    self.color("Text")
                },
                2,
            );
            if line.at >= 0 {
                hits.push((bounds, format!("Line{i}")))
            }
        }
        c.pop();
    }
    pub fn render(&mut self, c: &Canvas) -> windows::core::Result<()> {
        let mut hits = Vec::new();
        let d = &self.design;
        c.begin(
            self.width as f32 / d.w,
            self.height as f32 / d.h,
            self.color("Ground"),
        );
        self.scene(c, self.page(), &mut hits);
        if self.tab == "Search" && !self.query.is_empty() {
            self.scene(c, "ClearQuery", &mut hits)
        }
        if self.tab == "Likes" && !self.filter.is_empty() && !self.connecting {
            self.scene(c, "ClearLikesQuery", &mut hits)
        }
        if self.tab == "Artist" {
            self.draw_profile(c, &mut hits)
        }
        if self.tab == "Search" && self.artists.strip() {
            self.people_panel(c, &mut hits)
        }
        if let Some(t) = self.song() {
            if !t.local() && !(self.tab == "Home" && self.expanded.is_some()) && !self.connecting {
                let b = if self.tab == "Home" {
                    d.bounds("Track", "DashboardArtist")
                } else {
                    d.bounds(self.page(), "NowBy")
                };
                if b.2 > 0.
                    && (self.tab != "Artist"
                        || !t.link.starts_with(&format!(
                            "https://soundcloud.com/{}/",
                            self.artists.profile.handle
                        )))
                {
                    hits.push((
                        Rect(
                            b.0,
                            b.1 - 2.,
                            (t.artist.chars().count() as f32 * 8.5 + 16.).min(b.2),
                            b.3 + 6.,
                        ),
                        "ArtistNow".into(),
                    ));
                }
            }
            let bounds = if self.tab == "Home" {
                let r = d.bounds("Track", "TrackModule");
                Rect(r.0 + 1., r.1 + 1., r.3 - 2., r.3 - 2.)
            } else {
                let b = d.bounds(self.page(), "NowArt");
                if b.2 == 0. && b.0 > 0. {
                    Rect(b.0 - 24., b.1 - 24., 48., 48.)
                } else {
                    b
                }
            };
            if bounds.2 > 0. {
                c.cover(&t.artwork, bounds);
            }
            if self.page() == "QueuePlaying" {
                let b = d.bounds("QueuePlaying", "QueueConsole");
                c.cover(&t.artwork, Rect(b.0 + 10., b.1 + 9., 60., 60.));
                c.rect(
                    Rect(b.0 + 84., b.bottom() - 13., (b.2 - 352.) * self.frac(), 3.),
                    self.color("Positive"),
                );
            }
        }
        if self.tab != "Home"
            && !self.rows.is_empty()
            && !self.connecting
            && !(self.tab == "Search" && self.artists.all)
            && !(self.tab == "Artist" && self.artists.info())
        {
            self.draw_rows(c, &mut hits)
        }
        if self.tab == "Likes" && !self.filter.is_empty() && self.display_len() == 0 {
            let r = self.row_area();
            c.label(
                Rect(r.0 + 12., r.1 + 12., r.2 - 20., 32.),
                "一致する曲がありません  /  Ничего не найдено",
                14.,
                self.color("Quiet"),
            );
        }
        if self.loading || self.tab == "Search" && self.artists.loading {
            let x = (self.now() % 1800) as f32 / 1800. * (d.w - 170.);
            c.rect(Rect(x, 44., 170., 3.), self.color("Accent"))
        }
        if self.tab == "Home" && self.expanded.is_none() {
            let r = d.bounds(self.page(), "SourcePanel");
            if self.index.is_some_and(|i| i + 1 < self.queue.len()) {
                let btn = Rect(r.right() - 146., r.1 + 4., 66., 24.);
                c.rim(btn, self.color("Line"), 1.);
                c.label(
                    btn,
                    if self.shows_next {
                        "音源選択"
                    } else {
                        "次曲"
                    },
                    13.,
                    self.color("Positive"),
                );
                hits.push((btn, "NextList".into()));
                if self.shows_next {
                    c.rect(
                        Rect(r.0 + 1., r.1 + 33., r.2 - 2., r.3 - 34.),
                        self.color("Raised"),
                    );
                    for (j, (i, t)) in self
                        .queue
                        .iter()
                        .enumerate()
                        .skip(self.index.unwrap() + 1)
                        .take(3)
                        .enumerate()
                    {
                        let row = Rect(
                            r.0 + 10.,
                            r.1 + 36. + j as f32 * (r.3 - 38.) / 3.,
                            r.2 - 20.,
                            (r.3 - 38.) / 3.,
                        );
                        c.label(
                            row,
                            &format!("{}   {}", i + 1, t.name),
                            15.,
                            self.color("Text"),
                        );
                        hits.push((row, format!("Jump{i}")));
                    }
                }
            }
        }
        if !self.popup.is_empty() {
            hits.retain(|(r, _)| r.1 < 44. || self.popup == "Lyrics" && r.1 > d.h - 110.);
            self.scene(c, self.layer(), &mut hits);
            if self.popup == "Lyrics" {
                self.draw_lyrics(c, &mut hits)
            }
        }
        for (r, id) in &hits {
            if id == &self.hover && r.2 < 600. && r.3 < 90. {
                c.rect(*r, self.color("HoverTint"));
            }
        }
        if self.hover == "SeekBar" {
            let r = d.bounds(self.page(), "SeekBar");
            let x = self.mouse.0.clamp(38., d.w - 38.);
            c.rect(Rect(x - 35., r.1 - 25., 70., 24.), self.color("Panel"));
            c.label(
                Rect(x - 19., r.1 - 25., 54., 24.),
                &timestamp(((x - r.0) / r.2).clamp(0., 1.) as f64 * self.length),
                13.,
                self.color("Text"),
            )
        }
        if !self.notice.is_empty() {
            let r = Rect(24., d.h - 152., d.w - 48., 38.);
            c.rect(r, self.color("Notice"));
            c.label(
                Rect(r.0 + 10., r.1, r.2 - 20., r.3),
                &self.notice,
                14.,
                self.color("Text"),
            )
        }
        c.grain(
            d.w,
            d.h,
            self.settings.grain[self.settings.theme] as f32 / 100.,
            (self.now() / 42 % 10000) as u32,
        );
        self.hits = hits;
        c.end()
    }
}
