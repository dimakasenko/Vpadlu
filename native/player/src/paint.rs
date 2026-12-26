//! Direct2D owns device objects. Layout and typography survive target loss.
mod fx;
pub use fx::Glow;
use serde::Deserialize;
use std::{
    cell::{OnceCell, RefCell},
    collections::HashMap,
    io::Read,
};
use windows::Win32::{Graphics::Imaging::*, System::Com::*};
use windows::{
    Win32::{
        Foundation::HWND,
        Graphics::{
            Direct2D::{Common::*, *},
            DirectWrite::*,
            Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM,
        },
    },
    core::*,
};
use windows_numerics::{Matrix3x2, Vector2};

#[derive(Debug, Clone, Copy, Default, Deserialize, PartialEq)]
pub struct Rect(pub f32, pub f32, pub f32, pub f32);
impl Rect {
    pub fn hit(self, x: f32, y: f32) -> bool {
        x >= self.0 && x < self.0 + self.2 && y >= self.1 && y < self.1 + self.3
    }
    pub fn right(self) -> f32 {
        self.0 + self.2
    }
    pub fn bottom(self) -> f32 {
        self.1 + self.3
    }
    pub fn area(self) -> D2D_RECT_F {
        D2D_RECT_F {
            left: self.0,
            top: self.1,
            right: self.right(),
            bottom: self.bottom(),
        }
    }
}
#[derive(Default, Deserialize)]
#[serde(default)]
pub struct Op {
    pub id: String,
    delta: [f32; 8],
    #[serde(skip)]
    original: Option<Rect>,
    #[serde(skip)]
    base_size: Option<f32>,
    #[serde(skip)]
    base_paths: Option<Vec<Vec<f32>>>,
    pub rect: Rect,
    pub fill: u32,
    pub stroke: u32,
    pub width: f32,
    pub path: Vec<Vec<f32>>,
    pub text: Option<String>,
    pub font: String,
    pub weight: i32,
    pub size: f32,
    pub align: u8,
    #[serde(rename = "box")]
    pub bounds: bool,
    pub hit: bool,
    #[serde(skip)]
    geo: OnceCell<ID2D1PathGeometry>,
}
#[derive(Deserialize)]
pub struct Design {
    pub screens: HashMap<String, Vec<Op>>,
    pub palette: HashMap<String, u32>,
    #[serde(skip)]
    pub w: f32,
    #[serde(skip)]
    pub h: f32,
    #[serde(skip)]
    pub index: usize,
}

