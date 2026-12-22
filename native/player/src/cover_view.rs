//! An in-window overlay. Coordinates stay in the same design space as the
//! clickable thumbnails, including after a DPI or window size change.
use crate::{
    model::{Player, Song},
    paint::{Canvas, Glow, Rect},
};

const OPEN_MS: i64 = 290;
const CLOSE_MS: i64 = 245;

pub struct CoverView {
    id: String,
    track: Song,
    source: Rect,
    started: i64,
    closing: Option<(i64, f32)>,
    artist_width: Option<f32>,
}

fn ease(t: f32) -> f32 {
    1. - (1. - t.clamp(0., 1.)).powi(3)
}

fn area(w: f32, h: f32) -> Rect {
    let size = (0.7 * h).min(w - 56.).min(h - 128.);
    let left = ((w - size) * 0.5).round();
    let side = w - 2. * left;
    Rect(left, ((h - side - 70.) * 0.5).round(), side, side)
}

fn interpolate(a: Rect, b: Rect, t: f32) -> Rect {
    let mix = |x: f32, y: f32| x + (y - x) * t;
    Rect(mix(a.0, b.0), mix(a.1, b.1), mix(a.2, b.2), mix(a.3, b.3))
}

impl CoverView {
    fn progress(&self, now: i64) -> f32 {
        if let Some((at, initial)) = self.closing {
            let t = ((now - at) as f32 / CLOSE_MS as f32).clamp(0., 1.);
            initial * (1. - t * t * (3. - 2. * t))
        } else {
            ease((now - self.started) as f32 / OPEN_MS as f32)
        }
    }
}

impl Player {
    pub fn open_cover(&mut self, id: &str) {
        let Some((source, _)) = self.hits.iter().rev().find(|(_, key)| key == id) else {
            return;
        };
        let track = if let Some(row) = id.strip_prefix("CoverRow") {
            row.parse::<usize>().ok().and_then(|i| self.rows.get(i))
        } else {
            self.song()
        };
        let Some(track) = track.cloned() else { return };
        self.cover_view = Some(CoverView {
            id: id.into(),
            track,
            source: *source,
            started: self.now(),
            closing: None,
            artist_width: None,
        });
        self.hover.clear();
        self.drag.clear();
    }

    pub fn close_cover(&mut self) {
        let now = self.now();
        if let Some(view) = &mut self.cover_view
            && view.closing.is_none()
        {
            view.closing = Some((now, view.progress(now)));
        }
    }

    pub fn animating_cover(&self) -> bool {
        self.cover_view
            .as_ref()
            .is_some_and(|v| v.closing.is_some() || self.now() - v.started < OPEN_MS + 120)
    }

    pub fn prepare_cover(&mut self, c: &Canvas) {
        let now = self.now();
        if let Some(v) = &self.cover_view {
            let changed =
                !v.id.starts_with("CoverRow") && self.song().is_none_or(|s| s.link != v.track.link);
            if changed || v.closing.is_some() && v.progress(now) <= 0. {
                self.cover_view = None;
                self.hover.clear();
            }
        }
        let mut images = c.covers.borrow_mut();
        if let Some(v) = &self.cover_view {
            images.prepare_preview(&v.track.link, &v.track.artwork);
        } else {
            images.release_preview();
        }
    }

    pub fn draw_cover_view(&mut self, c: &Canvas, hits: &mut Vec<(Rect, String)>) {
        let (w, h) = (self.design.w, self.design.h);
        let now = self.now();
        let accent = self.color("Accent");
        let power = self.settings.glow[self.settings.theme] as f32 / 50.;
        let Some(v) = &mut self.cover_view else {
            return;
        };
        if let Some((r, _)) = hits.iter().find(|(_, id)| id == &v.id) {
            v.source = *r;
        }
        let t = v.progress(now);
        let target = area(w, h);
        let rect = interpolate(v.source, target, t);
        let opacity = |a: f32| ((a.clamp(0., 1.) * 255.).round() as u32) << 24;
        c.rect(v.source, 0xff0a0a0a);
        c.rect(Rect(0., 0., w, h), opacity(0.825 * t));
        // Start the halo once the image is large enough for a shared mask.
        if t > 0.8 {
            let fade = ease((now - v.started - 120) as f32 / 180.) * ((t - 0.8) * 5.).min(1.);
            c.glow(rect, Glow::new(accent, 90., 0.28 * fade, power));
        }
        let fade = ease((now - v.started - 130) as f32 / 165.) * t.powi(3);
        // Keep the text legible over the transport controls without a panel.
        if fade > 0. {
            c.glow(
                Rect(w * 0.5 - 190., target.bottom() + 20., 380., 84.),
                Glow {
                    ink: 0xff000000,
                    radius: 87.,
                    opacity: 0.93 * fade,
                },
            );
        }
        c.covers.borrow().draw_preview(&c.rt, rect);
        if fade > 0. {
            let y = target.bottom() + 27. + 7. * (1. - fade);
            let width = (w - 100.).min(target.2 + 220.);
            let x = (w - width) / 2.;
            c.text(
                Rect(x, y, width, 34.),
                &v.track.name,
                "Segoe UI",
                25.,
                650,
                opacity(fade) | 0xf5f5f5,
                3,
            );
            if !v.track.artist.is_empty() {
                let artist = Rect(x, y + 36., width, 24.);
                c.text(
                    artist,
                    &v.track.artist,
                    "Segoe UI",
                    16.,
                    400,
                    opacity(fade) | 0xc8c8ca,
                    3,
                );
                let measured = *v
                    .artist_width
                    .get_or_insert_with(|| c.artist_width(&v.track.artist));
                let shift = measured.min(width) / 2. + 15.;
                for start in [w / 2. - shift - 21., w / 2. + shift] {
                    for i in 0..3 {
                        let x = start + 7. * i as f32;
                        c.line(
                            (x, artist.1 + 16.),
                            (x + 6., artist.1 + 9.),
                            opacity(fade) | (accent & 0xffffff),
                            3.,
                        );
                    }
                }
            }
        }
        hits.clear();
        hits.push((Rect(0., 0., w, h), "CoverClose".into()));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn fits_small_tall_and_fullscreen() {
        for (w, h) in [(794., 575.), (794., 1400.), (1190., 838.), (1920., 1080.)] {
            let dst = area(w, h);
            assert_eq!(dst.2, dst.3);
            assert!(dst.0 > 0. && dst.1 > 0. && dst.bottom() + 94. < h);
            assert_eq!(dst.0 * 2. + dst.2, w);
        }
    }
    #[test]
    fn reverse_mid_flight_is_continuous() {
        let mut v = CoverView {
            id: "CoverMain".into(),
            track: Default::default(),
            source: Rect(16., 58., 112., 112.),
            started: 0,
            closing: None,
            artist_width: None,
        };
        let t = v.progress(90);
        assert!(t > 0. && t < 1.);
        v.closing = Some((90, t));
        assert_eq!(v.progress(90), t);
        assert_eq!(v.progress(90 + CLOSE_MS), 0.);
    }
}
