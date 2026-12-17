use std::{
    ffi::OsString,
    fs::File,
    io::ErrorKind,
    os::windows::ffi::OsStringExt,
    panic::{AssertUnwindSafe, catch_unwind},
    path::Path,
    ptr, slice,
};
use symphonia::{
    core::{
        audio::SampleBuffer,
        codecs::{CODEC_TYPE_MP3, Decoder},
        errors::Error,
        formats::{FormatOptions, FormatReader, SeekMode, SeekTo},
        io::MediaSourceStream,
        probe::Hint,
    },
    default::{get_codecs, get_probe},
};

// Each stream is owned by a SafeHandle. The host serializes seek, read and
// close. Keep only the unread tail of the current decoded packet.
pub struct Stream {
    format: Box<dyn FormatReader>,
    decoder: Box<dyn Decoder>,
    track: u32,
    rate: u32,
    channels: usize,
    frames: u64,
    mp3: bool,
    pcm: SampleBuffer<f32>,
    offset: usize,
    skip: usize,
}

impl Stream {
    pub fn format(&self) -> (u32, usize, u64) {
        (self.rate, self.channels, self.frames)
    }

    pub fn open(path: &Path) -> Option<Self> {
        let file = File::open(path).ok()?;
        let source = MediaSourceStream::new(Box::new(file), Default::default());
        let opts = FormatOptions {
            enable_gapless: true,
            ..Default::default()
        };
        let format = get_probe()
            .format(&Hint::new(), source, &opts, &Default::default())
            .ok()?
            .format;
        let track = format.default_track()?;
        let params = &track.codec_params;
        let rate = params.sample_rate?;
        let channels = params.channels?.count();
        let frames = params.n_frames?;
        if !(8000..=384000).contains(&rate)
            || !(1..=2).contains(&channels)
            || frames == 0
            || frames > i64::MAX as u64 / (channels as u64 * 4)
        {
            return None;
        }
        let decoder = get_codecs().make(params, &Default::default()).ok()?;
        let spec = symphonia::core::audio::SignalSpec::new(rate, params.channels?);
        let mut stream = Self {
            track: track.id,
            rate,
            channels,
            frames,
            mp3: params.codec == CODEC_TYPE_MP3,
            decoder,
            format,
            pcm: SampleBuffer::new(1152, spec),
            offset: 0,
            skip: 0,
        };
        if !stream.packet().ok()? {
            return None;
        }
        Some(stream)
    }

    fn packet(&mut self) -> Result<bool, ()> {
        let mut errors = 0;
        loop {
            let packet = match self.format.next_packet() {
                Ok(p) => p,
                Err(Error::IoError(e)) if e.kind() == ErrorKind::UnexpectedEof => return Ok(false),
                Err(_) => return Err(()),
            };
            if packet.track_id() != self.track {
                continue;
            }
            let audio = match self.decoder.decode(&packet) {
                Ok(audio) => audio,
                Err(Error::DecodeError(_)) if errors < 8 => {
                    errors += 1;
                    self.skip = self
                        .skip
                        .saturating_sub(packet.dur() as usize * self.channels);
                    continue;
                }
                Err(_) => return Err(()),
            };
            let spec = *audio.spec();
            if spec.rate != self.rate || spec.channels.count() != self.channels {
                return Err(());
            }
            let n = audio.frames() * self.channels;
            if self.skip >= n {
                self.skip -= n;
                continue;
            }
            if self.pcm.capacity() < n {
                self.pcm = SampleBuffer::new(audio.capacity() as u64, spec);
            }
            self.pcm.copy_interleaved_ref(audio);
            self.offset = std::mem::take(&mut self.skip);
            return Ok(true);
        }
    }

    pub fn read_samples(&mut self, dst: &mut [f32]) -> Option<usize> {
        self.read(dst).ok()
    }

    pub fn seek_frame(&mut self, frame: u64) -> bool {
        frame < self.frames && self.seek(frame).is_ok()
    }