macro_rules! layout {
    ($theme:literal, $size:literal) => {
        include_bytes!(concat!(
            "../../../build/native-design/",
            $theme,
            "-",
            $size,
            ".gz"
        )) as &[u8]
    };
}
macro_rules! sizes {
    ($theme:literal) => {
        [
            layout!($theme, "794-575"),
            layout!($theme, "1190-838"),
            layout!($theme, "1480-930"),
            layout!($theme, "794-838"),
            layout!($theme, "1190-575"),
        ]
    };
}
const SIZES: [(f32, f32); 5] = [
    (794., 575.),
    (1190., 838.),
    (1480., 930.),
    (794., 838.),
    (1190., 575.),
];
impl Design {
    pub fn index(theme: usize, w: f32, h: f32) -> usize {
        let variant = match (w < 875., h < 680.) {
            (true, true) => 0,
            (true, false) => 3,
            (false, true) => 4,
            _ if w >= 1340. => 2,
            _ => 1,
        };
        theme * 5 + variant
    }
    // The layout compiler measures fixed and stretching axes separately.
    // Always transform from the original bounds to avoid resize drift.
    pub fn fit(&mut self, w: f32, h: f32) {
        let (w, h) = (w.max(794.), h.max(575.));
        if self.w == w && self.h == h {
            return;
        }
        let (bw, bh) = SIZES[self.index % 5];
        let (dx, dy) = (w - bw, h - bh);
        for commands in self.screens.values_mut() {
            let mut source = None;
            let mut grid = None;
            for op in commands {
                let base = *op.original.get_or_insert(op.rect);
                let d = op.delta;
                let calc = |i: usize, v: f32| v + dx * d[i] + dy * d[i + 4];
                let mut rect = Rect(
                    calc(0, base.0),
                    calc(1, base.1),
                    calc(2, base.2).max(0.),
                    calc(3, base.3).max(0.),
                );
                if op.id == "SourcePanel" && op.bounds {
                    grid = Some(rect)
                }
                if op.id == "PhasePanel" && op.bounds {
                    source = None
                }
                if op.id == "SourcePaths"
                    && op.bounds
                    && let Some(panel) = grid
                {
                    let head = if panel.3 < 163. || panel.2 < 330. {
                        26.
                    } else {
                        32.
                    };
                    let scale = ((panel.2 - 12.) / base.2)
                        .min((panel.3 - head - 11.) / base.3)
                        .max(0.2);
                    source = Some((
                        base,
                        panel.0 + (panel.2 - base.2 * scale) * 0.5,
                        panel.1 + head + (panel.3 - head - base.3 * scale) * 0.5,
                        scale,
                    ));
                }
                if let Some((origin, x, y, s)) = source {
                    rect = Rect(
                        x + (base.0 - origin.0) * s,
                        y + (base.1 - origin.1) * s,
                        base.2 * s,
                        base.3 * s,
                    );
                    op.size = *op.base_size.get_or_insert(op.size) * s;
                }
                if op.rect != rect {
                    if !op.path.is_empty() {
                        let paths = op.base_paths.get_or_insert_with(|| op.path.clone());
                        for (out, pts) in op.path.iter_mut().zip(paths) {
                            for (dst, src) in out.chunks_exact_mut(2).zip(pts.chunks_exact(2)) {
                                dst[0] = rect.0
                                    + (src[0] - base.0)
                                        * if base.2 > 0. { rect.2 / base.2 } else { 1. };
                                dst[1] = rect.1
                                    + (src[1] - base.1)
                                        * if base.3 > 0. { rect.3 / base.3 } else { 1. };
                            }
                        }
                    }
                    op.geo.take();
                    op.rect = rect;
                }
            }
        }
        self.w = w;
        self.h = h
    }
    pub fn load(index: usize) -> Self {
        let bytes = [sizes!("EvaOriginal"), sizes!("Modern"), sizes!("Mono")][index / 5][index % 5];
        let mut buf = Vec::new();
        flate2::read::GzDecoder::new(bytes)
            .read_to_end(&mut buf)
            .expect("design data");
        let mut data: Self = serde_json::from_slice(&buf).expect("design");
        (data.w, data.h) = SIZES[index % 5];
        data.index = index;
        // Adapt the WPF frame before fit() captures its base geometry. The
        // Japanese glyphs sit slightly below DirectWrite's line center.
        if let Some(home) = data.screens.get_mut("Home") {
            let mut likes = false;
            for op in home {
                if op.id == "LikesSource" && op.bounds {
                    likes = true;
                }
                if !likes {
                    continue;
                }
                if op.id == "LikesSource" && op.text.is_some() {
                    op.rect.1 -= op.size * 0.075;
                    break;
                }
                if op.id == "Face" || op.id == "LikesSource" {
                    let pad = op.rect.2 * 0.018;
                    let mid = op.rect.1 + op.rect.3 * 0.5;
                    op.rect.1 -= pad;
                    op.rect.3 += 2. * pad;
                    for point in op.path.iter_mut().flat_map(|path| path.chunks_exact_mut(2)) {
                        point[1] += if point[1] < mid { -pad } else { pad };
                    }
                }
            }
        }
        data
    }
    pub fn bounds(&self, page: &str, id: &str) -> Rect {
        self.screens[page]
            .iter()
            .find(|o| o.bounds && o.id == id)
            .map(|o| o.rect)
            .unwrap_or_default()
    }
    pub fn color(&self, id: &str) -> u32 {
        self.palette.get(id).copied().unwrap_or(0xffeeeeee)
    }
}

