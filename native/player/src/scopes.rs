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
    let glow = if p.settings.theme == 0 {
        0.
    } else {
        p.settings.glow[p.settings.theme] as f32 / 50.
    };
    for (i, offset) in [0., 25., 59., 84., 116., 136.].into_iter().enumerate() {
        let n = digits[i / 2] / if i % 2 == 0 { 10 } else { 1 } % 10;
        let size = if i < 4 { 1. } else { 0.78 };
        for pass in 0..3 {
            for (j, seg) in SEG.iter().enumerate() {
                let active = MASK[n] & (1 << j) != 0;
                if active != (pass > 0) {
                    continue;
                }
                let at =
                    |a: f32, b: f32| transform(offset + a * size, 37. * (1. - size) + b * size);
                if pass == 1 {
                    if glow > 0. {
                        let (a, b) = [
                            (10.5, 2.),
                            (18.9, 9.5),
                            (18.9, 27.5),
                            (10.5, 35.),
                            (2.1, 27.5),
                            (2.1, 9.5),
                            (10.5, 18.5),
                        ][j];
                        c.bloom(
                            at(a, b),
                            s * size,
                            if matches!(j, 0 | 3 | 6) {
                                (14, 0)
                            } else {
                                (0, 13)
                            },
                            lit,
                            glow,
                        );
                    }
                } else {
                    let pts: Vec<_> = seg.iter().map(|&(a, b)| at(a, b)).collect();
                    c.poly(&pts, if active { lit } else { dim }, 0.);
                }
            }
        }
    }
    for (a, b, radius) in [
        (52.5, 11., 2.),
        (52.5, 26., 2.),
        (110., 16., 1.6),
        (110., 28., 1.6),
    ] {
        let pos = transform(a, b);
        if glow > 0. {
            c.bloom(pos, s * radius * 14. / 32., (0, 0), lit, glow);
        }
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
    let original = p.settings.theme == 0;
    let modern = p.settings.theme == 1;
    let tone = |eva, key| if original { eva } else { p.color(key) };
    let txt = tone(0xfff4e8dc, "Text");
    let base = tone(0xff060405, if modern { "Surface" } else { "Ground" });
    let off = tone(0xff1b0e0d, if modern { "Ground" } else { "Surface" });
    let grid = tone(0xff4e361f, "SoftLine");
    let tick = tone(0xb3eedecb, "Quiet");
    let hash = tone(0x786f6258, "Line");
    let mint = tone(0xff5ee39b, "Positive");
    let amber = tone(0xfff08724, "Accent");
    let red = if modern {
        0xff8f9bdc
    } else {
        tone(0xffef221b, "SeriesEnd")
    };
    let trails = if original {
        [0xffffdb83, 0xffff9827, 0xffff2d22]
    } else {
        [amber, p.color("Neutral"), red]
    };
    let alpha =
        |ink: u32, k: f32| (ink & 0xffffff) | ((((ink >> 24) as f32 * k).round() as u32) << 24);
    let names = [
        "24–100",
        "100–290",
        "290–860",
        "860–1.8k",
        "1.8–6.2k",
        "6.2–16k",
    ];
    let label = |r: Rect, t: &str, color| {
        c.text(
            r,
            t,
            if original {
                "Share Tech Mono"
            } else {
                "Geist Mono"
            },
            11_f32.min(
                (r.2 - 2.) / (t.chars().count().max(1) as f32 * if original { 0.56 } else { 0.61 }),
            ),
            if original { 700 } else { 400 },
            color,
            2,
        )
    };
    c.clip(r);
    c.rect(r, base);
    match mode {
        0 => {
            let axis = !compact && h > 95.;
            let top = y + if axis { 14. } else { 0. };
            let bottom = y + h - if axis { 22. } else { 0. };
            let center = (top + bottom) * 0.5;
            if axis {
                for b in [top, bottom] {
                    c.line((x, b), (x + w, b), tick, 1.)
                }
                for i in 1..6 {
                    let a = x + w * i as f32 / 6.;
                    for b in [top + 12., center, bottom - 12.] {
                        c.line((a - 4., b), (a + 4., b), hash, 1.);
                        c.line((a, b - 4.), (a, b + 4.), hash, 1.);
                    }
                }
                for i in -5..=5 {
                    let a = x + w * (0.5 + i as f32 * 0.087);
                    c.line(
                        (a, bottom),
                        (a, bottom + if i == 0 { 6. } else { 3. }),
                        tick,
                        1.,
                    );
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
            let period = w * 0.82;
            let width = w + period;
            let height = bottom - top;
            let amp = height * 0.39;
            let end = p.color("SeriesEnd");
            let pulse = tone(0xc1fb6fc0, "SeriesMid");
            let drift = (p.wave_time % 17000) as f32 / 17000.;
            c.clip(Rect(x, top, w, height));
            let key = [
                w.to_bits(),
                height.to_bits(),
                amber,
                end,
                pulse,
                compact as u32,
            ];
            c.wave(
                Rect(x + (drift - 1.) * period, top, width, height),
                key,
                || {
                    let mut strokes = Vec::new();
                    for (i, col) in PHASES.iter().enumerate() {
                        let k = (i as f32 - 9.) / 9.;
                        let dx = (0.54 + k * 0.23 - 0.072 * k * k) * w;
                        let ink = if original {
                            0xff000000 | col
                        } else {
                            alpha(
                                if i < 9 { amber } else { end },
                                0.32 + 0.68 * (1. - (i as f32 - 8.5).abs() / 8.5),
                            )
                        };
                        let curve: Vec<_> = (0..=364)
                            .flat_map(|j| {
                                let t = j as f32 * width / 364.;
                                [t, height / 2. - amp * ((t - dx) * TAU / period).cos()]
                            })
                            .collect();
                        if !original {
                            strokes.push((curve.clone(), alpha(ink, 0.095), 5.));
                        }
                        strokes.push((curve, ink, 1.15));
                    }
                    if !compact {
                        let curve = (0..=728)
                            .flat_map(|j| {
                                let t = j as f32 * width / 728.;
                                [t, height / 2. + amp * 0.26 * (t * TAU * 8. / period).sin()]
                            })
                            .collect();
                        strokes.push((curve, alpha(pulse, 0.48), 1.));
                    }
                    strokes
                },
            );
            c.pop();
        }
        1 => {
            let (cols, rows) = if compact { (6, 8) } else { (16, 20) };
            let cell = (w - 20.) / cols as f32;
            let unit = ((h - 33.) / rows as f32).max(1.);
            for i in 0..cols {
                let level = if compact {
                    meter.levels[i]
                } else {
                    meter.bands[i]
                };
                let count = (level * rows as f32).round_ties_even() as usize;
                let a = x + 12. + i as f32 * cell;
                for j in 0..rows {
                    let ink = if j >= count {
                        off
                    } else if compact {
                        if count < 4 { red } else { mint }
                    } else if j >= 17 {
                        red
                    } else if j >= 14 {
                        amber
                    } else {
                        mint
                    };
                    let box_ = Rect(
                        a,
                        y + h - 23. - unit * (j + 1) as f32,
                        (cell - 4.).max(1.),
                        (unit - 2.).max(1.),
                    );
                    if !modern {
                        c.rect(box_, ink);
                        continue;
                    }
                    let (fill, edge) = if j >= count {
                        (0, 0xff27272a)
                    } else if ink == red {
                        (0xff7e1f10, p.color("Alert"))
                    } else if j % 2 == 0 {
                        let blue = p.color("SeriesEnd");
                        (alpha(blue, 0.42), blue)
                    } else {
                        (alpha(red, 0.38), red)
                    };
                    c.rect(box_, fill);
                    c.rim(box_, edge, 1.);
                    if ink == red {
                        let mid = box_.1 + box_.3 * 0.5;
                        c.line(
                            (a + box_.2 * 0.2, mid),
                            (a + box_.2 * 0.8, mid),
                            trails[0],
                            1.6,
                        );
                    }
                }
                let hz = crate::model::EDGES[i];
                let s = if compact {
                    if w < 360. {
                        format!("{:02}", i + 1)
                    } else {
                        names[i].to_string()
                    }
                } else if hz >= 1000 {
                    format!("{}k", (hz as f32 / 100.).round_ties_even() / 10.)
                } else {
                    hz.to_string()
                };
                label(Rect(a, y + h - 21., cell - 4., 18.), &s, txt);
            }
            let b = y + h - 23. - if compact { 3.5 } else { 17. } * unit;
            if !original {
                c.line((x + 12., b), (x + w - 12., b), alpha(trails[2], 0.14), 5.);
            }
            c.line((x + 12., b), (x + w - 12., b), trails[2], 1.6);
        }
        _ => {
            let detailed = !compact && w >= 535.;
            let channels = ((h / 19.) as usize).clamp(2, 6);
            let lane = (h - if detailed { 36. } else { 6. }) / channels as f32;
            let length = (w - if detailed { 265. } else { 130. }).max(1.);
            if detailed {
                for i in 0..=4 {
                    let a = x + 64. + length * i as f32 / 4.;
                    c.line((a, y + h - 30.), (a, y + h - 25.), trails[1], 1.6);
                    let t = if i == 4 {
                        "現在".into()
                    } else {
                        format!("{} s", 3 * i - 12)
                    };
                    label(
                        Rect(a - 26., y + h - 22., 52., 18.),
                        &t,
                        if i == 4 { txt } else { amber },
                    );
                }
            }
            for i in 0..channels {
                let idx = ((i * 5) as f32 / (channels - 1) as f32).round_ties_even() as usize;
                let b = y + 3. + lane * (i as f32 + 0.5);
                let value = meter.levels[idx];
                let ink = [mint, amber, red][idx % 3];
                let trail = Rect(x + 64., b - lane * 0.37, length, lane * 0.74);
                c.rect(trail, off);
                c.rim(trail, grid, 1.);
                c.line((trail.0, b), (trail.right(), b), grid, 1.);
                let color = trails[idx % 3];
                if p.index.is_some() || meter.energy > 0. {
                    // Slide the 100 ms samples every frame, joining the newest
                    // one to the current level at the stationary right edge.
                    let phase = meter.history_phase();
                    let mut points = Vec::with_capacity(121);
                    for k in 0..120 {
                        points.push(point(
                            trail.0 + length * (k as f32 - phase) / 119.,
                            b + lane * (0.31 - 0.62 * meter.past(k)[idx]),
                        ));
                    }
                    if phase > 0. {
                        points.push(point(trail.right(), b + lane * (0.31 - 0.62 * value)));
                    }
                    c.clip(trail);
                    let opacity = 0.24 + 0.76 * (meter.energy * 3.).min(1.);
                    if !original {
                        c.poly(&points, alpha(color, opacity * 0.14), 5.);
                    }
                    c.poly(&points, alpha(color, opacity), 1.6);
                    c.pop();
                }
                c.line(
                    (trail.right(), trail.1),
                    (trail.right(), trail.bottom()),
                    trails[1],
                    1.6,
                );
                let title = if detailed {
                    names[idx].into()
                } else {
                    format!("CH {:02}", idx + 1)
                };
                label(Rect(x + 4., b - 9., 58., 18.), &title, ink);
                let readout = Rect(trail.right() + 10., b - lane * 0.35, 46., lane * 0.7);
                label(
                    readout,
                    &format!("{}%", (100. * value).round_ties_even()),
                    ink,
                );
                if detailed {
                    let bar = Rect(x + w - 134., readout.1, 119., readout.3);
                    c.rect(bar, off);
                    c.rim(bar, grid, 1.);
                    c.rect(Rect(bar.0, bar.bottom() - 3., bar.2 * value, 3.), ink);
                    label(bar, &format!("{} Hz", names[idx]), ink);
                } else {
                    c.rim(readout, color, 1.6);
                }
            }
        }
    }
    c.pop()
}
