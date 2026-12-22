//! Visible SoundCloud artwork and short lookahead. Resize on workers with WIC.
//! The D2D copy belongs to this target, so device loss cannot leave stale bitmaps.
use crate::{net, paint::Rect};
use std::{
    collections::VecDeque,
    path::Path,
    sync::mpsc::{Receiver, TryRecvError},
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
const SIDE: u32 = 176;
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
fn decode(bytes: &[u8], target: Option<u32>) -> Result<Decoded> {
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
        let side = target.unwrap_or(n.min(1080));
        let scaler = factory.CreateBitmapScaler()?;
        scaler.Initialize(&clip, side, side, WICBitmapInterpolationModeFant)?;
        let converted = WICConvertBitmapSource(&GUID_WICPixelFormat32bppPBGRA, &scaler)?;
        let mut pixels = vec![0; (side * side * 4) as usize];
        converted.CopyPixels(std::ptr::null(), side * 4, &mut pixels)?;
        Ok((side, pixels))
    }
}
// Older likes snapshots may lack artwork URLs.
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

// Only consult oEmbed if the current artwork URL is missing or fails.
fn sources<'a>(link: &'a str, artwork: &str) -> impl Iterator<Item = Url> + 'a {
    validate(artwork)
        .into_iter()
        .chain(std::iter::once_with(move || resolve(link)).flatten())
}

fn load(link: &str, artwork: &str) -> Option<Vec<u8>> {
    let mut tried = Vec::new();
    let mut fallback = Vec::new();
    for url in sources(link, artwork) {
        let best = variant(&url, "t200x200").unwrap_or_else(|| url.clone());
        if best != url {
            fallback.push(url);
        }
        if tried.contains(&best) {
            continue;
        }
        if let Some(pixels) = decode_url(&best) {
            return Some(pixels);
        }
        tried.push(best);
    }
    // Some artwork has no 200px rendition.
    for url in fallback {
        if tried.contains(&url) {
            continue;
        }
        if let Some(pixels) = decode_url(&url) {
            return Some(pixels);
        }
        tried.push(url);
    }
    None
}

fn decode_url(u: &Url) -> Option<Vec<u8>> {
    let bytes = net::download(
        u.host_str()?,
        &u[url::Position::BeforePath..url::Position::AfterQuery],
    )?;
    unsafe {
        CoInitializeEx(None, COINIT_MULTITHREADED).ok().ok()?;
        let result = decode(&bytes, Some(SIDE)).map(|(_, pixels)| pixels);
        CoUninitialize();
        result.ok()
    }
}
// A large cover is only requested for the open viewer. Never overwrite the
// small bitmap or return a large pixel buffer to the thumbnail LRU.
struct Large {
    key: String,
    thumb: ID2D1Bitmap,
    ready: Option<Instant>,
    bitmap: Option<ID2D1Bitmap>,
    attempted: bool,
}
type Decoded = (u32, Vec<u8>);

fn variant(url: &Url, size: &str) -> Option<Url> {
    let (stem, ext) = url.path().rsplit_once('.')?;
    let (path, old) = stem.rsplit_once('-')?;
    // The catalog often gives us t50x50. Match the size suffix only,
    // leaving artwork IDs, query strings and image formats untouched.
    let dimensions = old
        .strip_prefix('t')
        .and_then(|s| s.split_once('x'))
        .is_some_and(|(w, h)| w == h && w.parse::<u32>().is_ok_and(|n| n > 0));
    if !dimensions
        && !matches!(
            old,
            "large" | "small" | "badge" | "crop" | "tiny" | "original"
        )
    {
        return None;
    }
    let mut dst = url.clone();
    dst.set_path(&format!("{path}-{size}.{ext}"));
    Some(dst)
}

fn preview_urls(url: &Url) -> Vec<Url> {
    if let Some(full) = variant(url, "t1080x1080") {
        let mut urls = vec![full];
        urls.extend(variant(url, "t500x500"));
        urls
    } else {
        vec![url.clone()]
    }
}

fn load_large(link: &str, artwork: &str) -> Option<Decoded> {
    unsafe {
        CoInitializeEx(None, COINIT_MULTITHREADED).ok().ok()?;
    }
    let result = (|| {
        let mut tried = Vec::new();
        for url in sources(link, artwork) {
            for u in preview_urls(&url) {
                if tried.contains(&u) {
                    continue;
                }
                tried.push(u.clone());
                let Some(bytes) = net::download(
                    u.host_str()?,
                    &u[url::Position::BeforePath..url::Position::AfterQuery],
                ) else {
                    continue;
                };
                if let Ok(image) = decode(&bytes, None)
                    && image.0 >= 500
                {
                    return Some(image);
                }
            }
        }
        None
    })();
    unsafe {
        CoUninitialize();
    }
    result
}

