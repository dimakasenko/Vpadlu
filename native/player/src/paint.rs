//! Direct2D owns device objects. Layout and typography survive target loss.
use serde::Deserialize;
use std::{
    cell::{OnceCell, RefCell},
    collections::HashMap,
    io::Read,
};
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

#[derive(Debug, Clone, Copy, Default, Deserialize)]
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
        ]
    };
}
impl Design {
    pub fn index(theme: usize, w: f32, h: f32) -> usize {
        theme * 3
            + if h < 705. || w < 940. {
                0
            } else if w >= 1340. {
                2
            } else {
                1
            }
    }
    pub fn load(index: usize) -> Self {
        let bytes = [sizes!("EvaOriginal"), sizes!("Modern"), sizes!("Mono")][index / 3][index % 3];
        let mut buf = Vec::new();
        flate2::read::GzDecoder::new(bytes)
            .read_to_end(&mut buf)
            .expect("design data");
        let mut data: Self = serde_json::from_slice(&buf).expect("design");
        (data.w, data.h) = [(794., 575.), (1190., 838.), (1480., 930.)][index % 3];
        data.index = index;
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
    pub rt: ID2D1HwndRenderTarget,
    brush: ID2D1SolidColorBrush,
    grain: ID2D1Bitmap,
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
            let rt = factory.CreateHwndRenderTarget(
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
            )?;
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
            Ok(Self {
                factory,
                dw,
                fonts,
                rt,
                brush,
                grain,
                formats: RefCell::new(HashMap::new()),
            })
        }
    }
    pub fn begin(&self, w: f32, h: f32, base: u32) {
        unsafe {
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
            self.rt.Resize(&D2D_SIZE_U {
                width: w,
                height: h,
            })
        }
    }
    pub fn covered(&self) -> bool {
        unsafe {
            self.rt
                .CheckWindowState()
                .contains(D2D1_WINDOW_STATE_OCCLUDED)
        }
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
                    self.rt.DrawGeometry(&geo, self.ink(c), width, None);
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
    pub fn label(&self, r: Rect, t: &str, size: f32, c: u32) {
        self.text(r, t, "Segoe UI", size, 500, c, 0)
    }
    #[allow(clippy::too_many_arguments)]
    pub fn text(&self, r: Rect, t: &str, font: &str, size: f32, weight: i32, c: u32, align: u8) {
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
                let _ = format.SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
                let _ = format.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                let _ = format.SetTextAlignment(match align {
                    1 => DWRITE_TEXT_ALIGNMENT_TRAILING,
                    2 => DWRITE_TEXT_ALIGNMENT_CENTER,
                    _ => DWRITE_TEXT_ALIGNMENT_LEADING,
                });
                formats.insert(key.clone(), format);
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
