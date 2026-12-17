//! The artist header, album navigation and search share the existing frame, dock and palette.
use crate::{
    model::{Player, artists::Artist},
    paint::{Canvas, Rect},
};
type Hits = Vec<(Rect, String)>;
fn inset(r: Rect, d: f32) -> Rect {
    Rect(r.0 + d, r.1 + d, r.2 - 2. * d, r.3 - 2. * d)
}
fn wrap(text: &str, width: f32) -> Vec<String> {
    let mut out = vec![];
    for paragraph in text.lines() {
        let mut line = String::new();
        let mut size = 0.;
        for word in paragraph.split_whitespace() {
            let estimate = word.chars().count() as f32 * 7.7;
            if !line.is_empty() && size + estimate > width {
                out.push(std::mem::take(&mut line));
                size = 0.;
            }
            if !line.is_empty() {
                line.push(' ')
            }
            line.push_str(word);
            size += estimate + 5.;
        }
        out.push(line)
    }
    out
}
impl Player {
    fn artist_button(
        &self,
        c: &Canvas,
        h: &mut Hits,
        r: Rect,
        id: &str,
        label: &str,
        active: bool,
    ) {
        let accent = self.color("Accent");
        c.rect(
            r,
            if active {
                accent
            } else if self.hover == id {
                self.color("Selected")
            } else {
                self.color("Panel")
            },
        );
        if !active {
            c.rim(
                inset(r, 0.5),
                if self.hover == id {
                    accent
                } else {
                    self.color("Line")
                },
                1.,
            )
        }
        c.text(
            inset(r, 2.),
            label,
            "Segoe UI",
            if r.2 < 117. { 11. } else { 12. },
            700,
            if active {
                self.color("PlayInk")
            } else {
                self.color("Text")
            },
            2,
        );
        h.push((r, id.into()));
    }
    fn portrait(&self, c: &Canvas, a: &Artist, r: Rect) {
        let accent = self.color("Accent");
        c.rect(r, self.color("Tile"));
        if !c.cover(&a.avatar, r) {
            let t = a
                .name
                .trim()
                .chars()
                .take(1)
                .collect::<String>()
                .to_uppercase();
            c.text(r, &t, "Segoe UI", r.3 * 0.52, 700, accent, 2);
        }
        let k = if r.2 > 80. { 12. } else { 6. };
        for (x, y, u, v) in [
            (r.0, r.1, 1., 1.),
            (r.right(), r.1, -1., 1.),
            (r.0, r.bottom(), 1., -1.),
            (r.right(), r.bottom(), -1., -1.),
        ] {
            c.line((x, y), (x + k * u, y), accent, 2.);
            c.line((x, y), (x, y + k * v), accent, 2.);
        }
    }
    pub fn artist_area(&self) -> Rect {
        let r = self.design.bounds("QueueList", "BrowserArea");
        let offset = if r.3 < 470. { 152. } else { 184. };
        Rect(r.0, r.1 + offset, r.2, r.3 - offset)
    }
    pub fn draw_profile(&self, c: &Canvas, h: &mut Hits) {
        let r = self.design.bounds("QueueList", "BrowserArea");
        let list = self.artist_area();
        let tight = r.3 < 470.;
        let small = r.2 < 880.;
        let panel = Rect(r.0, r.1, r.2, list.1 - r.1 - 52.);
        let a = &self.artists.profile;
        let (accent, text, quiet, line, positive) = (
            self.color("Accent"),
            self.color("Text"),
            self.color("Quiet"),
            self.color("Line"),
            self.color("Positive"),
        );
        // Keep only the real window controls and playback controls from the base scene.
        h.retain(|(rect, _)| rect.1 < 45. || rect.1 >= r.bottom());
        c.rect(r, self.color("Ground"));
        c.rect(panel, self.color("Panel"));
        c.rim(inset(panel, 0.5), line, 1.);
        c.rect(Rect(panel.0, panel.1, 3., panel.3), accent);
        let side = panel.3 - 22.;
        self.portrait(c, a, Rect(r.0 + 14., r.1 + 11., side, side));
        let x = r.0 + side + 32.;
        let right = r.right() - 14.;
        let stats_width = if small { 234. } else { 321. };
        let title_width = right - x - stats_width - 16.;
        let y = r.1 + if tight { 8. } else { 13. };
        for i in 0..5 {
            let u = x + 3. + 8. * i as f32;
            c.line((u, y + 12.), (u + 6., y + 4.), accent, 3.);
        }
        c.text(
            Rect(x + 52., y, title_width - 52., 16.),
            "アーティスト   /   ARTIST PROFILE",
            "Segoe UI",
            11.,
            700,
            accent,
            0,
        );
        c.text(
            Rect(x, y + 17., title_width, if tight { 33. } else { 43. }),
            &a.name,
            "Segoe UI",
            if tight { 24. } else { 31. },
            700,
            text,
            0,
        );
        let tag = if a.location.is_empty() {
            format!("@{}", a.handle)
        } else {
            format!("@{}    /    {}", a.handle, a.location)
        };
        let name = Rect(x, y + if tight { 53. } else { 60. }, title_width, 21.);
        c.label(
            name,
            &tag,
            13.,
            if self.hover == "ArtistCloud" {
                accent
            } else {
                quiet
            },
        );
        h.push((name, "ArtistCloud".into()));
        let mut stats = vec![];
        for (n, title) in [
            (&a.followers, "ПОДПИСЧИКИ"),
            (&a.following, "ПОДПИСКИ"),
            (&a.tracks, "ТРЕКИ"),
        ] {
            if !n.is_empty() {
                stats.push((n, title))
            }
        }
        if !stats.is_empty() {
            let width = stats_width / stats.len() as f32;
            for (i, (n, t)) in stats.into_iter().enumerate() {
                let left = right - stats_width + i as f32 * width;
                c.rect(Rect(left, y + 4., 1., 44.), line);
                c.text(
                    Rect(left + 1., y, width - 2., 28.),
                    n,
                    "Segoe UI",
                    if small { 14. } else { 18. },
                    700,
                    positive,
                    2,
                );
                c.text(
                    Rect(left + 1., y + 27., width - 2., 16.),
                    t,
                    "Segoe UI",
                    if small { 9. } else { 10. },
                    600,
                    quiet,
                    2,
                );
            }
        }
        let by = panel.bottom() - if tight { 37. } else { 43. };
        let available = stats_width - 6.;
        let back = available * 0.42;
        self.artist_button(
            c,
            h,
            Rect(right - stats_width, by, back, 28.),
            "ArtistBack",
            "‹  НАЗАД",
            false,
        );
        self.artist_button(
            c,
            h,
            Rect(right - available + back, by, available - back, 28.),
            "ArtistCloud",
            "SOUNDCLOUD  ↗",
            false,
        );
        if !tight {
            let line = a.bio.lines().find(|t| !t.trim().is_empty()).unwrap_or("");
            c.label(
                Rect(x, panel.bottom() - 38., title_width, 23.),
                line,
                12.,
                quiet,
            );
        }
        let y = list.1 - 44.;
        let play = self.artists.album.is_some() || self.artists.section < 2;
        let button = if small { 92. } else { 123. };
        let width = r.2 - if play { button + 8. } else { 0. };
        if let Some(album) = &self.artists.album {
            self.artist_button(
                c,
                h,
                Rect(r.0, y, 108., 34.),
                "ArtistBack",
                "‹  К СПИСКУ",
                false,
            );
            c.text(
                Rect(r.0 + 122., y, width - 130., 34.),
                &album.name,
                "Segoe UI",
                17.,
                650,
                text,
                0,
            );
        } else {
            let w = (width - 16.) / 5.;
            for (i, label) in [
                "ПОПУЛЯРНЫЕ",
                "ВСЕ ТРЕКИ",
                "АЛЬБОМЫ",
                "ПЛЕЙЛИСТЫ",
                "ОБ АРТИСТЕ",
            ]
            .into_iter()
            .enumerate()
            {
                self.artist_button(
                    c,
                    h,
                    Rect(r.0 + (w + 4.) * i as f32, y, w, 34.),
                    &format!("Section{i}"),
                    label,
                    self.artists.section == i,
                )
            }
        }
        if play && !self.rows.is_empty() {
            self.artist_button(
                c,
                h,
                Rect(r.right() - button, y, button, 34.),
                "PlayAll",
                "▶   ИГРАТЬ",
                true,
            );
        }
        if self.artists.info() {
            self.draw_artist_info(c, h, list)
        } else if self.rows.is_empty() {
            c.text(
                Rect(list.0, list.1 + 12., list.2, 34.),
                if self.loading {
                    "読込中    /    ЗАГРУЗКА"
                } else {
                    "В ЭТОМ РАЗДЕЛЕ НЕТ ЗАПИСЕЙ"
                },
                "Segoe UI",
                13.,
                600,
                quiet,
                2,
            );
            if !self.loading {
                self.artist_button(
                    c,
                    h,
                    Rect(list.0 + list.2 / 2. - 65., list.1 + 54., 130., 31.),
                    "ArtistRetry",
                    "ОБНОВИТЬ",
                    false,
                );
            }
        }
    }
    fn info_lines(&self, r: Rect) -> Vec<String> {
        let a = &self.artists.profile;
        let w = if a.links.is_empty() {
            r.2 - 32.
        } else {
            r.2 * 0.6 - 32.
        };
        wrap(&a.bio, w)
    }
    pub fn info_max(&self) -> usize {
        let r = self.artist_area();
        let n = self
            .info_lines(r)
            .len()
            .max(self.artists.profile.links.len() * 2);
        n.saturating_sub(((r.3 - 34.) / 21.).floor().max(1.) as usize)
    }
    fn draw_artist_info(&self, c: &Canvas, h: &mut Hits, r: Rect) {
        let a = &self.artists.profile;
        let width = if a.links.is_empty() { r.2 } else { r.2 * 0.6 };
        let offset = self.artists.info_offset.min(self.info_max());
        let accent = self.color("Accent");
        let quiet = self.color("Quiet");
        c.clip(r);
        let lines = self.info_lines(r);
        c.label(
            Rect(r.0 + 8., r.1, width - 16., 28.),
            "紹介   /   ОБ АРТИСТЕ",
            12.,
            accent,
        );
        if lines.is_empty() {
            c.label(
                Rect(r.0 + 8., r.1 + 33., width - 16., 27.),
                "Описание не указано",
                13.,
                quiet,
            )
        }
        for (i, line) in lines.iter().skip(offset).enumerate() {
            let y = r.1 + 34. + i as f32 * 21.;
            if y >= r.bottom() {
                break;
            }
            c.label(
                Rect(r.0 + 8., y, width - 22., 21.),
                line,
                14.,
                self.color("Text"),
            );
        }
        if !a.links.is_empty() {
            let x = r.0 + width;
            c.rect(Rect(x - 6., r.1 + 4., 1., r.3), self.color("Line"));
            c.label(
                Rect(x + 8., r.1, r.2 - width - 16., 28.),
                "リンク   /   ССЫЛКИ",
                12.,
                accent,
            );
            for (i, l) in a.links.iter().enumerate() {
                let y = r.1 + 34. + (2. * i as f32 - offset as f32) * 21.;
                if y + 38. <= r.1 + 34. || y >= r.bottom() {
                    continue;
                }
                let b = Rect(x + 8., y, r.2 - width - 12., 38.);
                let host = url::Url::parse(&l.url)
                    .ok()
                    .and_then(|u| u.host_str().map(str::to_string))
                    .unwrap_or_default();
                if y < r.1 + 34. {
                    continue;
                }
                c.label(
                    Rect(b.0, y, b.2 - 30., 20.),
                    &l.name,
                    14.,
                    self.color("Text"),
                );
                c.label(Rect(b.0, y + 20., b.2 - 30., 16.), &host, 11., quiet);
                c.label(Rect(b.right() - 21., y, 20., 38.), "↗", 17., accent);
                h.push((
                    Rect(b.0, y, b.2, b.3.min(r.bottom() - y)),
                    format!("External{i}"),
                ));
            }
        }
        c.pop()
    }
    pub fn people_panel(&self, c: &Canvas, h: &mut Hits) {
        let r = self.design.bounds("SearchList", "LibraryArea");
        let s = &self.artists;
        c.rect(r, self.color("Ground"));
        let accent = self.color("Accent");
        let quiet = self.color("Quiet");
        let x = r.0 + if r.2 < 880. { 164. } else { 203. };
        let y = r.1 - 53.;
        self.artist_button(
            c,
            h,
            Rect(x, y, 112., 31.),
            "ShowTracks",
            "楽曲  /  ТРЕКИ",
            !s.all,
        );
        self.artist_button(
            c,
            h,
            Rect(x + 116., y, 140., 31.),
            "ShowPeople",
            "歌手  /  АРТИСТЫ",
            s.all,
        );
        if s.all || self.rows.is_empty() {
            h.retain(|(_, id)| id != "PlayAll");
            c.rect(
                self.design.bounds("SearchList", "PlayAll"),
                self.color("Ground"),
            );
        }
        if s.all {
            for (i, (idx, a)) in s
                .list
                .iter()
                .enumerate()
                .skip(s.offset)
                .take((r.3 / 58.).floor() as usize)
                .enumerate()
            {
                let b = Rect(r.0, r.1 + i as f32 * 58., r.2, 58.);
                self.portrait(c, a, Rect(b.0 + 9., b.1 + 7., 44., 44.));
                c.text(
                    Rect(b.0 + 70., b.1 + 5., b.2 - 268., 25.),
                    &a.name,
                    "Segoe UI",
                    15.,
                    650,
                    self.color("Text"),
                    0,
                );
                c.label(
                    Rect(b.0 + 70., b.1 + 29., b.2 - 268., 21.),
                    &format!("@{}", a.handle),
                    12.,
                    quiet,
                );
                c.text(
                    Rect(b.right() - 215., b.1, 167., b.3),
                    &a.followers,
                    "Segoe UI",
                    13.,
                    600,
                    quiet,
                    1,
                );
                c.label(Rect(b.right() - 31., b.1, 25., b.3), "›", 22., accent);
                c.rect(Rect(b.0, b.bottom() - 1., b.2, 1.), self.color("Divider"));
                h.push((b, format!("Person{idx}")));
            }
        } else {
            let n = if r.2 < 820. { 2 } else { 3 };
            let w = (r.2 - (n - 1) as f32 * 8.) / n as f32;
            for (i, a) in s.list.iter().take(n).enumerate() {
                let b = Rect(r.0 + i as f32 * (w + 8.), r.1, w, 68.);
                c.rect(b, self.color("Panel"));
                c.rim(inset(b, 0.5), self.color("Line"), 1.);
                self.portrait(c, a, Rect(b.0 + 9., b.1 + 9., 50., 50.));
                c.text(
                    Rect(b.0 + 74., b.1 + 10., w - 114., 25.),
                    &a.name,
                    "Segoe UI",
                    15.,
                    700,
                    self.color("Text"),
                    0,
                );
                c.label(
                    Rect(b.0 + 74., b.1 + 35., w - 114., 22.),
                    &format!("@{}", a.handle),
                    12.,
                    quiet,
                );
                c.label(Rect(b.right() - 31., b.1, 24., b.3), "›", 24., accent);
                h.push((b, format!("Person{i}")));
            }
        }
        if s.list.is_empty() {
            c.label(
                Rect(r.0 + 12., r.1, r.2 - 24., 58.),
                "アーティスト   /   ПОИСК АРТИСТОВ…",
                13.,
                quiet,
            )
        }
    }
}
