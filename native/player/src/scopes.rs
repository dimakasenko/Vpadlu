use crate::{
    model::Player,
    paint::{Canvas, Rect, point},
};
use std::f32::consts::TAU;
use windows::Win32::System::SystemInformation::GetLocalTime;

pub fn clock(p: &Player, c: &Canvas, r: Rect) {
    const MASK: [u8; 10] = [0x3f, 0x06, 0x5b, 0x4f, 0x66, 0x6d, 0x7d, 0x07, 0x7f, 0x6f];
    const SEG: [&[(f32, f32)]; 7] = [
        &[(2., 0.), (19., 0.), (16., 4.), (5., 4.)],
        &[
            (20., 1.),
            (21., 3.),
            (21., 16.),
            (19., 18.),
            (16.8, 16.),
            (16.8, 5.),
        ],
        &[
            (19., 19.),
            (21., 21.),
            (21., 34.),
            (20., 36.),
            (16.8, 32.),
            (16.8, 21.),
        ],
        &[(2., 37.), (19., 37.), (16., 33.), (5., 33.)],
        &[
            (1., 36.),
            (0., 34.),
            (0., 21.),
            (2., 19.),
            (4.2, 21.),
            (4.2, 32.),
        ],
        &[
            (1., 1.),
            (0., 3.),
            (0., 16.),
            (2., 18.),
            (4.2, 16.),
            (4.2, 5.),
        ],
        &[
            (3., 18.5),
            (5.3, 16.),
            (15.7, 16.),
            (18., 18.5),
            (15.7, 21.),
            (5.3, 21.),
        ],
    ];
    let seconds = p.elapsed as usize;
    let digits = if p.wall || p.length <= 0. {
        let t = unsafe { GetLocalTime() };
        [t.wHour as usize, t.wMinute as usize, t.wSecond as usize]
    } else if seconds >= 3600 {
        [seconds / 3600, seconds / 60 % 60, seconds % 60]
    } else {
        [
            seconds / 60,
            seconds % 60,
            (p.elapsed * 100.) as usize % 100,
        ]
    };
    let s = (r.2 / 156.).min(r.3 / 37.);
    let x = r.0 + (r.2 - 156. * s) / 2. + 3. * s;
    let y = r.1 + (r.3 - 37. * s) / 2.;
    let lit = p.color("ClockDigits");
    let dim = p.color("ClockDim");
    let transform = |a: f32, b: f32| point(x + s * (a - 0.077 * b), y + s * b);
    let glow = p.settings.glow[p.settings.theme] as u32;
    for (i, offset) in [0., 25., 59., 84., 116., 136.].into_iter().enumerate() {
        let n = digits[i / 2] / if i % 2 == 0 { 10 } else { 1 } % 10;
        let size = if i < 4 { 1. } else { 0.78 };
        for (j, seg) in SEG.iter().enumerate() {
            let pts: Vec<_> = seg
                .iter()
                .map(|(a, b)| transform(offset + a * size, 37. * (1. - size) + b * size))
                .collect();
            let active = MASK[n] & (1 << j) != 0;
            if active && glow > 0 && p.settings.theme != 0 {
                c.poly(&pts, (lit & 0xffffff) | (glow / 2 << 24), s * 3.);
                c.poly(&pts, (lit & 0xffffff) | (glow / 4 << 24), s * 6.);
            }
            c.poly(&pts, if active { lit } else { dim }, 0.);
        }
    }
    for (a, b, radius) in [
        (52.5, 11., 2.),
        (52.5, 26., 2.),
        (110., 16., 1.6),
        (110., 28., 1.6),
    ] {
        let pos = transform(a, b);
        c.dot(pos.X, pos.Y, s * radius, lit);
    }
}
const PHASES: [u32; 18] = [
    0x6F1C0C, 0x82270C, 0x9C350C, 0xB5410F, 0xD4520C, 0xE55E08, 0xF36D03, 0xFF7F09, 0xFF9827,
    0xFF7543, 0xFE5C67, 0xFC548D, 0xE24BAA, 0xC35AC5, 0x976AE0, 0x646DEC, 0x427EFC, 0x358DFF,
];
pub fn draw(p: &Player, c: &Canvas, r: Rect, mode: usize, compact: bool) {
    let Rect(x, y, w, h) = r;
    let meter = &p.meter;
    let txt = p.color("Text");
    let accent = p.color("Accent");
    let off = if p.settings.theme == 0 {
        0xff1b0e0d
    } else {
        p.color("Panel")
    };
    let label = |r: Rect, t: &str, color| {
        c.text(
            r,
            t,
            "Share Tech Mono",
            11_f32.min((r.2 - 2.) / (t.chars().count().max(1) as f32 * 0.56)),
            500,
            color,
            2,
        )
    };
    c.clip(r);
    c.rect(r, p.color("Ground"));
    match mode {
        0 => {
            let axis = h > 150.;
            let top = y + if axis { 14. } else { 0. };
            let bottom = y + h - if axis { 22. } else { 0. };
            let center = (top + bottom) * 0.5;
            let amp = (bottom - top) * 0.39;
            if axis {
                for b in [top, bottom] {
                    c.line((x, b), (x + w, b), 0x99eedecb, 1.)
                }
                for i in 1..6 {
                    let a = x + w * i as f32 / 6.;
                    for b in [top + 12., center, bottom - 12.] {
                        c.line((a - 4., b), (a + 4., b), 0x786f6258, 1.);
                        c.line((a, b - 4.), (a, b + 4.), 0x786f6258, 1.);
                    }
                }
                for i in -5..=5 {
                    let a = x + w * (0.5 + i as f32 * 0.087);
                    c.line((a, bottom), (a, bottom + 4.), 0x88eedecb, 1.);
                    label(
                        Rect(a - 14., bottom + 4., 28., 15.),
                        &if i > 0 {
                            format!("+{i}")
                        } else {
                            i.to_string()
                        },
                        txt,
                    );
                }
            }
            let drift = (p.now() % 17000) as f32 / 17000.;
            let mut curve = Vec::with_capacity(221);
            for (i, &col) in PHASES.iter().enumerate() {
                let k = (i as f32 - 9.) / 9.;
                let dx = 0.54 + k * 0.23 - 0.072 * k * k;
                let ink = if p.settings.theme == 0 {
                    0xff000000 | col
                } else if p.settings.theme == 2 {
                    accent & 0xffffff | (((95. + 150. * (1. - k.abs())) as u32) << 24)
                } else {
                    p.color(["Accent", "SeriesMid", "SeriesEnd"][i / 6])
                };
                curve.clear();
                for j in 0..=220 {
                    let t = j as f32 / 220.;
                    curve.push(point(
                        x + t * w,
                        center - amp * ((t - dx) / 0.82 * TAU + TAU * drift).cos(),
                    ));
                }
                c.poly(&curve, ink, 1.15);
            }
            curve.clear();
            for j in 0..=220 {
                let t = j as f32 / 220.;
                curve.push(point(
                    x + t * w,
                    center + amp * 0.26 * ((t / 0.82 + drift) * TAU * 8.).sin(),
                ))
            }
            c.poly(&curve, 0x8afb6fc0, 1.);
        }
        1 => {
            let rows = if compact { 8 } else { 20 };
            let cols = if compact { 6 } else { 16 };
            let cell = (w - 20.) / cols as f32;
            let unit = (h - 33.) / rows as f32;
            for i in 0..cols {
                let level = if compact {
                    meter.levels[i]
                } else {
                    meter.bands[i]
                };
                let a = x + 12. + i as f32 * cell;
                for j in 0..rows {
                    let ink = if j > rows * 4 / 5 {
                        p.color("LevelInk")
                    } else if j > rows / 2 {
                        accent
                    } else {
                        p.color("Positive")
                    };
                    c.rect(
                        Rect(a, y + h - 23. - unit * (j + 1) as f32, cell - 4., unit - 2.),
                        if j < (level * rows as f32).round() as usize {
                            ink
                        } else {
                            off
                        },
                    );
                }
                let s = if compact {
                    [
                        "24–100",
                        "100–290",
                        "290–860",
                        "860–1.8k",
                        "1.8–6.2k",
                        "6.2–16k",
                    ][i]
                        .into()
                } else {
                    format!("{}", crate::model::EDGES[i])
                };
                label(Rect(a, y + h - 22., cell - 4., 18.), &s, txt);
            }
            let b = y + h - 23. - (if compact { 3.5 } else { 17. }) * unit;
            c.line((x + 12., b), (x + w - 12., b), p.color("LevelInk"), 1.5);
        }
        _ => {
            let channels = ((h / 19.) as usize).clamp(2, 6);
            let lane = (h - 6.) / channels as f32;
            let length = w - 130.;
            for i in 0..channels {
                let idx = ((i * 5) as f32 / (channels - 1) as f32).round() as usize;
                let b = y + 3. + lane * (i as f32 + 0.5);
                let value = meter.levels[idx];
                let ink = [p.color("Positive"), accent, p.color("LevelInk")][i % 3];
                let trail = Rect(x + 64., b - lane * 0.37, length, lane * 0.74);
                c.rect(trail, off);
                c.rim(trail, p.color("SoftLine"), 1.);
                c.line((trail.0, b), (trail.right(), b), p.color("SoftLine"), 1.);
                let color = if i % 3 == 0 { 0xffffdb83 } else { ink };
                if meter.energy > 0. {
                    let points: Vec<_> = (0..120)
                        .map(|k| {
                            point(
                                trail.0 + length * k as f32 / 119.,
                                b + lane * (0.31 - 0.62 * meter.past(k)[idx]),
                            )
                        })
                        .collect();
                    c.poly(&points, color, 1.5);
                }
                c.line(
                    (trail.right(), trail.1),
                    (trail.right(), trail.bottom()),
                    color,
                    1.5,
                );
                label(
                    Rect(x + 5., b - 9., 56., 18.),
                    &format!("CH {:02}", i + 1),
                    ink,
                );
                let readout = Rect(x + w - 56., b - lane * 0.35, 46., lane * 0.7);
                c.rim(readout, color, 1.5);
                label(readout, &format!("{:.0}%", 100. * value), ink);
            }
        }
    }
    c.pop()
}
