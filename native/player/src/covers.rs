//! Visible SoundCloud artwork and short lookahead. Resize on workers with WIC.
//! The D2D copy belongs to this target, so device loss cannot leave stale bitmaps.
mod cache;
use crate::{net, paint::Rect};
use std::{
    collections::VecDeque,
    sync::mpsc::{Receiver, TryRecvError},
};
use std::{
    path::{Path, PathBuf},
    time::Instant,
};
use url::Url;
use windows::{
    Win32::{
        Graphics::{
            Direct2D::{Common::*, *},
            Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM,
            Imaging::*,
        },
        System::Com::*,
    },
    core::*,
};
const SIDE: u32 = 128;
const MAX_PENDING: usize = 2;

pub fn validate(s: &str) -> Option<Url> {
    if s.len() > 2048 {
        return None;
    }
    let u = Url::parse(s).ok()?;
    (u.scheme() == "https"
        && u.port().is_none()
        && u.username().is_empty()
        && u.password().is_none()
        && u.host_str()?.ends_with(".sndcdn.com"))
    .then_some(u)
}
fn decode(bytes: &[u8]) -> Result<Vec<u8>> {
    unsafe {
        let factory: IWICImagingFactory =
            CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)?;
        let stream = factory.CreateStream()?;
        stream.InitializeFromMemory(bytes)?;
        let decoder = factory.CreateDecoderFromStream(
            &stream,
            std::ptr::null(),
            WICDecodeMetadataCacheOnDemand,
        )?;
        let frame = decoder.GetFrame(0)?;
        let (mut width, mut height) = (0, 0);
        frame.GetSize(&mut width, &mut height)?;
        if width == 0 || height == 0 || width > 4096 || height > 4096 {
            return Err(Error::from_hresult(HRESULT(-1)));
        }
        let n = width.min(height);
        let clip = factory.CreateBitmapClipper()?;
        clip.Initialize(
            &frame,
            &WICRect {
                X: ((width - n) / 2) as i32,
                Y: ((height - n) / 2) as i32,
                Width: n as i32,
                Height: n as i32,
            },
        )?;
        let scaler = factory.CreateBitmapScaler()?;
        scaler.Initialize(&clip, SIDE, SIDE, WICBitmapInterpolationModeFant)?;
        let converted = WICConvertBitmapSource(&GUID_WICPixelFormat32bppPBGRA, &scaler)?;
        let mut pixels = vec![0; (SIDE * SIDE * 4) as usize];
        converted.CopyPixels(std::ptr::null(), SIDE * 4, &mut pixels)?;
        Ok(pixels)
    }
}
// A cache miss with no artwork can come from an older likes snapshot.
// Resolve only public SoundCloud permalinks. Never send local paths or query strings.
fn permalink(link: &str) -> bool {
    let Some(path) = link.strip_prefix("https://soundcloud.com/") else {
        return false;
    };
    let parts: Vec<_> = path.split('/').collect();
    link.len() <= 2048
        && matches!(parts.as_slice(), [_, _] | [_, "sets", _])
        && parts
            .iter()
            .all(|s| !s.is_empty() && *s != "." && *s != "..")
        && !path.contains(['?', '#', '\\'])
}

fn resolve(link: &str) -> Option<Url> {
    if !permalink(link) {
        return None;
    }
    let data = net::download(
        "soundcloud.com",
        &format!("/oembed?format=json&url={}", crate::web::encode(link)),
    )?;
    let item: serde_json::Value = serde_json::from_slice(&data).ok()?;
    validate(item["thumbnail_url"].as_str()?)
}

fn load(path: &Path, key: &str, link: &str, artwork: &str) -> Option<Vec<u8>> {
    if let Some(pixels) = cache::read(path, key) {
        return Some(pixels);
    }
    let direct = validate(artwork);
    let mut url = direct.clone().or_else(|| resolve(link))?;
    let mut pixels = download(&url);
    if pixels.is_none()
        && direct.is_some()
        && let Some(other) = resolve(link)
        && other != url
    {
        url = other;
        pixels = download(&url);
    }
    let pixels = pixels?;
    let _ = cache::write(path, key, url.as_str(), &pixels);
    Some(pixels)
}

