//! Headless render pass. Uses the same scene traversal and hit testing as the live window.
use crate::{
    model::{Player, Profile, Song},
    paint::{Canvas, Design},
};
use std::io::Write;
use windows::{Win32::Foundation::HWND, core::*};
fn snapshot(player: &mut Player, c: &Canvas, path: &str) -> Result<()> {
    player.render(c)?;
    let (w, h) = (player.width, player.height);
    let bytes = c.pixels(w, h)?;
    let mut image = std::fs::File::create(format!("{path}.bmp"))?;
    image.write_all(b"BM")?;
    for field in [
        54 + w * h * 4,
        0,
        54,
        40,
        w,
        (-(h as i32)) as u32,
        0x00200001,
        0,
        w * h * 4,
        0,
        0,
        0,
        0,
    ] {
        image.write_all(&field.to_le_bytes())?;
    }
    image.write_all(&bytes)?;
    Ok(())
}
pub fn run() -> Result<()> {
    let hwnd = HWND::default();
    let mut p = Player::new(
        hwnd,
        Profile::read(std::env::current_dir()?.join("Data")),
        1190,
        838,
        true,
    );
    p.settings.volume = 0.;
    let c = Canvas::new(hwnd, 1190, 838)?;
    snapshot(&mut p, &c, "home")?;
    p.action("EqButton");
    p.action("Preset1");
    snapshot(&mut p, &c, "surround")?;
    p.escape();
    p.action("ThemeButton");
    p.action("MonoTheme");
    snapshot(&mut p, &c, "palette")?;
    p.action("ModernTheme");
    p.popup("");
    snapshot(&mut p, &c, "modern")?;
    p.action("EvaTheme");
    p.queue = vec![Song {
        name: "Signal / テスト — Длинное название трека".into(),
        artist: "Vpadlu".into(),
        link: "https://soundcloud.com/test/signal".into(),
        ..Default::default()
    }];
    p.index = Some(0);
    p.length = 253.;
    p.elapsed = 76.;
    p.ready = true;
    p.play = true;
    p.settings.volume = 35.;
    snapshot(&mut p, &c, "playing")?;
    p.tab("Queue");
    snapshot(&mut p, &c, "queue")?;
    p.tab("Search");
    p.query = "тест".into();
    p.rows = p.queue.clone();
    snapshot(&mut p, &c, "search")?;
    p.tab("Home");
    // Match the WPF search rules for Unicode, word order and separate loop policies.
    p.tab = "Likes".into();
    p.rows = p.queue.clone();
    p.rows[0].artist = "Ёлка ＡＢＣ".into();
    p.action("LikesQuery");
    p.type_text("abc елка");
    assert_eq!(p.display_len(), 1);
    p.key(65, true, false);
    p.type_text("другой");
    assert_eq!(p.display_len(), 0);
    p.action("ClearLikesQuery");
    assert_eq!(p.display_len(), 1);
    p.action("RepeatButton");
    assert_eq!(p.loops, [false, true]);
    p.tab("Home");
    for i in 0..15 {
        p.design = Design::load(i);
        p.settings.theme = i / 5;
        p.width = p.design.w as u32;
        p.height = p.design.h as u32;
        let target = Canvas::new(hwnd, p.width, p.height)?;
        for page in ["", "Eq", "Speed", "Theme", "Lyrics"] {
            p.popup = page.into();
            p.render(&target)?;
            if p.hits
                .iter()
                .any(|(r, _)| !r.0.is_finite() || !r.1.is_finite())
            {
                return Err(Error::from_hresult(HRESULT(-1)));
            }
        }
        p.popup.clear();
        for section in [
            "Files", "Queue", "Likes", "Daily", "Weekly", "Sets", "Search", "Wave",
        ] {
            p.tab = section.into();
            p.rows = p.queue.clone();
            p.render(&target)?;
            let r = p.row_area();
            if r.2 <= 0. || r.3 <= 0. || p.hit(r.0 + 32., r.1 + 24.) != "Row0" {
                return Err(Error::new(HRESULT(-1), format!("{} {}", section, i)));
            }
        }
        p.tab("Home");
        if i % 5 == 0 {
            snapshot(&mut p, &target, &format!("small-{i}"))?;
        }
    }
    std::fs::write("ui.log", "15 layouts x 13 panels passed")?;
    Ok(())
}
