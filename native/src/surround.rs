//! Stereo room shared in design with the SoundCloud AudioWorklet. The four
//! delay lines use an orthogonal feedback matrix, with high frequency damping
//! on each pass. The direct signal has no added latency.
use std::{f32::consts::TAU, ptr, slice};

struct RoomLine {
    samples: Box<[f32]>,
    index: usize,
    damped: f32,
}

impl RoomLine {
    fn new(rate: f32, seconds: f32) -> Self {
        Self {
            samples: vec![0.; (rate * seconds).round() as usize].into_boxed_slice(),
            index: 0,
            damped: 0.,
        }
    }

    fn push(&mut self, input: f32, damping: f32) {
        self.damped += damping * (input - self.damped);
        self.samples[self.index] = self.damped;
        self.index += 1;
        if self.index == self.samples.len() {
            self.index = 0;
        }
    }
}

pub struct Surround {
    lines: [RoomLine; 4],
    bass: f32,
    damping: f32,
    low_mid: f32,
    low_side: f32,
    amount: f32,
    step: f32,
}

impl Surround {
    pub fn new(rate: f32) -> Self {
        assert!((8000.0..=384000.0).contains(&rate));
        Self {
            lines: [0.0127, 0.0179, 0.0247, 0.0313].map(|s| RoomLine::new(rate, s)),
            bass: 1. - (-TAU * 180. / rate).exp(),
            damping: 1. - (-TAU * 5700. / rate).exp(),
            low_mid: 0.,
            low_side: 0.,
            amount: 0.,
            step: 1. / (0.018 * rate),
        }
    }

    pub fn reset(&mut self) {
        for line in &mut self.lines {
            line.samples.fill(0.);
            line.index = 0;
            line.damped = 0.;
        }
        self.low_mid = 0.;
        self.low_side = 0.;
        self.amount = 0.;
    }

    pub fn process(&mut self, pcm: &mut [f32], target: f32) -> bool {
        if self.amount == 0. && target == 0. {
            return false;
        }
        for pair in pcm.as_chunks_mut::<2>().0 {
            self.amount += (target - self.amount).clamp(-self.step, self.step);
            let mix = self.amount;
            if mix == 0. {
                self.reset();
                break;
            }
            let mid = (pair[0] + pair[1]) * 0.5;
            let side = (pair[0] - pair[1]) * 0.5;
            self.low_mid += self.bass * (mid - self.low_mid);
            self.low_side += self.bass * (side - self.low_side);
            let m = mid - self.low_mid;
            let s = side - self.low_side;
            // The side signal already has direct widening. Limit its send
            // to avoid comb cancellation on wide stereo recordings.
            let send = 0.35 * s;
            let [a, b, c, d] = self.lines.each_ref().map(|line| line.samples[line.index]);
            // Hadamard matrix scaled by 1/2. Feedback stays below unity
            // throughout a live sweep of SPACE, including at the endpoints.
            let k = 0.5 * (0.50 + 0.24 * mix);
            self.lines[0].push(m + send + k * (a + b + c + d), self.damping);
            self.lines[1].push(m - send + k * (a - b + c - d), self.damping);
            self.lines[2].push(m - send + k * (a + b - c - d), self.damping);
            self.lines[3].push(m + send + k * (a - b - c + d), self.damping);

            // Different early reflections reach each ear. A mono downmix
            // retains the room, and the low end stays in the direct path.
            let l = 0.75 * a + 0.38 * b - 0.44 * c + 0.30 * d;
            let r = 0.26 * a - 0.51 * b + 0.35 * c + 0.74 * d;
            let room = mix * (0.44 + 0.12 * mix);
            pair[0] += mix * (0.53 * s - 0.14 * m) + room * l;
            pair[1] += mix * (-0.53 * s - 0.14 * m) + room * r;
        }
        true
    }
}