    fn read(&mut self, dst: &mut [f32]) -> Result<usize, ()> {
        let mut written = 0;
        while written < dst.len() {
            if self.offset == self.pcm.len() && !self.packet()? {
                break;
            }
            let n = (self.pcm.len() - self.offset).min(dst.len() - written);
            dst[written..written + n]
                .copy_from_slice(&self.pcm.samples()[self.offset..self.offset + n]);
            self.offset += n;
            written += n;
        }
        Ok(written)
    }

    fn seek(&mut self, frame: u64) -> Result<(), ()> {
        // Low-bitrate MP3 needs more than four frames to refill the bit reservoir
        // after seeking. Decode from 16 frames back to restore the filter
        // history, then discard the preroll down to the requested PCM frame.
        let ts = if self.mp3 {
            frame.saturating_sub(16 * 1152)
        } else {
            frame
        };
        let reached = self
            .format
            .seek(
                SeekMode::Accurate,
                SeekTo::TimeStamp {
                    ts,
                    track_id: self.track,
                },
            )
            .map_err(|_| ())?;
        self.decoder.reset();
        self.pcm.clear();
        self.offset = 0;
        self.skip = usize::try_from(frame.checked_sub(reached.actual_ts).ok_or(())?)
            .map_err(|_| ())?
            .checked_mul(self.channels)
            .ok_or(())?;
        Ok(())
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_open(
    path: *const u16,
    len: i32,
    rate: *mut i32,
    channels: *mut i32,
    samples: *mut i64,
) -> *mut Stream {
    if path.is_null() || len <= 0 || rate.is_null() || channels.is_null() || samples.is_null() {
        return ptr::null_mut();
    }
    let name = OsString::from_wide(unsafe { slice::from_raw_parts(path, len as usize) });
    let Ok(Some(stream)) = catch_unwind(|| Stream::open(Path::new(&name))) else {
        return ptr::null_mut();
    };
    unsafe {
        *rate = stream.rate as i32;
        *channels = stream.channels as i32;
        *samples = (stream.frames * stream.channels as u64) as i64;
    }
    Box::into_raw(Box::new(stream))
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_read(stream: *mut Stream, data: *mut f32, capacity: i32) -> i32 {
    if stream.is_null() || data.is_null() || capacity <= 0 {
        return -1;
    }
    let reader = unsafe { &mut *stream };
    let samples = unsafe { slice::from_raw_parts_mut(data, capacity as usize) };
    match catch_unwind(AssertUnwindSafe(|| reader.read(samples))) {
        Ok(Ok(written)) => written as i32,
        _ => -1,
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_seek(stream: *mut Stream, frame: i64) -> i32 {
    if stream.is_null() || frame < 0 {
        return 0;
    }
    let reader = unsafe { &mut *stream };
    matches!(
        catch_unwind(AssertUnwindSafe(|| reader.seek(frame as u64))),
        Ok(Ok(()))
    ) as i32
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_close(stream: *mut Stream) {
    if !stream.is_null() {
        drop(unsafe { Box::from_raw(stream) });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn mp3_seek_and_rewind() {
        verify_seek(Path::new("../tests/Fixtures/tone.mp3"));
        if let Some(path) = std::env::var_os("VPADLU_TEST_MP3") {
            verify_seek(Path::new(&path));
        }
    }

    fn verify_seek(path: &Path) {
        let mut stream = Stream::open(path).unwrap();
        let frames = stream.frames.min(30 * u64::from(stream.rate));
        let mut original = vec![0.; (frames as usize + 4096) * stream.channels];
        let n = stream.read(&mut original).unwrap();
        assert!(n > 12000 && original.iter().any(|x| x.abs() > 0.0001));
        assert_eq!(stream.read(&mut original[..11]), Ok(0));
        let mut chunk = [0.; 509];
        stream.seek(0).unwrap();
        assert_eq!(stream.read(&mut chunk), Ok(chunk.len()));
        assert_eq!(original[..chunk.len()], chunk);
        let frame = n / 2 / stream.channels;
        stream.seek(frame as u64).unwrap();
        assert_eq!(stream.read(&mut chunk), Ok(chunk.len()));
        let start = frame * stream.channels;
        assert!(
            original[start..]
                .iter()
                .zip(chunk)
                .all(|(a, b)| (a - b).abs() < 0.0001)
        );
    }
}
