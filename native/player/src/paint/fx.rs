//! Mirrors PlayerThemes.ApplyGlow, TerminalFx.Bloom and SignalScope's cached wave.
//! Keep masks on the render target so playback never blurs the full frame.
use super::*;

#[derive(Clone, Copy)]
pub struct Glow {
    pub ink: u32,
    pub radius: f32,
    pub opacity: f32,
}
impl Glow {
    pub fn new(ink: u32, radius: f32, opacity: f32, power: f32) -> Self {
        Self {
            ink,
            radius: radius * (0.65 + 0.35 * power),
            opacity: (opacity * power).min(1.),
        }
    }
}

#[derive(Default)]
pub(super) struct Effects {
    masks: HashMap<(u32, u32, u32, u32, String), ID2D1Bitmap>,
    wave: Option<([u32; 6], ID2D1Bitmap)>,
    eq: Option<EqCurve>,
}

// The gain path changes only when a fader moves. Keep the spectrum live
// without rebuilding a Bézier curve or a gradient on every frame.
struct EqCurve {
    bounds: Rect,
    gains: [f64; 11],
    ink: u32,
    path: ID2D1PathGeometry,
    shade: ID2D1LinearGradientBrush,
}

impl Canvas {
    fn build_eq_curve(&self, r: Rect, gains: [f64; 11], ink: u32) -> Result<EqCurve> {
        let step = r.2 / 10.;
        let y = |i: usize| r.1 + r.3 * (0.5 - gains[i + 1] as f32 / 24.);
        let top = (0..10).map(y).fold(r.bottom(), f32::min);
        unsafe {
            let path = self.factory.CreatePathGeometry()?;
            let sink = path.Open()?;
            sink.BeginFigure(point(r.0, r.bottom()), D2D1_FIGURE_BEGIN_FILLED);
            sink.SetSegmentFlags(D2D1_PATH_SEGMENT_FORCE_UNSTROKED);
            sink.AddLine(point(r.0, y(0)));
            sink.SetSegmentFlags(D2D1_PATH_SEGMENT_NONE);
            sink.AddLine(point(r.0 + step * 0.5, y(0)));
            for i in 1..10 {
                let x = r.0 + i as f32 * step;
                sink.AddBezier(&D2D1_BEZIER_SEGMENT {
                    point1: point(x, y(i - 1)),
                    point2: point(x, y(i)),
                    point3: point(x + step * 0.5, y(i)),
                });
            }
            sink.AddLine(point(r.right(), y(9)));
            sink.SetSegmentFlags(D2D1_PATH_SEGMENT_FORCE_UNSTROKED);
            sink.AddLine(point(r.right(), r.bottom()));
            sink.EndFigure(D2D1_FIGURE_END_OPEN);
            sink.Close()?;
            let mut start = color(ink);
            start.a *= 0.23;
            let stops = self.rt.CreateGradientStopCollection(
                &[
                    D2D1_GRADIENT_STOP {
                        position: 0.,
                        color: start,
                    },
                    D2D1_GRADIENT_STOP {
                        position: 1.,
                        color: D2D1_COLOR_F { a: 0., ..start },
                    },
                ],
                D2D1_GAMMA_2_2,
                D2D1_EXTEND_MODE_CLAMP,
            )?;
            let shade = self.rt.CreateLinearGradientBrush(
                &D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES {
                    startPoint: point(r.0, top),
                    endPoint: point(r.0, r.bottom().max(top + 1.)),
                },
                None,
                &stops,
            )?;
            Ok(EqCurve {
                bounds: r,
                gains,
                ink,
                path,
                shade,
            })
        }
    }
    pub fn eq_curve(&self, r: Rect, gains: [f64; 11], ink: u32) {
        let mut fx = self.effects.borrow_mut();
        if !fx
            .eq
            .as_ref()
            .is_some_and(|v| v.bounds == r && v.gains == gains && v.ink == ink)
        {
            fx.eq = self.build_eq_curve(r, gains, ink).ok();
        }
        if let Some(eq) = &fx.eq {
            unsafe {
                self.rt.FillGeometry(&eq.path, &eq.shade, None);
                self.rt.DrawGeometry(&eq.path, self.ink(ink), 2., None);
            }
        }
    }
}

fn tint(ink: u32, alpha: f32) -> u32 {
    let channel = |v: u32| ((v & 255) as f32 * alpha.clamp(0., 1.)).round() as u32;
    (channel(255) << 24) | (channel(ink >> 16) << 16) | (channel(ink >> 8) << 8) | channel(ink)
}

