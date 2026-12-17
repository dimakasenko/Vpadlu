use realfft::{RealFftPlanner, RealToComplex, num_complex::Complex32};
use std::{f32::consts::TAU, slice, sync::Arc};

const N: usize = 4096;
const BANDS: usize = 16;

// One plan per active tap. All buffers are reused on the analysis worker.
// WASAPI never runs the transform or waits on it.
pub struct Analyzer {
    fft: Arc<dyn RealToComplex<f32>>,
    input: Vec<f32>,
    bins: Vec<Complex32>,
    scratch: Vec<Complex32>,
    window: Vec<f32>,
    edges: [usize; BANDS + 1],
}

impl Analyzer {
    pub fn new(rate: usize, hz: &[i32; BANDS + 1]) -> Self {
        let fft = RealFftPlanner::<f32>::new().plan_fft_forward(N);
        let window = (0..N)
            .map(|i| (0.5 - 0.5 * (TAU * i as f32 / (N - 1) as f32).cos()) / N as f32)
            .collect();
        Self {
            input: fft.make_input_vec(),
            bins: fft.make_output_vec(),
            scratch: fft.make_scratch_vec(),
            fft,
            window,
            edges: hz.map(|f| (f.max(0) as usize * N).div_ceil(rate).clamp(1, N / 2 + 1)),
        }
    }

    pub fn analyze(&mut self, channels: &[f32], db: &mut [f32; BANDS]) -> bool {
        db.fill(-200.0);
        for channel in channels.as_chunks::<N>().0 {
            for ((x, sample), w) in self.input.iter_mut().zip(channel).zip(&self.window) {
                *x = sample * w;
            }
            if self
                .fft
                .process_with_scratch(&mut self.input, &mut self.bins, &mut self.scratch)
                .is_err()
            {
                return false;
            }
            for (band, edge) in db.iter_mut().zip(self.edges.windows(2)) {
                let peak = self.bins[edge[0]..edge[1]]
                    .iter()
                    .map(|c| c.norm_sqr())
                    .fold(0.0, f32::max);
                if peak > 0.0 && peak.is_finite() {
                    *band = band.max(10.0 * peak.log10());
                }
            }
        }
        true
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_fft_new(rate: i32, edges: *const [i32; BANDS + 1]) -> *mut Analyzer {
    if rate <= 0 || edges.is_null() {
        return std::ptr::null_mut();
    }
    let edges = unsafe { &*edges };
    if !edges.is_sorted() {
        return std::ptr::null_mut();
    }
    Box::into_raw(Box::new(Analyzer::new(rate as usize, edges)))
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_fft_free(ptr: *mut Analyzer) {
    if !ptr.is_null() {
        drop(unsafe { Box::from_raw(ptr) });
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_fft(
    ptr: *mut Analyzer,
    input: *const f32,
    len: i32,
    output: *mut [f32; BANDS],
) -> i32 {
    if ptr.is_null() || input.is_null() || output.is_null() || ![N, N * 2].contains(&(len as usize))
    {
        return 0;
    }
    let analyzer = unsafe { &mut *ptr };
    let data = unsafe { slice::from_raw_parts(input, len as usize) };
    analyzer.analyze(data, unsafe { &mut *output }) as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn silence_and_right_only_sine() {
        let hz = [
            24, 48, 72, 100, 145, 200, 290, 415, 600, 860, 1250, 1800, 2660, 4000, 6200, 9600,
            16500,
        ];
        let mut analyzer = Analyzer::new(44100, &hz);
        let mut samples = vec![0.0; N * 2];
        let mut db = [0.0; BANDS];
        assert!(analyzer.analyze(&samples, &mut db));
        assert_eq!(db, [-200.; BANDS]);
        for (i, x) in samples[N..].iter_mut().enumerate() {
            *x = (TAU * 440.0 * i as f32 / 44100.).sin();
        }
        assert!(analyzer.analyze(&samples, &mut db));
        assert!(db[7] > -13. && db[7] < -12.);
        assert!(db.iter().all(|x| *x <= db[7]));
    }
}