// Direct2D's linear filter only uses four texels. Halve the image once on
// the worker so the 44px list artwork samples the whole 176px source.
fn half_size(pixels: &[u8], side: usize) -> Vec<u8> {
    let mut out = Vec::with_capacity(side * side);
    let stride = side * 4;
    for rows in pixels.chunks_exact(stride * 2) {
        for x in (0..stride).step_by(8) {
            for i in x..x + 4 {
                let sum = rows[i] as u16
                    + rows[i + 4] as u16
                    + rows[stride + i] as u16
                    + rows[stride + i + 4] as u16;
                out.push(((sum + 2) / 4) as u8);
            }
        }
    }
    out
}

struct ThumbPixels {
    full: Vec<u8>,
    half: Vec<u8>,
}
impl ThumbPixels {
    fn new(full: Vec<u8>) -> Self {
        let half = half_size(&full, SIDE as usize);
        Self { full, half }
    }
}
struct Thumbnail {
    full: ID2D1Bitmap,
    half: Option<ID2D1Bitmap>,
}
impl Thumbnail {
    fn select(&self, rt: &ID2D1RenderTarget, r: Rect) -> &ID2D1Bitmap {
        if let Some(small) = &self.half {
            let mut transform = windows_numerics::Matrix3x2::default();
            unsafe {
                rt.GetTransform(&mut transform);
            }
            let size = unsafe { small.GetPixelSize() }.width as f32;
            if (r.2 * transform.M11).max(r.3 * transform.M22) <= size {
                return small;
            }
        }
        &self.full
    }
}