// Integral of the Gaussian across one side of an opaque rectangle.
fn coverage(n: u32, pad: u32, sigma: f32) -> Vec<f32> {
    let d = pad as i32;
    let kernel: Vec<_> = (-d..=d)
        .map(|i| (-0.5 * (i as f32 / sigma).powi(2)).exp())
        .collect();
    let sum = kernel.iter().sum::<f32>();
    let mut row = vec![0.; (n + pad * 2) as usize];
    for (i, a) in row.iter_mut().enumerate() {
        let lo = (i + 1).saturating_sub(n as usize);
        *a = kernel[lo..(i + 1).min(kernel.len())].iter().sum::<f32>() / sum;
    }
    row
}

impl Canvas {
    fn effect_bitmap(&self, w: u32, h: u32, pixels: &[u32]) -> Result<ID2D1Bitmap> {
        debug_assert_eq!(pixels.len(), (w * h) as usize);
        unsafe {
            self.rt.CreateBitmap(
                D2D_SIZE_U {
                    width: w,
                    height: h,
                },
                Some(pixels.as_ptr().cast()),
                w * 4,
                &D2D1_BITMAP_PROPERTIES {
                    pixelFormat: D2D1_PIXEL_FORMAT {
                        format: DXGI_FORMAT_B8G8R8A8_UNORM,
                        alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                    },
                    dpiX: 96.,
                    dpiY: 96.,
                },
            )
        }
    }
    fn cached_mask(
        &self,
        key: (u32, u32, u32, u32, String),
        make: impl FnOnce() -> Result<ID2D1Bitmap>,
    ) -> Option<ID2D1Bitmap> {
        let mut fx = self.effects.borrow_mut();
        if let Some(b) = fx.masks.get(&key) {
            return Some(b.clone());
        }
        let b = make().ok()?;
        if fx.masks.len() >= 96 {
            fx.masks.clear();
        }
        fx.masks.insert(key, b.clone());
        Some(b)
    }
    fn blit(&self, b: &ID2D1Bitmap, r: Rect, opacity: f32, src: Option<Rect>) {
        unsafe {
            self.rt.DrawBitmap(
                b,
                Some(&r.area()),
                opacity,
                D2D1_BITMAP_INTERPOLATION_MODE_LINEAR,
                src.map(Rect::area).as_ref().map(|x| x as _),
            )
        }
    }
    pub fn glow(&self, r: Rect, g: Glow) {
        if g.opacity <= 0. || r.2 <= 0. || r.3 <= 0. {
            return;
        }
        let pad = g.radius.ceil() as u32;
        // Stretch only the flat center. Long rails and large covers reuse
        // the same mask as the window or the artwork changes size.
        let w = (r.2.ceil() as u32).min(2 * pad + 4);
        let h = if r.2 > w as f32 {
            (r.3.ceil() as u32).min(2 * pad + 4)
        } else {
            r.3.ceil() as u32
        };
        let (tw, th) = (w + 2 * pad, h + 2 * pad);
        let key = (g.ink, w, h, g.radius.to_bits(), String::new());
        let Some(map) = self.cached_mask(key, || {
            let sigma = g.radius * 0.30;
            let xs = coverage(w, pad, sigma);
            let ys = coverage(h, pad, sigma);
            let mut px = Vec::with_capacity((tw * th) as usize);
            for y in ys {
                px.extend(xs.iter().map(|x| tint(g.ink, x * y)))
            }
            self.effect_bitmap(tw, th, &px)
        }) else {
            return;
        };
        let m = pad as f32;
        let dst = Rect(r.0 - m, r.1 - m, r.2 + 2. * m, r.3 + 2. * m);
        let cap = m * 2.;
        if r.3 > h as f32 && r.2 > w as f32 {
            let slices = |len: f32| {
                [
                    (0., cap, 0., cap),
                    (cap, len - 2. * cap, cap, 4.),
                    (len - cap, cap, cap + 4., cap),
                ]
            };
            for (dx, dw, sx, sw) in slices(dst.2) {
                for (dy, dh, sy, sh) in slices(dst.3) {
                    self.blit(
                        &map,
                        Rect(dst.0 + dx, dst.1 + dy, dw, dh),
                        g.opacity,
                        Some(Rect(sx, sy, sw, sh)),
                    );
                }
            }
        } else if r.2 <= w as f32 {
            self.blit(&map, dst, g.opacity, None);
        } else {
            for (dx, dw, sx, sw) in [
                (0., cap, 0., cap),
                (cap, dst.2 - 2. * cap, cap, 4.),
                (dst.2 - cap, cap, cap + 4., cap),
            ] {
                self.blit(
                    &map,
                    Rect(dst.0 + dx, dst.1, dw, dst.3),
                    g.opacity,
                    Some(Rect(sx, 0., sw, th as f32)),
                );
            }
        }
    }

