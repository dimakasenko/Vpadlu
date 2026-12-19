// Shared by SoundCloud and local files. The dispatcher owns this blittable
// frame and passes a monotonic clock. No allocation or retained host pointer.
const BANDS: usize = 16;
const GROUPS: usize = 6;
const HISTORY: usize = 120;

#[repr(C)]
pub struct Meter {
    received: i64,
    advanced: i64,
    sampled: i64,
    head: i32,
    version: i32,
    reference: f32,
    slow_bass: f32,
    pub beat: f32,
    pub energy: f32,
    target: [f32; BANDS],
    pub bands: [f32; BANDS],
    pub levels: [f32; GROUPS],
    history: [[f32; GROUPS]; HISTORY],
}

impl Default for Meter {
    fn default() -> Self {
        Self {
            reference: -200.,
            received: 0,
            advanced: 0,
            sampled: 0,
            head: 0,
            version: 0,
            slow_bass: 0.,
            beat: 0.,
            energy: 0.,
            target: [0.; BANDS],
            bands: [0.; BANDS],
            levels: [0.; GROUPS],
            history: [[0.; GROUPS]; HISTORY],
        }
    }
}

impl Meter {
    /// Fraction of a history sample elapsed at the last display update.
    pub fn history_phase(&self) -> f32 {
        if self.sampled == 0 {
            return 0.;
        }
        (self.advanced - self.sampled).clamp(0, 100) as f32 / 100.
    }
    pub fn past(&self, index: usize) -> &[f32; GROUPS] {
        &self.history[(self.head as usize + index % HISTORY) % HISTORY]
    }
    pub fn accept(&mut self, now: i64, db: &[f32; BANDS]) {
        let peak = db.iter().copied().fold(-200.0, f32::max);
        if peak < -165.0 {
            self.target.fill(0.);
        } else {
            // Let the ceiling fall slowly so changes in track dynamics survive.
            self.reference =
                peak.max(self.reference - (now - self.received).clamp(0, 200) as f32 * 0.003);
            for (i, (level, x)) in self.target.iter_mut().zip(db).enumerate() {
                *level = ((*x - self.reference + 51. + i as f32 * 0.65) / 58.).clamp(0., 1.);
            }
        }
        self.received = now;
    }

    pub fn advance(&mut self, now: i64, playing: bool) {
        let dt = (now - self.advanced).clamp(1, 1000) as f32 * 0.001;
        self.advanced = now;
        if !playing || now - self.received > 200 {
            self.target.fill(0.);
        }
        let attack = 1. - (-dt / 0.028).exp();
        let release = if !playing && now - self.received > 540 {
            1.
        } else {
            1. - (-dt / if playing { 0.135 } else { 0.087 }).exp()
        };
        self.energy = 0.;
        for (x, &target) in self.bands.iter_mut().zip(&self.target) {
            *x += (target - *x) * if target > *x { attack } else { release };
            if *x < 0.003 {
                *x = 0.;
            }
            self.energy = self.energy.max(*x);
        }
        for (level, range) in self
            .levels
            .iter_mut()
            .zip([0..3, 3..6, 6..9, 9..11, 11..14, 14..16])
        {
            *level = self.bands[range].iter().copied().fold(0., f32::max);
        }
        let bass = self.levels[0];
        self.beat = (self.beat * (-dt / 0.115).exp())
            .max(((bass - self.slow_bass - 0.025) * 3.2).clamp(0., 1.));
        self.slow_bass += (bass - self.slow_bass) * (1. - (-dt / 0.24).exp());
        if self.energy == 0. {
            self.beat = 0.;
        }
        if !playing {
            self.sampled = 0;
            self.version = self.version.wrapping_add(1);
            return;
        }
        if self.sampled == 0 {
            self.sampled = now - 100;
        }
        let steps = ((now - self.sampled) / 100).clamp(0, HISTORY as i64);
        for j in 0..steps {
            self.history[self.head as usize] = if j == steps - 1 {
                self.levels
            } else {
                [0.; GROUPS]
            };
            self.head = (self.head + 1) % HISTORY as i32;
        }
        self.version = self.version.wrapping_add(steps as i32);
        self.sampled = if steps == HISTORY as i64 {
            now
        } else {
            self.sampled + 100 * steps
        };
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_meter(
    state: *mut Meter,
    size: i32,
    now: i64,
    playing: i32,
    input: *const [f32; BANDS],
) -> i32 {
    if state.is_null() || size as usize != size_of::<Meter>() {
        return 0;
    }
    let meter = unsafe { &mut *state };
    if input.is_null() {
        meter.advance(now, playing != 0);
    } else {
        meter.accept(now, unsafe { &*input });
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn history_and_fade_are_time_based() {
        // All fields are floats or integers, and zero is a valid initial value.
        let mut m: Meter = unsafe { std::mem::zeroed() };
        m.reference = -200.;
        let mut db = [-200.; 16];
        db[0] = -100.;
        m.accept(3000, &db);
        m.advance(3000, true);
        assert!(m.beat > 0. && m.energy > 0.8);
        assert_eq!(m.history[0], m.levels);
        assert_eq!(m.history_phase(), 0.);
        m.advance(3050, true);
        assert_eq!(m.history_phase(), 0.5);
        m.advance(3099, true);
        assert_eq!(m.history_phase(), 0.99);
        assert_eq!(m.head, 1);
        m.advance(3300, true);
        assert_eq!(m.head, 4);
        assert_eq!(m.history[1], [0.; 6]);
        m.advance(3541, false);
        assert_eq!((m.beat, m.energy), (0., 0.));
        assert_eq!(m.head, 4);
    }
}
