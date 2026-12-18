//! Download only visible SoundCloud artwork. Resize on worker threads with WIC.
//! The D2D copy belongs to this target, so device loss cannot leave stale bitmaps.
use crate::{net, paint::Rect};
use std::{
    collections::VecDeque,
    sync::mpsc::{Receiver, TryRecvError},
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
fn load(u: Url) -> Option<Vec<u8>> {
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
    items: VecDeque<(String, Option<ID2D1Bitmap>)>,
    pending: Vec<(String, Receiver<Option<Vec<u8>>>)>,
}
impl Covers {
    pub fn trim(&mut self, limit: usize) {
        self.items.truncate(limit)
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
            self.items.push_front((key.clone(), bitmap));
            false
        });
        self.trim(64);
        self.pending.len() != previous
    }
    pub fn show(&mut self, rt: &ID2D1RenderTarget, key: &str, r: Rect) -> bool {
        if key.is_empty() {
            return false;
        }
        if let Some(i) = self.items.iter().position(|v| v.0 == key) {
            let item = self.items.remove(i).unwrap();
            let found = item.1.is_some();
            if let Some(bitmap) = item.1.as_ref() {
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
        if self.pending.len() < 4
            && !self.pending.iter().any(|(s, _)| s == key)
            && let Some(u) = validate(key)
        {
            self.pending.push((key.into(), net::job(move || load(u))));
        }
        false
    }
}