    // Render an icon or glyph run into an alpha mask once, then convolve
    // horizontally and vertically. WIC also works on the software test target.
    fn mask_glow(
        &self,
        r: Rect,
        g: Glow,
        id: String,
        draw: impl FnOnce(&ID2D1RenderTarget, &ID2D1SolidColorBrush),
    ) {
        if g.opacity <= 0. || r.2 <= 0. || r.3 <= 0. {
            return;
        }
        let pad = g.radius.ceil() as u32;
        let (w, h) = (r.2.ceil() as u32 + pad * 2, r.3.ceil() as u32 + pad * 2);
        let key = (g.ink, w, h, g.radius.to_bits(), id);
        let Some(map) = self.cached_mask(key, || unsafe {
            let wic: IWICImagingFactory =
                CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)?;
            let target =
                wic.CreateBitmap(w, h, &GUID_WICPixelFormat32bppPBGRA, WICBitmapCacheOnLoad)?;
            let rt = self.factory.CreateWicBitmapRenderTarget(
                &target,
                &D2D1_RENDER_TARGET_PROPERTIES {
                    dpiX: 96.,
                    dpiY: 96.,
                    pixelFormat: D2D1_PIXEL_FORMAT {
                        format: DXGI_FORMAT_B8G8R8A8_UNORM,
                        alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                    },
                    ..Default::default()
                },
            )?;
            let brush = rt.CreateSolidColorBrush(&color(0xffffffff), None)?;
            rt.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            rt.BeginDraw();
            rt.Clear(Some(&color(0)));
            rt.SetTransform(&Matrix3x2 {
                M11: 1.,
                M22: 1.,
                M31: pad as f32 - r.0,
                M32: pad as f32 - r.1,
                ..Default::default()
            });
            draw(&rt, &brush);
            rt.EndDraw(None, None)?;
            let mut bytes = vec![0; (w * h * 4) as usize];
            target.CopyPixels(std::ptr::null(), w * 4, &mut bytes)?;
            let mut mask: Vec<_> = bytes.chunks_exact(4).map(|v| v[3] as f32 / 255.).collect();
            let weights = coverage(1, pad, g.radius * 0.30);
            let mut tmp = vec![0.; mask.len()];
            let (w, h, d) = (w as usize, h as usize, pad as usize);
            for y in d..h - d {
                for x in d..w - d {
                    let a = mask[y * w + x];
                    if a == 0. {
                        continue;
                    }
                    for (i, k) in weights.iter().enumerate() {
                        tmp[y * w + x + i - d] += a * k;
                    }
                }
            }
            mask.fill(0.);
            for y in d..h - d {
                for (i, k) in weights.iter().enumerate() {
                    for x in 0..w {
                        mask[(y + i - d) * w + x] += tmp[y * w + x] * k;
                    }
                }
            }
            self.effect_bitmap(
                w as u32,
                h as u32,
                &mask.into_iter().map(|a| tint(g.ink, a)).collect::<Vec<_>>(),
            )
        }) else {
            return;
        };
        self.blit(
            &map,
            Rect(r.0 - pad as f32, r.1 - pad as f32, w as f32, h as f32),
            g.opacity,
            None,
        );
    }
    pub fn hatch_glow(&self, r: Rect, g: Glow) {
        self.mask_glow(r, g, "hatch".into(), |rt, brush| unsafe {
            rt.PushAxisAlignedClip(&r.area(), D2D1_ANTIALIAS_MODE_ALIASED);
            for i in -1..(r.2 / 12.) as i32 + 1 {
                let x = r.0 + 12. * i as f32;
                rt.DrawLine(point(x, r.bottom()), point(x + r.3, r.1), brush, 4., None);
            }
            rt.PopAxisAlignedClip();
        })
    }

    pub fn speaker(&self, r: Rect, g: Glow) {
        let paint = |rt: &ID2D1RenderTarget, brush: &ID2D1SolidColorBrush| {
            let pos = |x: f32, y: f32| point(r.0 + x, r.1 + y);
            for path in [
                &[
                    (0., 4.),
                    (3., 4.),
                    (8., 0.),
                    (8., 12.),
                    (3., 8.),
                    (0., 8.),
                    (0., 4.),
                ][..],
                &[(11., 2.), (13., 6.), (11., 10.)][..],
            ] {
                for pair in path.windows(2) {
                    let [(x, y), (a, b)] = [pair[0], pair[1]];
                    unsafe {
                        rt.DrawLine(pos(x, y), pos(a, b), brush, 1.5, None);
                    }
                }
            }
        };
        self.mask_glow(r, g, "speaker".into(), paint);
        paint(&self.rt, self.ink(g.ink));
    }
    pub fn icon_glow(&self, o: &Op, g: Glow, filled: bool) {
        if o.geo.get().is_none()
            && let Ok(path) = self.geometry(&o.path)
        {
            let _ = o.geo.set(path);
        }
        if let Some(path) = o.geo.get() {
            self.mask_glow(
                o.rect,
                g,
                format!("icon {} {filled}", o.id),
                |rt, brush| unsafe {
                    if filled {
                        rt.FillGeometry(path, brush, None);
                    }
                    if o.width > 0. {
                        rt.DrawGeometry(path, brush, o.width, None);
                    }
                },
            );
        }
    }
    pub(super) fn type_glow(
        &self,
        r: Rect,
        g: Glow,
        key: &FontKey,
        format: &IDWriteTextFormat,
        t: &str,
    ) {
        self.mask_glow(r, g, format!("{key:?}{t}"), |rt, brush| unsafe {
            rt.DrawText(
                &t.encode_utf16().collect::<Vec<_>>(),
                format,
                &r.area(),
                brush,
                D2D1_DRAW_TEXT_OPTIONS_CLIP,
                DWRITE_MEASURING_MODE_GDI_CLASSIC,
            );
        });
    }

    pub fn bloom(&self, center: Vector2, scale: f32, segments: (u32, u32), ink: u32, power: f32) {
        let (lx, ly) = segments;
        let (w, h) = ((32 + lx) * 2, (32 + ly) * 2);
        let key = (ink, w, h, power.to_bits(), "clock".into());
        let Some(map) = self.cached_mask(key, || {
            let mut px = Vec::with_capacity((w * h) as usize);
            for y in 0..h {
                for x in 0..w {
                    let delta = |a: u32, b: u32, l: u32| {
                        (((a as f32 + 0.5 - b as f32 * 0.5) / 2.).abs() - l as f32 * 0.5).max(0.)
                    };
                    let d = delta(x, w, lx).powi(2) + delta(y, h, ly).powi(2);
                    px.push(tint(
                        ink,
                        power * (0.35 * (-d / 14.).exp() + 0.16 * (-d / 88.).exp()),
                    ));
                }
            }
            self.effect_bitmap(w, h, &px)
        }) else {
            return;
        };
        let (a, b) = (w as f32 * scale * 0.5, h as f32 * scale * 0.5);
        self.blit(
            &map,
            Rect(center.X - a / 2., center.Y - b / 2., a, b),
            1.,
            None,
        );
    }

    /// The periodic layer is rasterised once per size and palette, then translated.
    pub fn wave(&self, r: Rect, key: [u32; 6], build: impl FnOnce() -> Vec<(Vec<f32>, u32, f32)>) {
        let mut fx = self.effects.borrow_mut();
        if let Some((old, map)) = &fx.wave
            && *old == key
        {
            self.blit(map, r, 1., None);
            return;
        }
        let paths = build();
        let size = D2D_SIZE_F {
            width: r.2.ceil(),
            height: r.3.ceil(),
        };
        let render = || -> Result<ID2D1Bitmap> {
            unsafe {
                let rt = self.rt.CreateCompatibleRenderTarget(
                    Some(&size),
                    None,
                    None,
                    D2D1_COMPATIBLE_RENDER_TARGET_OPTIONS_NONE,
                )?;
                let brush = rt.CreateSolidColorBrush(&color(0), None)?;
                rt.BeginDraw();
                rt.Clear(Some(&color(0)));
                for (p, ink, width) in &paths {
                    let geo = self.geometry(std::slice::from_ref(p))?;
                    brush.SetColor(&color(*ink));
                    rt.DrawGeometry(
                        &geo,
                        &brush,
                        *width,
                        (*width == 5.).then_some(&self.round_join),
                    );
                }
                rt.EndDraw(None, None)?;
                rt.GetBitmap()
            }
        };
        if let Ok(map) = render() {
            self.blit(&map, r, 1., None);
            fx.wave = Some((key, map))
        } else {
            for (path, ink, width) in paths {
                let pts: Vec<_> = path
                    .chunks_exact(2)
                    .map(|p| point(r.0 + p[0], r.1 + p[1]))
                    .collect();
                self.poly(&pts, ink, width);
            }
        }
    }
}