fn download(u: &Url) -> Option<Vec<u8>> {
    // SoundCloud also serves a small variant for its 500px oEmbed artwork.
    if u.path().ends_with("-t500x500.jpg") {
        let mut small = u.clone();
        small.set_path(&u.path().replace("-t500x500.jpg", "-large.jpg"));
        if let Some(pixels) = decode_url(&small) {
            return Some(pixels);
        }
    }
    decode_url(u)
}
fn decode_url(u: &Url) -> Option<Vec<u8>> {
    let bytes = net::download(
        u.host_str()?,
        &u[url::Position::BeforePath..url::Position::AfterQuery],
    )?;
    unsafe {
        CoInitializeEx(None, COINIT_MULTITHREADED).ok().ok()?;
        let result = decode(&bytes);
        CoUninitialize();
        result.ok()
    }
}
#[derive(Default)]
pub struct Covers {
    path: Option<PathBuf>,
    items: VecDeque<(String, Option<ID2D1Bitmap>, Instant)>,
    pending: Vec<(String, Receiver<Option<Vec<u8>>>)>,
}
impl Covers {
    pub fn enable(&mut self, root: &Path) {
        self.path = Some(root.join("Cloud/thumbnails.sqlite3"));
    }
    pub fn reset_target(&mut self) {
        // Keep the worker slots occupied across a graphics device reset.
        self.items.clear();
    }
    pub fn trim(&mut self, limit: usize) {
        self.items.truncate(limit)
    }
    pub fn pending_count(&self) -> usize {
        self.pending.len()
    }
    pub fn count(&self) -> usize {
        self.items.iter().filter(|v| v.1.is_some()).count()
    }
    pub fn poll(&mut self, rt: &ID2D1RenderTarget) -> bool {
        let previous = self.pending.len();
        if previous == 0 {
            return false;
        }
        self.pending.retain(|(key, job)| {
            let pixels = match job.try_recv() {
                Ok(v) => v,
                Err(TryRecvError::Empty) => return true,
                Err(_) => None,
            };
            let bitmap = pixels.and_then(|data| unsafe {
                rt.CreateBitmap(
                    D2D_SIZE_U {
                        width: SIDE,
                        height: SIDE,
                    },
                    Some(data.as_ptr().cast()),
                    SIDE * 4,
                    &D2D1_BITMAP_PROPERTIES {
                        pixelFormat: D2D1_PIXEL_FORMAT {
                            format: DXGI_FORMAT_B8G8R8A8_UNORM,
                            alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                        },
                        dpiX: 96.,
                        dpiY: 96.,
                    },
                )
                .ok()
            });
            self.items.push_front((key.clone(), bitmap, Instant::now()));
            false
        });
        self.trim(64);
        self.pending.len() != previous
    }
    pub fn show(
        &mut self,
        rt: &ID2D1RenderTarget,
        artwork: &str,
        link: &str,
        r: Option<Rect>,
    ) -> bool {
        let Some(path) = &self.path else {
            return false;
        };
        // The widget often reports its artwork a moment after playback
        // starts. Use the same slot and disk entry before and after that.
        let key = if link.is_empty() { artwork } else { link };
        if key.is_empty() {
            return false;
        }
        if let Some(i) = self.items.iter().position(|v| v.0 == key) {
            let item = self.items.remove(i).unwrap();
            if item.1.is_some() || item.2.elapsed().as_secs() < 90 {
                let found = item.1.is_some();
                if let (Some(bitmap), Some(r)) = (item.1.as_ref(), r) {
                    unsafe {
                        rt.DrawBitmap(
                            bitmap,
                            Some(&r.area()),
                            1.,
                            D2D1_BITMAP_INTERPOLATION_MODE_LINEAR,
                            None,
                        )
                    }
                }
                self.items.push_front(item);
                return found;
            }
        }
        if self.pending.len() < MAX_PENDING
            && !self.pending.iter().any(|(s, _)| s == key)
            && (validate(artwork).is_some() || permalink(link))
        {
            let key = key.to_owned();
            let link = link.to_owned();
            let path = path.clone();
            let artwork = artwork.to_owned();
            self.pending.push((
                key.clone(),
                net::job(move || load(&path, &key, &link, &artwork)),
            ));
        }
        false
    }
}