fn bitmap(rt: &ID2D1RenderTarget, side: u32, data: &[u8]) -> Option<ID2D1Bitmap> {
    if data.len() != (side * side * 4) as usize {
        return None;
    }
    unsafe {
        rt.CreateBitmap(
            D2D_SIZE_U {
                width: side,
                height: side,
            },
            Some(data.as_ptr().cast()),
            side * 4,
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
    }
}
#[derive(Default)]
pub struct Covers {
    large: Option<Large>,
    large_job: Option<(String, Receiver<Option<Decoded>>)>,
    enabled: bool,
    items: VecDeque<(String, Option<Thumbnail>, Instant)>,
    pending: Vec<(String, Receiver<Option<ThumbPixels>>)>,
}
impl Covers {
    pub fn enable(&mut self, root: &Path) {
        // Retire only the image database used by older builds. A running old
        // instance can still hold it open, so retry on the next launch.
        let _ = std::fs::remove_file(root.join("Cloud/thumbnails.sqlite3"));
        self.enabled = true;
    }
    pub fn reset_target(&mut self) {
        // Keep the worker slots occupied across a graphics device reset.
        self.items.clear();
        self.release_preview();
    }
    pub fn trim(&mut self, limit: usize) {
        self.items.truncate(limit)
    }
    pub fn pending_count(&self) -> usize {
        self.pending.len() + usize::from(self.large_job.is_some())
    }
    pub fn count(&self) -> usize {
        self.items.iter().filter(|v| v.1.is_some()).count()
    }
    pub fn release_preview(&mut self) {
        self.large = None;
    }
    pub fn blending(&self) -> bool {
        self.large.as_ref().is_some_and(|v| {
            v.bitmap.is_some() && v.ready.is_some_and(|t| t.elapsed().as_millis() < 180)
        })
    }
    pub fn preview_side(&self) -> u32 {
        self.large
            .as_ref()
            .and_then(|v| v.bitmap.as_ref())
            .map_or(0, |b| unsafe { b.GetPixelSize().width })
    }
    // Reserve a worker before the list starts its next thumbnail batch.
    pub fn prepare_preview(&mut self, key: &str, artwork: &str) {
        if self.large.as_ref().is_none_or(|v| v.key != key) {
            self.large = self
                .items
                .iter()
                .find(|i| i.0 == key)
                .and_then(|v| v.1.as_ref().map(|t| t.full.clone()))
                .map(|thumb| Large {
                    key: key.into(),
                    thumb,
                    ready: None,
                    bitmap: None,
                    attempted: false,
                });
        }
        if self.pending_count() >= MAX_PENDING || self.large_job.is_some() {
            return;
        }
        if let Some(large) = &mut self.large
            && !large.attempted
        {
            let link = key.to_owned();
            let art = artwork.to_owned();
            large.attempted = true;
            self.large_job = Some((key.into(), net::job(move || load_large(&link, &art))));
        }
    }
    pub fn draw_preview(&self, rt: &ID2D1RenderTarget, r: Rect) {
        if let Some(large) = &self.large {
            let blend = large
                .ready
                .filter(|_| large.bitmap.is_some())
                .map_or(0., |at| (at.elapsed().as_secs_f32() / 0.15).min(1.));
            let draw = |image: &ID2D1Bitmap, opacity| unsafe {
                rt.DrawBitmap(
                    image,
                    Some(&r.area()),
                    opacity,
                    D2D1_BITMAP_INTERPOLATION_MODE_LINEAR,
                    None,
                )
            };
            if blend < 1. {
                draw(&large.thumb, 1.);
            }
            if let Some(full) = &large.bitmap {
                draw(full, blend);
            }
        }
    }
    pub fn poll(&mut self, rt: &ID2D1RenderTarget) -> bool {
        let previous = self.pending_count();
        if let Some((key, job)) = &self.large_job
            && let result @ (Ok(_) | Err(TryRecvError::Disconnected)) = job.try_recv()
        {
            if let Some(large) = &mut self.large
                && large.key == *key
            {
                large.attempted = true;
                large.ready = Some(Instant::now());
                large.bitmap = result
                    .ok()
                    .flatten()
                    .and_then(|(size, data)| bitmap(rt, size, &data));
            }
            self.large_job = None;
        }
        if previous == 0 {
            return false;
        }
        self.pending.retain(|(key, job)| {
            let pixels = match job.try_recv() {
                Ok(v) => v,
                Err(TryRecvError::Empty) => return true,
                Err(_) => None,
            };
            let bitmap = pixels.and_then(|data| {
                Some(Thumbnail {
                    full: bitmap(rt, SIDE, &data.full)?,
                    half: bitmap(rt, SIDE / 2, &data.half),
                })
            });
            self.items.push_front((key.clone(), bitmap, Instant::now()));
            false
        });
        self.trim(48);
        self.pending_count() != previous
    }
    pub fn show(
        &mut self,
        rt: &ID2D1RenderTarget,
        artwork: &str,
        link: &str,
        r: Option<Rect>,
    ) -> bool {
        if !self.enabled {
            return false;
        }
        // The widget often reports its artwork a moment after playback
        // starts. Reuse the same memory slot before and after that.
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
                            bitmap.select(rt, r),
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
        if self.pending_count() < MAX_PENDING
            && !self.pending.iter().any(|(s, _)| s == key)
            && (validate(artwork).is_some() || permalink(link))
        {
            let key = key.to_owned();
            let link = link.to_owned();
            let artwork = artwork.to_owned();
            self.pending.push((
                key,
                net::job(move || load(&link, &artwork).map(ThumbPixels::new)),
            ));
        }
        false
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn small_links_select_real_cdn_sizes() {
        for old in [
            "t50x50",
            "t67x67",
            "t200x200",
            "t500x500",
            "t1080x1080",
            "large",
        ] {
            for ext in ["jpg", "png"] {
                let url = |size: &str| {
                    validate(&format!(
                        "https://i1.sndcdn.com/artworks-test-0-{size}.{ext}?v=7"
                    ))
                    .unwrap()
                };
                assert_eq!(variant(&url(old), "t200x200"), Some(url("t200x200")));
                assert_eq!(
                    preview_urls(&url(old)),
                    [url("t1080x1080"), url("t500x500")]
                );
            }
        }
        let plain = validate("https://i1.sndcdn.com/artworks-some-id.jpg").unwrap();
        assert_eq!(preview_urls(&plain), [plain]);
    }
    #[test]
    fn small_bitmap_averages_all_channels() {
        let pixels = [0, 0, 0, 0, 100, 200, 40, 255, 0, 0, 0, 0, 0, 0, 0, 0];
        assert_eq!(half_size(&pixels, 2), [25, 50, 10, 64]);
        let scaled = ThumbPixels::new(vec![255; (SIDE * SIDE * 4) as usize]);
        assert_eq!(scaled.half.len(), (SIDE * SIDE) as usize);
        assert!(scaled.half.iter().all(|v| *v == 255));
    }
}
