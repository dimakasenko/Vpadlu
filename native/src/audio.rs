use std::slice;

// Apply one gain per frame so a peak on one channel does not pan the sound.
// The returned envelope is passed back on the next WASAPI buffer.
pub fn gain(
    samples: &mut [f32],
    channels: usize,
    level: f32,
    mut envelope: f32,
    release: f32,
    protect: bool,
) -> f32 {
    assert!(channels > 0);
    if level <= 1.0 && !protect {
        if level == 0.0 {
            samples.fill(0.0);
        } else if level != 1.0 {
            for x in samples {
                *x *= level;
            }
        }
        return 1.0;
    }
    const KNEE: f32 = 0.86;
    const ROOM: f32 = 0.98 - KNEE;
    for frame in samples.chunks_mut(channels) {
        let peak = frame.iter().map(|x| x.abs()).fold(0.0, f32::max) * level;
        let allowed = if peak > KNEE {
            let above = peak - KNEE;
            (KNEE + ROOM * (above / (above + ROOM))) / peak
        } else {
            1.0
        };
        envelope = allowed.min(envelope + (1.0 - envelope) * release);
        let factor = envelope * level;
        for x in frame {
            *x *= factor;
        }
    }
    envelope
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_gain(
    data: *mut f32,
    len: i32,
    channels: i32,
    level: f32,
    envelope: f32,
    release: f32,
    protect: i32,
) -> f32 {
    if data.is_null() || len <= 0 || channels <= 0 {
        return envelope;
    }
    let samples = unsafe { slice::from_raw_parts_mut(data, len as usize) };
    gain(
        samples,
        channels as usize,
        level,
        envelope,
        release,
        protect != 0,
    )
}

// Cached clips have at most 2 MiB of decoded PCM. Streamed files use the
// host decoder and pass through the same gain stage.
fn render(clip: &[f32], dst: &mut [f32], pos: &mut usize, repeat: bool) -> usize {
    let mut filled = 0;
    while filled < dst.len() {
        if *pos == clip.len() {
            if !repeat {
                break;
            }
            *pos = 0;
        }
        let count = (clip.len() - *pos).min(dst.len() - filled);
        dst[filled..filled + count].copy_from_slice(&clip[*pos..*pos + count]);
        filled += count;
        *pos += count;
    }
    filled
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_clip(
    src: *const f32,
    len: i32,
    dst: *mut f32,
    capacity: i32,
    index: *mut i32,
    repeat: i32,
) -> i32 {
    if src.is_null() || dst.is_null() || index.is_null() || len <= 0 || capacity <= 0 {
        return 0;
    }
    let mut pos = unsafe { *index } as usize;
    if pos > len as usize {
        return 0;
    }
    let clip = unsafe { slice::from_raw_parts(src, len as usize) };
    let output = unsafe { slice::from_raw_parts_mut(dst, capacity as usize) };
    let written = render(clip, output, &mut pos, repeat != 0);
    unsafe {
        *index = pos as i32;
    }
    written as i32
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_power(data: *const f32, len: i32, peak: *mut f32, power: *mut f64) {
    if data.is_null() || peak.is_null() || power.is_null() || len <= 0 {
        return;
    }
    let samples = unsafe { slice::from_raw_parts(data, len as usize) };
    let (mut max, mut sum) = unsafe { (*peak, *power) };
    for &x in samples {
        max = max.max(x.abs());
        sum += (x * x) as f64;
    }
    unsafe {
        *peak = max;
        *power = sum;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn limiter_keeps_stereo_balance_across_buffers() {
        let mut data = [0.2, -0.1, 0.95, -0.475, 0.1, 0.2];
        let mut split = data;
        gain(&mut data, 2, 3.0, 1.0, 0.001, false);
        let e = gain(&mut split[..4], 2, 3.0, 1.0, 0.001, false);
        gain(&mut split[4..], 2, 3.0, e, 0.001, false);
        assert_eq!(split, data);
        assert_eq!(data[0], 0.6);
        assert!((0.9..0.98).contains(&data[2]));
        assert_eq!(data[3], -data[2] * 0.5);
        assert_eq!(gain(&mut data, 2, 1.0, e, 0.001, false), 1.0);
        assert_eq!(split, data);
    }
    #[test]
    fn many_wraps_and_exact_end() {
        let mut pos = 1;
        let mut buf = [0.0; 7];
        assert_eq!(render(&[1., 2.], &mut buf, &mut pos, true), 7);
        assert_eq!(buf, [2., 1., 2., 1., 2., 1., 2.]);
        assert_eq!(pos, 2);
        assert_eq!(render(&[1., 2.], &mut buf, &mut pos, false), 0);
    }
}