#[unsafe(no_mangle)]
extern "C" fn vp_surround_new(rate: i32) -> *mut Surround {
    if !(8000..=384000).contains(&rate) {
        return ptr::null_mut();
    }
    Box::into_raw(Box::new(Surround::new(rate as f32)))
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_surround_reset(state: *mut Surround) {
    if let Some(state) = unsafe { state.as_mut() } {
        state.reset();
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_surround_free(state: *mut Surround) {
    if !state.is_null() {
        drop(unsafe { Box::from_raw(state) });
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_surround(
    state: *mut Surround,
    data: *mut f32,
    len: i32,
    amount: f32,
) -> i32 {
    if state.is_null()
        || data.is_null()
        || len <= 0
        || len % 2 != 0
        || !(0.0..=1.0).contains(&amount)
    {
        return 0;
    }
    let samples = unsafe { slice::from_raw_parts_mut(data, len as usize) };
    i32::from(unsafe { &mut *state }.process(samples, amount))
}

#[cfg(test)]
mod tests {
    use super::*;
    fn tone(hz: f32, phase: f32) -> Vec<f32> {
        (0..9600)
            .flat_map(|i| {
                let v = 0.25 * (i as f32 * TAU * hz / 48000.).sin();
                [v, v * phase]
            })
            .collect()
    }

    #[test]
    fn stereo_room_has_depth_and_a_mono_compatible_tail() {
        for rate in [44100, 48000, 96000] {
            let mut fx = Surround::new(rate as f32);
            let mut pcm = vec![0.; rate * 2];
            // Let the control finish its ramp, then send one centered click.
            fx.process(&mut pcm[..rate / 10], 1.);
            pcm[0] = 0.5;
            pcm[1] = 0.5;
            fx.process(&mut pcm, 1.);
            assert_eq!(pcm[0], pcm[1]);
            assert!(pcm[0] > 0.4);
            let energy = |range: std::ops::Range<usize>| {
                let mut mid = 0.;
                let mut side = 0.;
                for i in range {
                    mid += (pcm[2 * i] + pcm[2 * i + 1]).powi(2);
                    side += (pcm[2 * i] - pcm[2 * i + 1]).powi(2);
                }
                (mid, side)
            };
            let (early, spread) = energy(rate / 100..rate / 20);
            let (late, _) = energy(rate / 16..rate / 4);
            let (end, _) = energy(rate / 2..rate);
            assert!(early > 0.005 && spread > 0.005);
            assert!(late > 0.001 && late < early && end < 1e-5);
        }
    }

    #[test]
    fn space_changes_mono_material_progressively_without_boosting_bass() {
        let diff = |hz: f32, mix: f32| {
            let dry = tone(hz, 1.);
            let mut wet = dry.clone();
            Surround::new(48000.).process(&mut wet, mix);
            let mut energy = 0.;
            let mut residual = 0.;
            for (x, y) in dry[4800..].iter().zip(&wet[4800..]) {
                energy += x * x;
                residual += (x - y) * (x - y);
            }
            (residual / energy).sqrt()
        };
        let default = diff(1350., 0.6);
        assert!(default > 0.15 && diff(1350., 1.) > default * 1.35);
        assert!(diff(40., 0.6) < 0.18);
    }

    #[test]
    fn continuous_blocks_bypass_and_reset() {
        let mut once = tone(1200., 0.4);
        let mut split = once.clone();
        let mut fx = Surround::new(48000.);
        assert!(!fx.process(&mut once, 0.));
        assert_eq!(split, once);
        fx.process(&mut once, 1.);
        fx.reset();
        for part in split.chunks_mut(254) {
            fx.process(part, 1.);
        }
        assert_eq!(split, once);
        let mut fade = tone(1200., 0.4);
        let dry = fade.clone();
        fx.process(&mut fade, 0.);
        assert_eq!(fade[1800..], dry[1800..]);
        fx.process(&mut fade, 0.6);
        fx.reset();
        let mut silence = [0.; 4096];
        fx.process(&mut silence, 0.6);
        assert_eq!(silence, [0.; 4096]);
    }
}