fn color(v: u32) -> D2D1_COLOR_F {
    D2D1_COLOR_F {
        r: ((v >> 16) & 255) as f32 / 255.,
        g: ((v >> 8) & 255) as f32 / 255.,
        b: (v & 255) as f32 / 255.,
        a: (v >> 24) as f32 / 255.,
    }
}
pub fn point(x: f32, y: f32) -> Vector2 {
    Vector2 { X: x, Y: y }
}
type FontKey = (String, u32, i32, u8);

pub struct Canvas {
    factory: ID2D1Factory,
    dw: IDWriteFactory,
    fonts: IDWriteFontCollection,
    formats: RefCell<HashMap<FontKey, IDWriteTextFormat>>,
    temperature: RefCell<Option<(FontKey, String, f32)>>,
    pub rt: ID2D1RenderTarget,
    bitmap: Option<IWICBitmap>,
    brush: ID2D1SolidColorBrush,
    grain: ID2D1Bitmap,
    effects: RefCell<fx::Effects>,
    round_join: ID2D1StrokeStyle,
    pub covers: RefCell<crate::covers::Covers>,
}
impl Canvas {
    pub fn new(hwnd: HWND, w: u32, h: u32) -> Result<Self> {
        unsafe {
            let factory: ID2D1Factory = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
            let dw: IDWriteFactory = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
            let dw5: IDWriteFactory5 = dw.cast()?;
            let builder = dw5.CreateFontSetBuilder()?;
            let dir = std::env::current_exe()?.parent().unwrap().join("Fonts");
            for file in std::fs::read_dir(dir)? {
                let path = file?.path();
                if path.extension().is_some_and(|x| x == "ttf") {
                    let font =
                        dw.CreateFontFileReference(&HSTRING::from(path.as_os_str()), None)?;
                    builder.AddFontFile(&font)?;
                }
            }
            let fonts = dw5
                .CreateFontCollectionFromFontSet(&builder.CreateFontSet()?)?
                .cast()?;
            let (rt, bitmap): (ID2D1RenderTarget, Option<IWICBitmap>) = if hwnd.is_invalid() {
                let wic: IWICImagingFactory =
                    CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)?;
                let target =
                    wic.CreateBitmap(w, h, &GUID_WICPixelFormat32bppBGR, WICBitmapCacheOnLoad)?;
                let rt = factory.CreateWicBitmapRenderTarget(
                    &target,
                    &D2D1_RENDER_TARGET_PROPERTIES {
                        dpiX: 96.,
                        dpiY: 96.,
                        pixelFormat: D2D1_PIXEL_FORMAT {
                            format: DXGI_FORMAT_B8G8R8A8_UNORM,
                            alphaMode: D2D1_ALPHA_MODE_IGNORE,
                        },
                        ..Default::default()
                    },
                )?;
                (rt, Some(target))
            } else {
                (
                    factory
                        .CreateHwndRenderTarget(
                            &D2D1_RENDER_TARGET_PROPERTIES {
                                dpiX: 96.,
                                dpiY: 96.,
                                ..Default::default()
                            },
                            &D2D1_HWND_RENDER_TARGET_PROPERTIES {
                                hwnd,
                                pixelSize: D2D_SIZE_U {
                                    width: w,
                                    height: h,
                                },
                                ..Default::default()
                            },
                        )?
                        .cast()?,
                    None,
                )
            };
            rt.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            let brush = rt.CreateSolidColorBrush(&color(0xff000000), None)?;
            let mut seed = 1458u32;
            let noise: Vec<u32> = (0..256 * 256)
                .map(|_| {
                    seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                    let d = (seed >> 24) as i32 - 128;
                    if d > 0 {
                        d as u32 * 22 / 128 * 0x01010101
                    } else {
                        ((-d) as u32 * 44 / 128) << 24
                    }
                })
                .collect();
            let grain = rt.CreateBitmap(
                D2D_SIZE_U {
                    width: 256,
                    height: 256,
                },
                Some(noise.as_ptr().cast()),
                1024,
                &D2D1_BITMAP_PROPERTIES {
                    pixelFormat: D2D1_PIXEL_FORMAT {
                        format: DXGI_FORMAT_B8G8R8A8_UNORM,
                        alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                    },
                    dpiX: 96.,
                    dpiY: 96.,
                },
            )?;
            let round_join = factory.CreateStrokeStyle(
                &D2D1_STROKE_STYLE_PROPERTIES {
                    lineJoin: D2D1_LINE_JOIN_ROUND,
                    miterLimit: 10.,
                    ..Default::default()
                },
                None,
            )?;
            Ok(Self {
                round_join,
                factory,
                dw,
                fonts,
                rt,
                bitmap,
                brush,
                grain,
                effects: Default::default(),
                covers: Default::default(),
                formats: RefCell::new(HashMap::new()),
                temperature: RefCell::default(),
            })
        }
    }
    pub fn begin(&self, w: f32, h: f32, base: u32) {
        unsafe {
            self.covers.borrow_mut().poll(&self.rt);
            self.rt.BeginDraw();
            self.rt.Clear(Some(&color(base)));
            self.rt.SetTransform(&Matrix3x2 {
                M11: w,
                M22: h,
                ..Default::default()
            });
        }
    }
    pub fn end(&self) -> Result<()> {
        unsafe { self.rt.EndDraw(None, None) }
    }
    pub fn resize(&self, w: u32, h: u32) -> Result<()> {
        unsafe {
            self.rt
                .cast::<ID2D1HwndRenderTarget>()?
                .Resize(&D2D_SIZE_U {
                    width: w,
                    height: h,
                })
        }
    }
    pub fn covered(&self) -> bool {
        unsafe {
            self.rt
                .cast::<ID2D1HwndRenderTarget>()
                .is_ok_and(|rt| rt.CheckWindowState().contains(D2D1_WINDOW_STATE_OCCLUDED))
        }
    }
    pub fn pixels(&self, w: u32, h: u32) -> Result<Vec<u8>> {
        let mut bytes = vec![0; (w * h * 4) as usize];
        unsafe {
            self.bitmap
                .as_ref()
                .unwrap()
                .CopyPixels(std::ptr::null(), w * 4, &mut bytes)?;
        }
        Ok(bytes)
    }
    pub fn grain(&self, w: f32, h: f32, opacity: f32, frame: u32) {
        if opacity <= 0. {
            return;
        }
        let mut y = -(((frame * 71) % 128) as f32);
        while y < h {
            let mut x = -(((frame * 97) % 128) as f32);
            while x < w {
                unsafe {
                    self.rt.DrawBitmap(
                        &self.grain,
                        Some(&Rect(x, y, 256., 256.).area()),
                        opacity,
                        D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
                        None,
                    )
                }
                x += 256.;
            }
            y += 256.;
        }
    }
    fn ink(&self, c: u32) -> &ID2D1SolidColorBrush {
        unsafe {
            self.brush.SetColor(&color(c));
        }
        &self.brush
    }
    pub fn cover(&self, url: &str, r: Rect) -> bool {
        self.covers.borrow_mut().show(&self.rt, url, "", Some(r))
    }
    pub fn track_cover(&self, t: &crate::model::Track, r: Option<Rect>) -> bool {
        !t.local()
            && self
                .covers
                .borrow_mut()
                .show(&self.rt, &t.artwork, &t.link, r)
    }
    pub fn clip(&self, r: Rect) {
        unsafe {
            self.rt
                .PushAxisAlignedClip(&r.area(), D2D1_ANTIALIAS_MODE_ALIASED)
        }
    }
    pub fn pop(&self) {
        unsafe { self.rt.PopAxisAlignedClip() }
    }
    pub fn rect(&self, r: Rect, c: u32) {
        if c >> 24 != 0 && r.2 > 0. && r.3 > 0. {
            unsafe {
                self.rt.FillRectangle(&r.area(), self.ink(c));
            }
        }
    }
    pub fn rim(&self, r: Rect, c: u32, width: f32) {
        unsafe { self.rt.DrawRectangle(&r.area(), self.ink(c), width, None) }
    }
    pub fn line(&self, a: (f32, f32), b: (f32, f32), c: u32, width: f32) {
        unsafe {
            self.rt
                .DrawLine(point(a.0, a.1), point(b.0, b.1), self.ink(c), width, None)
        }
    }
    pub fn dot(&self, x: f32, y: f32, r: f32, c: u32) {
        unsafe {
            self.rt.FillEllipse(
                &D2D1_ELLIPSE {
                    point: point(x, y),
                    radiusX: r,
                    radiusY: r,
                },
                self.ink(c),
            )
        }
    }
    fn geometry(&self, paths: &[Vec<f32>]) -> Result<ID2D1PathGeometry> {
        unsafe {
            let geo = self.factory.CreatePathGeometry()?;
            let sink = geo.Open()?;
            for path in paths {
                if path.len() < 4 {
                    continue;
                }
                let pts: Vec<_> = path.chunks_exact(2).map(|p| point(p[0], p[1])).collect();
                sink.BeginFigure(pts[0], D2D1_FIGURE_BEGIN_FILLED);
                sink.AddLines(&pts[1..]);
                sink.EndFigure(if pts.first() == pts.last() {
                    D2D1_FIGURE_END_CLOSED
                } else {
                    D2D1_FIGURE_END_OPEN
                });
            }
            sink.Close()?;
            Ok(geo)
        }
    }
    pub fn poly(&self, p: &[Vector2], c: u32, width: f32) {
        unsafe {
            if p.len() < 2 {
                return;
            }
            let Ok(geo) = self.factory.CreatePathGeometry() else {
                return;
            };
            let Ok(sink) = geo.Open() else { return };
            sink.BeginFigure(p[0], D2D1_FIGURE_BEGIN_FILLED);
            sink.AddLines(&p[1..]);
            sink.EndFigure(D2D1_FIGURE_END_OPEN);
            if sink.Close().is_ok() {
                if width > 0. {
                    self.rt.DrawGeometry(
                        &geo,
                        self.ink(c),
                        width,
                        (width == 5.).then_some(&self.round_join),
                    );
                } else {
                    self.rt.FillGeometry(&geo, self.ink(c), None);
                }
            }
        }
    }
    pub fn shape(&self, op: &Op, fill: u32, stroke: u32) {
        if op.path.is_empty() {
            self.rect(op.rect, fill);
            if stroke >> 24 != 0 {
                self.rim(op.rect, stroke, op.width);
            }
        } else {
            unsafe {
                if op.geo.get().is_none()
                    && let Ok(g) = self.geometry(&op.path)
                {
                    let _ = op.geo.set(g);
                }
                if let Some(geo) = op.geo.get() {
                    if fill >> 24 != 0 {
                        self.rt.FillGeometry(geo, self.ink(fill), None);
                    }
                    if stroke >> 24 != 0 {
                        self.rt.DrawGeometry(geo, self.ink(stroke), op.width, None);
                    }
                }
            }
        }
    }
    // The exported weather label is measured with a placeholder. Cache the
    // real advance using the same GDI metrics as DrawText.
    pub fn temperature_width(&self, op: &Op, text: &str) -> f32 {
        let key = (op.font.clone(), op.size.to_bits(), op.weight, op.align);
        let mut cached = self.temperature.borrow_mut();
        if let Some((font, value, width)) = &*cached
            && *font == key
            && value == text
        {
            return *width;
        }
        let fallback = op.rect.2 * text.chars().count() as f32 / 3.;
        let formats = self.formats.borrow();
        let Some(format) = formats.get(&key) else {
            return fallback;
        };
        let mut metrics = DWRITE_TEXT_METRICS::default();
        unsafe {
            let Ok(layout) = self.dw.CreateGdiCompatibleTextLayout(
                &text.encode_utf16().collect::<Vec<_>>(),
                format,
                256.,
                64.,
                1.,
                None,
                false,
            ) else {
                return fallback;
            };
            if layout.GetMetrics(&mut metrics).is_err() {
                return fallback;
            }
        }
        *cached = Some((key, text.into(), metrics.width));
        metrics.width
    }
    // Measure the same DirectWrite format used by the centered artist line.
    pub fn artist_width(&self, artist: &str) -> f32 {
        let formats = self.formats.borrow();
        let Some(format) = formats.get(&("Segoe UI".into(), 16f32.to_bits(), 400, 3)) else {
            return 0.;
        };
        unsafe {
            let Ok(layout) = self.dw.CreateTextLayout(
                &artist.encode_utf16().collect::<Vec<_>>(),
                format,
                16384.,
                24.,
            ) else {
                return 0.;
            };
            let mut metrics = DWRITE_TEXT_METRICS::default();
            let _ = layout.GetMetrics(&mut metrics);
            metrics.width
        }
    }
    pub fn label(&self, r: Rect, t: &str, size: f32, c: u32) {
        self.text(r, t, "Segoe UI", size, 500, c, 0)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn text(&self, r: Rect, t: &str, font: &str, size: f32, weight: i32, c: u32, align: u8) {
        self.lit_text(r, t, font, size, weight, c, align, None)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn lit_text(
        &self,
        r: Rect,
        t: &str,
        font: &str,
        size: f32,
        weight: i32,
        c: u32,
        align: u8,
        glow: Option<Glow>,
    ) {
        if t.is_empty() || size <= 0. || r.2 <= 0. || r.3 <= 0. {
            return;
        }
        let face = if t.chars().any(|ch| matches!(ch as u32, 0x3000..=0x9fff)) && font != "Segoe UI"
        {
            "Shippori Mincho B1"
        } else {
            font
        };
        let key = (face.to_string(), size.to_bits(), weight, align);
        let mut formats = self.formats.borrow_mut();
        unsafe {
            if !formats.contains_key(&key) {
                let custom = matches!(
                    face,
                    "Shippori Mincho B1"
                        | "Barlow Condensed"
                        | "League Gothic"
                        | "Geist Mono"
                        | "Geist"
                        | "Share Tech Mono"
                );
                let Ok(format) = self.dw.CreateTextFormat(
                    &HSTRING::from(face),
                    custom.then_some(&self.fonts),
                    DWRITE_FONT_WEIGHT(weight),
                    DWRITE_FONT_STYLE_NORMAL,
                    DWRITE_FONT_STRETCH_NORMAL,
                    size,
                    w!("ja-jp"),
                ) else {
                    return;
                };
                if font == "Segoe UI"
                    && matches!(align, 0 | 3)
                    && let Ok(sign) = self.dw.CreateEllipsisTrimmingSign(&format)
                {
                    let _ = format.SetTrimming(
                        &DWRITE_TRIMMING {
                            granularity: DWRITE_TRIMMING_GRANULARITY_CHARACTER,
                            ..Default::default()
                        },
                        &sign,
                    );
                }
                if formats.len() >= 256 {
                    formats.clear()
                }
                let _ = format.SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
                let _ = format.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                let _ = format.SetTextAlignment(match align {
                    1 => DWRITE_TEXT_ALIGNMENT_TRAILING,
                    2 | 3 => DWRITE_TEXT_ALIGNMENT_CENTER,
                    _ => DWRITE_TEXT_ALIGNMENT_LEADING,
                });
                formats.insert(key.clone(), format);
            }
            if let Some(g) = glow {
                self.type_glow(r, g, &key, &formats[&key], t);
            }
            self.rt.DrawText(
                &t.encode_utf16().collect::<Vec<_>>(),
                &formats[&key],
                &r.area(),
                self.ink(c),
                D2D1_DRAW_TEXT_OPTIONS_CLIP,
                DWRITE_MEASURING_MODE_GDI_CLASSIC,
            );
        }
    }
}
