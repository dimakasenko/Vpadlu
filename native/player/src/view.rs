use crate::{
    model::{PRESETS, Player, SPEEDS},
    paint::{Canvas, Glow, Op, Rect},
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
const THUMB_WIDTH: f32 = 11.;

fn slider_range(id: &str, r: Rect) -> (f32, f32) {
    let inset = match id {
        "Volume" | "SeekBar" => THUMB_WIDTH / 2.,
        _ => 8.,
    };
    (r.0 + inset, (r.2 - 2. * inset).max(1.))
}

pub(crate) fn slider_fraction(id: &str, r: Rect, x: f32) -> f32 {
    let (start, travel) = slider_range(id, r);
    ((x - start) / travel).clamp(0., 1.)
}

fn slider(c: &Canvas, p: &Player, r: Rect, v: f32, id: &str) {
    let (start, travel) = slider_range(id, r);
    let x = start + travel * v.clamp(0., 1.);
    let y = r.1 + r.3 * 0.5;
    let ink = p.color("Accent");
    let left = r.0.round();
    let track = Rect(left, (y - 2.5).round(), r.right().round() - left, 5.);
    c.rect(track, p.color("Trough"));
    let fill = Rect(left, track.1, x - left, track.3);
    let knob = Rect(
        (x - THUMB_WIDTH / 2.).round(),
        (y - 9.).round(),
        THUMB_WIDTH,
        18.,
    );
    let (a, b) = if id == "SeekBar" {
        ((13., 0.92), (12., 0.85))
    } else {
        ((11., 0.72), (10., 0.63))
    };
    // Match the composited 5 px WPF rail. Keep the opaque thumb separate.
    let mut rail = p.light(ink, a.0, a.1);
    rail.opacity *= 0.82;
    c.glow(Rect(fill.0, fill.1, fill.2 - 8., fill.3), rail);
    // The WPF rail is slightly darker than its thumb. Keep it opaque so the
    // grey trough never desaturates the accent or changes with glow intensity.
    let channel = |shift: u32| (((ink >> shift) & 255) * 96 + 50) / 100;
    let core = 0xff000000 | (channel(16) << 16) | (channel(8) << 8) | channel(0);
    c.rect(fill, core);
    let cap = fill.2.min(8.);
    c.rect(Rect(x - cap, track.1, cap, track.3), ink);
    c.glow(knob, p.light(ink, b.0, b.1));
    c.rect(knob, ink);
    c.rect(Rect(knob.0 + 2., knob.1 + 2., 7., 14.), p.color("Text"));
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
        let luminance =
            0.2126 * linear(accent >> 16) + 0.7152 * linear(accent >> 8) + 0.0722 * linear(accent);
        let dark = self.settings.mono_dark.unwrap_or(luminance >= 0.179);
        let (paper, text) = if dark { (9., 250.) } else { (250., 10.) };
        let tone = |amount: f32, target: u32| -> u32 {
            let channel =
                |k: u32| (paper + (((target >> k) & 255) as f32 - paper) * amount).round() as u32;
            (ink & 0xff000000) | (channel(16) << 16) | (channel(8) << 8) | channel(0)
        };
        let rgb = ink & 0xffffff;
        let base = |key| self.design.color(key) & 0xffffff;
        if rgb == base("Accent") {
            // Keep controls visible even with white on white or black on black.
            // Leave the selected HEX value and its preview unchanged.
            if dark && luminance < 0.06 || !dark && luminance > 0.55 {
                return tone(0.42, if dark { 0xffffff } else { 0 });
            }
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
    fn light(&self, ink: u32, radius: f32, opacity: f32) -> Glow {
        Glow::new(
            ink,
            radius,
            opacity,
            self.settings.glow[self.settings.theme] as f32 / 50.,
        )
    }
    pub(crate) fn active_light(&self) -> Glow {
        self.light(
            self.color(if self.settings.theme == 1 {
                "ButtonText"
            } else {
                "Accent"
            }),
            10.,
            0.36,
        )
    }
    // The exported track assumes two four-character timestamps. Reserve the
    // extra digits on both sides for drawing, hit testing and seek previews.
    fn seek_bounds(&self, r: Rect) -> Rect {
        let extra = |seconds: f64| timestamp(seconds).len().saturating_sub(4) as f32 * 8.;
        let left = extra(self.elapsed);
        Rect(r.0 + left, r.1, r.2 - left - extra(self.length), r.3)
    }
    // The exported dock and its caption both end after "00". Grow them
    // together, leaving room for the last glyph even at fractional DPI.
    fn queue_bounds(&self, mut r: Rect) -> Rect {
        let extra = self
            .queue
            .len()
            .checked_ilog10()
            .unwrap_or(0)
            .saturating_sub(1);
        r.2 += 8. + extra as f32 * 12.;
        r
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
            "LibraryArea" if old == "000" => format!("{:03}", self.display_len()),
            "Sub" if self.connecting => "SoundCloud".into(),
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
                } else if self.local() && self.ready || self.play && self.fx_active {
                    "LIVE"
                } else {
                    "STANDBY"
                }
                .into()
            }
            "OpenQueue" => "再生順 ›".into(),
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
            "Sub" if self.likes_page() => {
                let total = self.rows.len();
                let count = if self.filter.trim().is_empty() {
                    total.to_string()
                } else {
                    format!("{} / {total}", self.display_len())
                };
                let state = if self.syncing_likes() {
                    "同期中…"
                } else if self.likes_stalled() {
                    "同期未完了"
                } else {
                    "SoundCloud"
                };
                format!("{state}   ·   {count}")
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
            "LyricHint" if song.is_none() => "楽曲選択".into(),
            "LyricHint" => self.lyrics.hint.clone(),
            _ => old.to_string(),
        }
    }
    fn queue_console(&self, c: &Canvas, b: Rect, artist: &str, title: &str) {
        let w = if self.length.max(self.elapsed) >= 3600. {
            252.
        } else {
            200.
        };
        let x = b.right() - 106. - w;
        let y = b.1 + b.3 / 2.;
        let left = b.0 + 84.;
        let room = x - left - 18.;
        let label = self.color("LabelInk");
        let text = self.color("Text");
        c.text(
            Rect(left, b.1 + 8., 63., 18.),
            if self.play {
                "再生中  /"
            } else {
                "一時停止  /"
            },
            "Geist Mono",
            11.,
            700,
            label,
            0,
        );
        c.label(
            Rect(left + 68., b.1 + 8., room - 68., 18.),
            artist,
            12.,
            self.color("Quiet"),
        );
        c.text(
            Rect(left, y - 7., room, 24.),
            title,
            "Segoe UI",
            17.,
            600,
            text,
            0,
        );
        c.rect(Rect(left, b.bottom() - 11., room, 3.), self.color("Trough"));
        c.rect(
            Rect(left, b.bottom() - 11., room * self.frac(), 3.),
            self.color("Positive"),
        );
        let cell = (w - 22.) / 2.;
        for u in [x, x + w - 1.] {
            c.rect(Rect(u, b.1 + 8., 1., b.3 - 16.), self.color("SoftLine"));
        }
        for (u, t, seconds) in [
            (x, "経過時間", self.elapsed),
            (x + w - cell, "総時間", self.length),
        ] {
            c.text(
                Rect(u, y - 26., cell, 17.),
                t,
                "Geist Mono",
                11.,
                700,
                label,
                2,
            );
            let value = timestamp(seconds);
            let size = ((cell - 8.) / (value.len() as f32 * 0.62)).min(23.);
            c.text(
                Rect(u, y - 8., cell, 31.),
                &value,
                "Geist Mono",
                size,
                400,
                text,
                2,
            );
        }
        c.text(
            Rect(x + cell, y - 8., 22., 31.),
            "/",
            "Geist Mono",
            17.,
            600,
            label,
            2,
        );
    }
    fn op(&self, c: &Canvas, o: &Op) {
        let id = o.id.as_str();
        let mut r = o.rect;
        let mut ink = self.tint(o.fill);
        // Extend just the Mono flyout frame and fill, leaving the overlay in place.
        if self.settings.theme == 2 && id == "ThemePicker" && !o.bounds && r.2 < 340. && r.3 > 400.
        {
            r.3 += 42.;
            if o.fill >> 24 != 0 {
                c.rect(r, ink);
            }
            if o.width > 0. {
                c.rim(r, self.tint(o.stroke), o.width);
            }
            return;
        }
        if id == "MonoTheme" && !o.bounds && o.fill == 0xff161719 && self.settings.theme == 2 {
            ink = self.color("Tile");
        }
        // The middle of the console is laid out together in queue_console.
        // Leave the cover, outer frame and Home shortcut from the exported scene.
        if id == "QueueConsole" && !o.bounds {
            let b = self.design.bounds("QueuePlaying", "QueueConsole");
            if r.0 >= b.0 + 80. && r.0 < b.right() - 100. {
                return;
            }
        }
        // Some WPF scenes were captured with repeat already on. Ignore
        // their baked button fill and use only the live state for the arrows.
        if id == "RepeatButton" && !o.bounds && o.path.is_empty() {
            return;
        }
        // The WPF title bar exports a second divider directly above AccentLine.
        if id == "TitleBar" && r.3 == 0. && o.width > 0. {
            return;
        }
        if id == "AccentLine" {
            // Match the WPF DrawSpectrum accent without carrying a stale beat
            // into the library when audio analysis has stopped.
            let beat = if self.tab == "Home" && self.play {
                self.meter.beat.clamp(0., 1.)
            } else {
                0.
            };
            let alpha = ((ink >> 24) as f32 * (0.65 + 0.35 * beat)).round() as u32;
            ink = (ink & 0xffffff) | (alpha << 24);
        }
        let mut edge = match id {
            "CloseButton" if !o.path.is_empty() => self.color("LabelInk"),
            "RepeatButton" => self.color("Neutral"),
            _ => self.tint(o.stroke),
        };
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
                "BigClock" => scopes::clock(self, c, r),
                "Volume" => slider(
                    c,
                    self,
                    r,
                    (core::position(self.settings.volume) / 113.) as f32,
                    id,
                ),
                "SeekBar" => slider(c, self, self.seek_bounds(r), self.frac(), id),
                "GrainSlider" => slider(
                    c,
                    self,
                    r,
                    self.settings.grain[self.settings.theme] as f32 / 100.,
                    id,
                ),
                "GlowSlider" => slider(
                    c,
                    self,
                    r,
                    self.settings.glow[self.settings.theme] as f32 / 100.,
                    id,
                ),
                "SpaceSlider" => slider(c, self, r, self.settings.eq.space as f32 / 100., id),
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
                "EqMeter" if self.index.is_some() => {
                    // Align the analyser bins with the ten octave-spaced bands.
                    let pos = |hz: i32| {
                        r.0 + r.2 * ((0.5 + (hz as f32 / 31.25).log2()) / 10.).clamp(0., 1.)
                    };
                    let ink = self.color("Positive") & 0x00ffffff;
                    for (edges, level) in crate::model::EDGES.windows(2).zip(&self.meter.bands) {
                        let x = pos(edges[0]);
                        let w = pos(edges[1]) - x - 3.;
                        let h = r.3 * level.clamp(0., 1.);
                        if w > 0. && h > 0. {
                            c.rect(Rect(x + 1.5, r.bottom() - h, w, h), ink | 0x21000000);
                            c.rect(Rect(x + 1.5, r.bottom() - h, w, 1.), ink | 0x70000000);
                        }
                    }
                }
                "EqGraph" => {
                    for i in 0..=8 {
                        let y = r.1 + r.3 * i as f32 / 8.;
                        let (ink, width) = if i == 4 {
                            (self.color("Line"), 1.5)
                        } else {
                            (self.color("SoftLine"), 1.)
                        };
                        c.line((r.0, y), (r.right(), y), ink, width);
                    }
                    c.eq_curve(r, self.settings.gains(), accent);
                }
                "MonoSwatch" => c.rect(
                    r,
                    crate::model::hex(&self.mono).unwrap_or(self.settings.mono),
                ),
                _ => {
                    if let Some(i) = number(id, "Band") {
                        let value = self.settings.gains()[i];
                        let x = r.0 + r.2 * 0.5;
                        c.rect(Rect(x - 1., r.1 + 6., 2., r.3 - 12.), self.color("Line"));
                        let y = r.1 + 7. + (r.3 - 14.) * (0.5 - value as f32 / 24.);
                        let thumb = Rect((x - 14.).round(), (y - 7.).round(), 28., 14.);
                        c.glow(thumb, self.light(accent, 10., 0.63));
                        c.rect(thumb, self.color("Ground"));
                        c.rect(Rect(thumb.0 + 1., thumb.1 + 1., 26., 12.), accent);
                        c.rect(Rect(thumb.0 + 6., thumb.1 + 6., 16., 2.), selected);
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
            // Keep the numeric run in DataFace. Selecting the Japanese face for
            // the entire caption also replaces its fixed-width spaces.
            if id == "HistoryPanel"
                && let Some(prefix) = s.strip_suffix('秒')
            {
                let unit = o.size;
                let caption = prefix.trim_end().replace("   /   ", "  /  ");
                c.text(
                    Rect(r.0, r.1, r.2 - 1.5 * unit, r.3),
                    &caption,
                    &o.font,
                    o.size,
                    o.weight,
                    ink,
                    1,
                );
                c.text(
                    Rect(r.right() - unit, r.1, unit, r.3),
                    "秒",
                    &o.font,
                    o.size,
                    o.weight,
                    ink,
                    2,
                );
                return;
            }
            // The export measures only three digits. Move the caption and
            // the start of the number together, keeping the right edge fixed.
            if id == "LibraryArea" && (old == "000" || old.starts_with("表示件数")) {
                let extra = self.display_len().to_string().len().saturating_sub(3) as f32 * o.size;
                r.0 -= extra;
                if old == "000" {
                    r.2 += extra + 5.;
                    c.text(
                        Rect(r.0 - 6., r.1 - 2., r.2 + 6., r.3 + 4.),
                        &s,
                        &o.font,
                        o.size,
                        o.weight,
                        ink,
                        1,
                    );
                    return;
                }
            }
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
            if let Some(on) = nav {
                ink = if on { self.color("NavText") } else { quiet }
            }
            // Warning colours do not change the text allocation. The exported
            // "0%" box alone is too narrow for a three-digit volume.
            if self.settings.volume > 100.
                && (matches!(id, "ReadGain" | "Percent") || (id == "Gauges" && old == "0%"))
            {
                ink = if self.settings.volume > 200. {
                    0xffff4431
                } else {
                    accent
                };
            }
            match id {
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
                "EqStatus" => {
                    c.text(
                        Rect(r.right() - 122., r.1, 122., r.3),
                        &s,
                        &o.font,
                        o.size,
                        o.weight,
                        if s == "LIVE" {
                            self.color("Positive")
                        } else {
                            quiet
                        },
                        1,
                    );
                    return;
                }
                "QueueSummary" => r = self.queue_bounds(r),
                "MoscowCondition" => {
                    if s.is_empty() {
                        return;
                    }
                    let Some(temp) = self.design.screens["Home"]
                        .iter()
                        .find(|v| v.id == "MoscowTemperature" && v.text.is_some())
                    else {
                        return;
                    };
                    let end = self.design.bounds("Home", "WeatherCell").right() - 6.;
                    let x = temp.rect.0 + c.temperature_width(temp, &self.weather[0]);
                    let glyphs = s.chars().count() as f32;
                    let gap = (end - x - glyphs * o.size).clamp(5., 10.);
                    let width = end - x - gap;
                    let size = o.size.min((width - 1.) / glyphs);
                    let center = temp.rect.1 + temp.rect.3 * 0.5;
                    c.text(
                        Rect(x + gap, center - r.3 * 0.5, width, r.3),
                        &s,
                        &o.font,
                        size,
                        o.weight,
                        ink,
                        0,
                    );
                    return;
                }
                "Percent" | "Elapsed" | "ReadGain" | "GrainValue" | "GlowValue" | "EqPower"
                | "MoscowTemperature" | "CurrentOrigin" | "TitleText" | "Sub" => {
                    r.2 = r.2.max(match id {
                        "Sub" | "TitleText" => 350.,
                        "CurrentOrigin" => 160.,
                        "ReadGain" => 100.,
                        "MoscowTemperature" => 76.,
                        "EqPower" => 53.,
                        _ => 62.,
                    });
                }
                "Duration" | "ProgressValue" | "Gauges" if old == "0%" || id == "Duration" => {
                    r.0 -= 44.;
                    r.2 += 44.;
                    c.lit_text(
                        r,
                        &s,
                        &o.font,
                        o.size,
                        o.weight,
                        ink,
                        1,
                        (id == "ProgressValue").then(|| self.light(text, 8., 0.34)),
                    );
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
                "RandomSource"
                    | "DailySource"
                    | "WeeklySource"
                    | "SourcePaths"
                    | "RandomNote"
                    | "DailyNote"
                    | "WeeklyNote"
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
            let glow = match id {
                "MoscowTemperature" | "RainChance" | "SnowChance" => {
                    Some(self.light(text, 8., 0.34))
                }
                "ReadGain" => Some(self.light(accent, 9., 0.44)),
                _ => None,
            };
            c.lit_text(
                Rect(r.0, r.1 - 2., r.2 + 2., r.3 + 4.),
                &s,
                &o.font,
                o.size,
                o.weight,
                ink,
                o.align,
                glow,
            );
        } else {
            if ink == 0x6effffff || id == "BeatAlarm" {
                let color = if id == "BeatAlarm" {
                    self.color("ClockFrame")
                } else {
                    accent
                };
                if id == "BeatAlarm" && self.settings.theme != 0 {
                    c.hatch_glow(r, self.light(self.color("ClockDigits"), 11., 0.8));
                }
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
                c.glow(r, self.light(accent, 26., 0.8))
            }
            if id == "PlayButton" && !o.path.is_empty() && self.play {
                c.rect(Rect(r.0 - 2., r.1, 6., r.3), selected);
                c.rect(Rect(r.0 + 9., r.1, 6., r.3), selected);
                return;
            }
            if ((id == "SpeedButton" && self.speed == 1.)
                || (id == "MuteButton" && self.settings.volume <= 0.))
                && !o.path.is_empty()
            {
                c.icon_glow(
                    o,
                    self.light(self.color("LabelInk"), 8., 0.33),
                    ink >> 24 != 0,
                )
            }
            if id == "MuteButton" && self.settings.volume > 0. {
                c.speaker(r, self.light(self.color("LabelInk"), 8., 0.33));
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
                c.glow(r, self.light(ink, 10., 0.58));
                c.rect(r, ink);
                return;
            }
            if (id == "RepeatButton" && self.repeat)
                || (id == "NowLike" && self.song().is_some_and(|s| self.liked(s)))
            {
                let filled = id == "NowLike";
                edge = if filled { accent } else { self.color("Liked") };
                if filled {
                    ink = edge;
                }
                c.icon_glow(o, self.light(edge, 9., 0.62), filled);
            }
            if let Some(on) = choice {
                if ink >> 24 > 0 {
                    ink = if on { accent } else { self.color("Raised") };
                }
                if edge >> 24 > 0 && (id.starts_with("Preset") || id == "EqPower") {
                    edge = if on {
                        accent
                    } else if id == "EqPower" {
                        self.color("Line")
                    } else {
                        self.color("SoftLine")
                    };
                }
            }
            if let Some(on) = nav
                && ink >> 24 > 0
            {
                ink = if on { accent } else { self.color("Ground") }
            }
            if id.starts_with("Pulse") {
                // Use the source diagram's 456 x 206 coordinate system. The
                // exported transform includes a snapshot of the WPF animation.
                let node = self.design.bounds(self.page(), "RandomSource");
                let sx = node.2 / 172.;
                let sy = node.3 / 77.;
                let (x, y, dx, dy, period) = match id {
                    "PulseTop" => (228., 72., 228., 111., 1080),
                    "PulseLeft" => (133., 156., 212., 125., 1580),
                    "PulseRight" => (323., 156., 244., 125., 1580),
                    _ => return,
                };
                let f = ((self.now() * 24 / 1000) * 1000 / 24 % period) as f32 / period as f32;
                let mark = Rect(
                    node.0 + (x + (dx - x) * f - 142. - 4.5) * sx,
                    node.1 + (y + (dy - y) * f - 3. - 4.5) * sy,
                    9. * sx,
                    9. * sy,
                );
                let ink = self.color("Packet");
                if self.settings.theme != 0 {
                    c.glow(mark, self.light(ink, 12., 0.95));
                }
                c.rect(mark, ink);
                return;
            }
            c.shape(o, ink, edge);
        }
    }
    fn scene(&self, c: &Canvas, key: &str, hits: &mut Vec<(Rect, String)>) {
        let mut replacing = false;
        for o in &self.design.screens[key] {
            if o.id == "More" && self.likes_page() && !self.likes_stalled() {
                continue;
            }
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
                let area = match o.id.as_str() {
                    "SeekBar" => self.seek_bounds(o.rect),
                    "DockQueue" => self.queue_bounds(o.rect),
                    _ => o.rect,
                };
                hits.push((area, o.id.clone()));
                let active = match o.id.as_str() {
                    "LibraryTab" => matches!(
                        self.tab.as_str(),
                        "Files" | "Daily" | "Weekly" | "Likes" | "Sets"
                    ),
                    "HomeTab" | "SearchTab" | "WaveTab" | "QueueTab" | "FilesTab" | "DailyTab"
                    | "WeeklyTab" | "LikesTab" | "SetsTab" => {
                        o.id.trim_end_matches("Tab") == self.tab
                    }
                    _ => false,
                };
                if active {
                    c.glow(o.rect, self.active_light());
                }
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
        // DockPanel's first 30 DIPs belong to the XAML table header.
        if self.design.screens[self.page()]
            .iter()
            .any(|o| o.id == "LibraryArea" && o.text.as_deref() == Some("000"))
            && !(self.tab == "Search" && self.artists.strip())
        {
            r.1 += 30.;
            r.3 = (r.3 - 30.).max(0.);
        }
        if self.tab == "Search" && self.artists.strip() && !self.artists.all {
            r.1 += 80.;
            r.3 -= 80.
        }
        r
    }
    fn draw_rows(&self, c: &Canvas, hits: &mut Vec<(Rect, String)>) {
        let r = self.row_area();
        c.clip(r);
        let visible = (r.3 / 58.).ceil() as usize;
        let mut rows = self.display_rows().skip(self.scroll);
        for (i, (index, t)) in rows.by_ref().take(visible).enumerate() {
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
            let cover = Rect(row.0 + 10., row.1 + 7., 44., 44.);
            c.rect(cover, self.color("Tile"));
            c.label(
                Rect(cover.0 + 16., row.1 + 8., 28., 40.),
                if active && self.play { "▶" } else { "♫" },
                16.,
                self.color("Accent"),
            );
            // The thumbnail is part of the track row, including after it loads.
            c.track_cover(t, Some(cover));
            let title_x = cover.right() + 15.;
            let badge = if t.is_playlist && self.tab == "Artist" {
                Some(if self.artists.section == 2 {
                    "ALBUM"
                } else {
                    "PLAYLIST"
                })
            } else if t.local() {
                Some(if t.link.to_ascii_lowercase().ends_with("mp3") {
                    "MP3"
                } else {
                    "WAV"
                })
            } else {
                None
            };
            let title_right = if let Some(label) = badge {
                c.label(
                    Rect(row.right() - 150., row.1, 98., 58.),
                    label,
                    12.,
                    self.color("Quiet"),
                );
                row.right() - 174.
            } else {
                row.right() - 56.
            };
            let title_width = title_right - title_x;
            c.text(
                Rect(title_x, row.1 + 5., title_width, 25.),
                &t.name,
                "Segoe UI",
                14.,
                600,
                self.color("Text"),
                0,
            );
            let by = Rect(title_x, row.1 + 28., title_width, 22.);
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
                let liked = !t.is_playlist && self.liked(t);
                let heart_color = self.color(if liked { "Accent" } else { "Quiet" });
                c.lit_text(
                    heart,
                    if t.is_playlist {
                        "›"
                    } else if liked {
                        "♥"
                    } else {
                        "♡"
                    },
                    "Segoe UI",
                    22.,
                    500,
                    heart_color,
                    0,
                    liked.then(|| self.light(heart_color, 9., 0.62)),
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
        c.pop();
        // Visible rows claim both slots first. Nothing is queued for old scroll positions.
        for (_, t) in rows.take(3) {
            c.track_cover(t, None);
        }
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
            c.lit_text(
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
                (active == Some(i)).then(|| self.light(self.color("Accent"), 12., 0.54)),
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
        self.prepare_cover(c);
        let d = &self.design;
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
            if bounds.2 > 0.
                && !(self.tab == "Home" && self.expanded.is_some())
                && c.track_cover(t, Some(bounds))
                && !self.login
            {
                hits.push((bounds, "CoverMain".into()));
            }
            if self.page() == "QueuePlaying" {
                let b = d.bounds("QueuePlaying", "QueueConsole");
                let art = Rect(b.0 + 10., b.1 + 9., 60., 60.);
                c.track_cover(t, Some(art));
                self.queue_console(c, b, &t.artist, &t.name);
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
        if self.likes_page() && self.display_len() == 0 {
            let r = self.row_area();
            c.label(
                Rect(r.0 + 12., r.1 + 12., r.2 - 20., 32.),
                if self.syncing_likes() {
                    "愛聴曲を読み込み中…"
                } else if self.likes_stalled() {
                    "同期が中断されました。続行で再試行"
                } else if self.filter.trim().is_empty() {
                    "愛聴曲なし"
                } else {
                    "該当楽曲なし"
                },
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
                let queue = d.bounds(self.page(), "OpenQueue");
                let btn = Rect(queue.0 - 70., queue.1, 64., queue.3);
                c.text(
                    btn,
                    if self.shows_next {
                        "音源選択"
                    } else {
                        "次曲"
                    },
                    "Geist",
                    13.,
                    400,
                    self.color("LabelInk"),
                    2,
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
            if self.popup == "Theme" && self.settings.theme == 2 {
                let b = d.bounds("Theme", "GlowSlider");
                let w = (b.2 - 8.) / 3.;
                for (i, (id, label, mode)) in [
                    ("MonoAuto", "AUTO", None),
                    ("MonoLight", "LIGHT", Some(false)),
                    ("MonoDark", "DARK", Some(true)),
                ]
                .into_iter()
                .enumerate()
                {
                    let r = Rect(b.0 + i as f32 * (w + 4.), b.bottom() + 9., w, 30.);
                    let selected = self.settings.mono_dark == mode;
                    let fg = self.color(if selected { "Ground" } else { "Text" });
                    c.rect(
                        r,
                        self.color(if selected {
                            "Text"
                        } else if self.hover == id {
                            "OnHover"
                        } else {
                            "Panel"
                        }),
                    );
                    c.rim(r, self.color(if selected { "Text" } else { "Line" }), 1.);
                    c.text(r, label, "Geist Mono", 12., 600, fg, 2);
                    if selected {
                        c.rect(Rect(r.0, r.bottom() - 3., r.2, 3.), self.color("Accent"));
                    }
                    hits.push((r, id.into()));
                }
            }
            if self.popup == "Lyrics" {
                self.draw_lyrics(c, &mut hits)
            }
        }
        if self.hover == "SeekBar" {
            let r = self.seek_bounds(d.bounds(self.page(), "SeekBar"));
            let x = self.mouse.0.clamp(54., d.w - 54.);
            let tip = Rect(x - 50., r.1 - 25., 100., 24.);
            c.rect(tip, self.color("Panel"));
            c.text(
                tip,
                &timestamp(slider_fraction("SeekBar", r, self.mouse.0) as f64 * self.length),
                "Geist Mono",
                13.,
                500,
                self.color("Text"),
                2,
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
        self.draw_cover_view(c, &mut hits);
        self.hits = hits;
        c.end()
    }
}
