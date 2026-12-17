//! Exclusive owner of the COM render client and decoder on a worker thread.
//! Audio is always delivered in stereo, with shared-mode WASAPI doing the
//! device conversion. The clock excludes samples still queued in the device.
use std::{
    path::PathBuf,
    sync::mpsc::{self, Receiver, Sender},
    thread,
    time::Duration,
};
use vpadlu_core::{Stream, Surround, gain};
use windows::{
    Win32::{Media::Audio::*, System::Com::*},
    core::{Error, Result},
};

#[derive(Clone, Copy, Debug)]
pub struct Params {
    pub play: bool,
    pub repeat: bool,
    pub level: f32,
    pub space: f32,
    pub speed: f64,
}
pub enum Control {
    Set(Params),
    Analyze(bool),
    Seek(f64),
    Stop,
}
pub enum Event {
    Ready(f64, u32),
    Time(f64),
    DeviceLost,
    End,
    Failed(String),
}
pub struct Audio {
    tx: Sender<Control>,
    pub rx: Receiver<Event>,
    pub samples: Receiver<Vec<f32>>,
    worker: Option<thread::JoinHandle<()>>,
}
impl Audio {
    pub fn start(file: PathBuf, p: Params) -> Self {
        let (tx, cmd) = mpsc::channel();
        let (out, rx) = mpsc::channel();
        let (pcm, samples) = mpsc::sync_channel(10);
        let worker = thread::spawn(move || {
            let result = unsafe {
                CoInitializeEx(None, COINIT_MULTITHREADED)
                    .ok()
                    .and_then(|_| {
                        let result = run(file, p, &cmd, &out, &pcm);
                        CoUninitialize();
                        result
                    })
            };
            if let Err(e) = result {
                if e.code() == AUDCLNT_E_DEVICE_INVALIDATED
                    || e.code() == AUDCLNT_E_RESOURCES_INVALIDATED
                {
                    thread::sleep(Duration::from_millis(450));
                    let _ = out.send(Event::DeviceLost);
                } else {
                    let _ = out.send(Event::Failed(e.to_string()));
                }
            }
        });
        Self {
            tx,
            rx,
            samples,
            worker: Some(worker),
        }
    }
    pub fn send(&self, c: Control) {
        let _ = self.tx.send(c);
    }
}
impl Drop for Audio {
    fn drop(&mut self) {
        self.send(Control::Stop);
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

fn invalid() -> Error {
    Error::new(
        windows::Win32::Foundation::E_FAIL,
        "Не удалось декодировать аудио",
    )
}

// Overlap-add at the best matching waveform offset. The input cursor moves
// at the selected tempo but individual samples keep their original pitch.
struct Tempo {
    input: Vec<[f32; 2]>,
    output: Vec<[f32; 2]>,
    tail: Vec<[f32; 2]>,
    offset: usize,
    hop: usize,
    end: bool,
    cursor: f64,
    remaining: f64,
    channels: usize,
    scratch: Vec<f32>,
}
impl Tempo {
    fn new(rate: u32, channels: usize, frames: u64) -> Self {
        let hop = rate as usize / 50;
        Self {
            input: Vec::with_capacity(hop * 5),
            output: Vec::with_capacity(hop),
            tail: vec![],
            offset: 0,
            hop,
            end: false,
            cursor: 0.,
            remaining: frames as f64,
            channels,
            scratch: vec![0.; hop * 2 * channels],
        }
    }
    fn decode(&mut self, stream: &mut Stream) -> Result<()> {
        let n = stream.read_samples(&mut self.scratch).ok_or_else(invalid)?;
        self.end = n < self.scratch.len();
        self.input.extend(
            self.scratch[..n]
                .chunks_exact(self.channels)
                .map(|p| [p[0], p[self.channels - 1]]),
        );
        Ok(())
    }
    fn block(&mut self, stream: &mut Stream, speed: f64) -> Result<()> {
        self.output.clear();
        self.offset = 0;
        if self.remaining <= 0. {
            return Ok(());
        }
        let hop = self.hop;
        let target = self.cursor.round() as usize;
        let count = hop.min((self.remaining / speed).ceil() as usize);
        let radius = if speed == 1. { 0 } else { hop / 3 };
        while self.input.len() < target + 2 * hop + radius && !self.end {
            self.decode(stream)?;
        }
        if target >= self.input.len() {
            return Ok(());
        }
        let mut start = target;
        if !self.tail.is_empty() && target + hop + radius <= self.input.len() {
            let mut best = f32::MIN;
            for k in (target.saturating_sub(radius)..=target + radius).step_by(2) {
                let (mut corr, mut energy) = (0., 1e-10);
                for i in (0..hop).step_by(8) {
                    let a = self.tail[i];
                    let b = self.input[k + i];
                    corr += a[0] * b[0] + a[1] * b[1];
                    energy += b[0] * b[0] + b[1] * b[1];
                }
                let score = corr / energy.sqrt();
                if score > best {
                    best = score;
                    start = k;
                }
            }
        }
        let count = count.min(self.input.len() - start);
        for i in 0..count {
            let mut pair = self.input[start + i];
            if let Some(old) = self.tail.get(i) {
                let t = i as f32 / hop as f32;
                for c in 0..2 {
                    pair[c] = old[c] + (pair[c] - old[c]) * t;
                }
            }
            self.output.push(pair);
        }
        self.tail.clear();
        if speed != 1. && start + hop <= self.input.len() {
            self.tail.extend_from_slice(
                &self.input[start + hop..(start + 2 * hop).min(self.input.len())],
            );
            self.tail.resize(hop, [0.; 2]);
        }
        self.remaining -= count as f64 * speed;
        self.cursor += count as f64 * speed;
        let remove = (self.cursor as usize)
            .saturating_sub(radius)
            .min(self.input.len());
        self.input.drain(..remove);
        self.cursor -= remove as f64;
        Ok(())
    }
    fn read(&mut self, stream: &mut Stream, speed: f64, out: &mut [f32]) -> Result<usize> {
        let mut n = 0;
        while n < out.len() / 2 {
            if self.offset == self.output.len() {
                self.block(stream, speed)?;
                if self.output.is_empty() {
                    break;
                }
            }
            let take = (self.output.len() - self.offset).min(out.len() / 2 - n);
            out[2 * n..2 * (n + take)]
                .copy_from_slice(self.output[self.offset..self.offset + take].as_flattened());
            self.offset += take;
            n += take;
        }
        Ok(n)
    }
}

fn run(
    file: PathBuf,
    mut p: Params,
    cmd: &Receiver<Control>,
    events: &Sender<Event>,
    samples: &mpsc::SyncSender<Vec<f32>>,
) -> Result<()> {
    let mut stream = Stream::open(&file).ok_or_else(invalid)?;
    let (rate, channels, frames) = stream.format();
    let mut dsp = Surround::new(rate as f32);
    let mut source = Tempo::new(rate, channels, frames);
    let mut limiter = 1.;
    let release = 1. - (-1. / (0.075 * rate as f32)).exp();
    let format = WAVEFORMATEX {
        wFormatTag: 3,
        nChannels: 2,
        nSamplesPerSec: rate,
        nAvgBytesPerSec: rate * 8,
        nBlockAlign: 8,
        wBitsPerSample: 32,
        cbSize: 0,
    };
    // All COM objects die on this worker before CoUninitialize.
    let (client, render, capacity) = unsafe {
        let devices: IMMDeviceEnumerator = CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)?;
        let device = devices.GetDefaultAudioEndpoint(eRender, eMultimedia)?;
        let client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
        client.Initialize(
            AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
            800_000,
            0,
            &format,
            None,
        )?;
        let render: IAudioRenderClient = client.GetService()?;
        let capacity = client.GetBufferSize()?;
        (client, render, capacity)
    };
    let _ = events.send(Event::Ready(frames as f64 / rate as f64, rate));
    let mut buf = vec![0.; capacity as usize * 2];
    let mut clock = 0f64;
    let mut running = false;
    let mut analyze = false;
    let mut last_clock = std::time::Instant::now();
    let mut eof = false;
    loop {
        let mut seek = None;
        let first = if p.play {
            cmd.recv_timeout(Duration::from_millis(9))
        } else {
            cmd.recv_timeout(Duration::from_secs(60))
        };
        if matches!(first, Err(mpsc::RecvTimeoutError::Disconnected)) {
            break;
        }
        for c in first.into_iter().chain(cmd.try_iter()) {
            match c {
                Control::Stop => {
                    if running {
                        unsafe { client.Stop()? }
                    }
                    return Ok(());
                }
                Control::Set(value) => {
                    p = value;
                }
                Control::Analyze(enabled) => analyze = enabled,
                Control::Seek(t) => seek = Some(t),
            }
        }
        if running && (!p.play || seek.is_some()) {
            unsafe { client.Stop()? }
            running = false;
        }
        if let Some(t) = seek {
            unsafe {
                client.Reset()?;
            }
            let pos = ((t * rate as f64) as u64).min(frames - 1);
            if !stream.seek_frame(pos) {
                return Err(invalid());
            }
            source = Tempo::new(rate, channels, frames - pos);
            clock = pos as f64;
            limiter = 1.;
            dsp.reset();
            eof = false;
            let _ = events.send(Event::Time(clock / rate as f64));
        }
        if !p.play {
            continue;
        }
        let queued = unsafe { client.GetCurrentPadding()? };
        if last_clock.elapsed() >= Duration::from_millis(27) || eof {
            let _ = events.send(Event::Time(
                (clock - queued as f64 * p.speed).max(0.) / rate as f64,
            ));
            last_clock = std::time::Instant::now();
        }
        if eof {
            if queued == 0 {
                let _ = events.send(Event::End);
                break;
            }
            continue;
        }
        let available = capacity.saturating_sub(queued) as usize;
        if available == 0 {
            continue;
        }
        let mut written = 0;
        while written < available {
            let n = source.read(&mut stream, p.speed, &mut buf[written * 2..available * 2])?;
            clock += n as f64 * p.speed;
            written += n;
            if written == available {
                break;
            }
            if !p.repeat || !stream.seek_frame(0) || n == 0 && clock == 0. {
                eof = true;
                break;
            }
            clock = 0.;
            source = Tempo::new(rate, channels, frames);
        }
        if written == 0 {
            continue;
        }
        let pcm = &mut buf[..written * 2];
        let protect = dsp.process(pcm, p.space);
        if analyze {
            let _ = samples.try_send(pcm.chunks_exact(2).map(|p| (p[0] + p[1]) * 0.5).collect());
        }
        limiter = gain(pcm, 2, p.level, limiter, release, protect);
        // GetBuffer grants exactly 'written' stereo frames. Nothing fallible
        // or allocating is done until those frames have been released.
        unsafe {
            let data = render.GetBuffer(written as u32)?;
            std::ptr::copy_nonoverlapping(pcm.as_ptr(), data.cast::<f32>(), pcm.len());
            render.ReleaseBuffer(written as u32, 0)?;
            if !running {
                client.Start()?;
                running = true;
            }
        }
    }
    if running {
        unsafe { client.Stop()? }
    }
    Ok(())
}
