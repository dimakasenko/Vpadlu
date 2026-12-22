use crate::web::encode;
use serde_json::{Value, json};
use std::{
    sync::mpsc::{Receiver, channel},
    thread,
    time::{SystemTime, UNIX_EPOCH},
};
use windows::{Win32::Networking::WinHttp::*, core::*};

struct Internet(*mut std::ffi::c_void);
impl Internet {
    fn checked(p: *mut std::ffi::c_void) -> Option<Self> {
        if p.is_null() { None } else { Some(Self(p)) }
    }
}
impl Drop for Internet {
    fn drop(&mut self) {
        unsafe {
            let _ = WinHttpCloseHandle(self.0);
        }
    }
}
fn get(host: &str, path: &str) -> Option<Value> {
    serde_json::from_slice(&download(host, path)?).ok()
}
pub fn download(host: &str, path: &str) -> Option<Vec<u8>> {
    unsafe {
        let session = Internet::checked(WinHttpOpen(
            w!("Vpadlu/6.6.6 (github.com/dimakasenko/Vpadlu)"),
            WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
            PCWSTR::null(),
            PCWSTR::null(),
            0,
        ))?;
        WinHttpSetTimeouts(session.0, 4500, 4500, 5000, 6000).ok()?;
        let conn = Internet::checked(WinHttpConnect(session.0, &HSTRING::from(host), 443, 0))?;
        let req = Internet::checked(WinHttpOpenRequest(
            conn.0,
            w!("GET"),
            &HSTRING::from(path),
            PCWSTR::null(),
            PCWSTR::null(),
            std::ptr::null(),
            WINHTTP_FLAG_SECURE,
        ))?;
        WinHttpSendRequest(req.0, None, None, 0, 0, 0).ok()?;
        WinHttpReceiveResponse(req.0, std::ptr::null_mut()).ok()?;
        let mut bytes = Vec::new();
        let mut buf = [0u8; 16384];
        while bytes.len() < 4 * 1024 * 1024 {
            let mut n = 0;
            WinHttpReadData(req.0, buf.as_mut_ptr().cast(), buf.len() as u32, &mut n).ok()?;
            if n == 0 {
                return Some(bytes);
            }
            bytes.extend_from_slice(&buf[..n as usize]);
        }
        None
    }
}
pub fn job<T: Send + 'static>(f: impl FnOnce() -> T + Send + 'static) -> Receiver<T> {
    let (tx, rx) = channel();
    thread::spawn(move || {
        let _ = tx.send(f());
    });
    rx
}
pub fn text(v: &Value) -> &str {
    v.as_str().unwrap_or("").trim()
}
fn norm(v: &str) -> String {
    v.to_lowercase()
        .replace('ё', "е")
        .split(|c: char| !c.is_alphanumeric())
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
pub fn lrclib(artist: &str, title: &str, duration: f64) -> Option<String> {
    let entries = get(
        "lrclib.net",
        &format!(
            "/api/search?track_name={}&artist_name={}",
            encode(title),
            encode(artist)
        ),
    )?;
    let rows = entries.as_array()?;
    let hits:Vec<_>=rows.iter().map(|r|json!({"artist":norm(text(&r["artistName"])),"title":norm(text(&r["trackName"])),"duration":r["duration"].as_f64().unwrap_or_default(),"timed":!text(&r["syncedLyrics"]).is_empty()})).collect();
    let q = json!({"artist":norm(artist),"title":norm(title),"duration":duration,"hits":hits});
    let ranking: Value =
        serde_json::from_slice(&vpadlu_core::request(2, q.to_string().as_bytes())?).ok()?;
    let hit = rows.get(ranking["Pick"].as_u64()? as usize)?;
    ["syncedLyrics", "plainLyrics"]
        .iter()
        .map(|k| text(&hit[*k]))
        .find(|t| !t.is_empty())
        .map(str::to_owned)
}
pub fn ovh(artist: &str, title: &str) -> Option<String> {
    get(
        "api.lyrics.ovh",
        &format!("/v1/{}/{}", encode(artist), encode(title)),
    )?["lyrics"]
        .as_str()
        .map(str::to_string)
}
pub fn genius(artist: &str, title: &str, rows: &[Value]) -> Option<String> {
    let mut unique = std::collections::HashSet::new();
    let rows: Vec<_> = rows
        .iter()
        .filter(|row| {
            let href = text(&row["Url"]);
            href.starts_with("https://genius.com/")
                && href.ends_with("-lyrics")
                && unique.insert(href)
        })
        .collect();
    let hits: Vec<_> = rows
        .iter()
        .map(|a| json!({"artist":a["Artist"],"title":a["Title"]}))
        .collect();
    let body = json!({"artist":artist,"title":title,"hits":hits});
    let idx: usize =
        serde_json::from_slice(&vpadlu_core::request(8, body.to_string().as_bytes())?).ok()?;
    let url = text(&rows.get(idx)?["Url"]);
    let path = url.strip_prefix("https://genius.com/")?;
    (path.ends_with("-lyrics") && !path.contains(['/', '?', '#', '\\']) && url.len() < 2048)
        .then(|| url.to_owned())
}
pub fn weather() -> [String; 4] {
    let place = "latitude=55.7558&longitude=37.6173&timeformat=unixtime&timezone=Europe%2FMoscow";
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs() as i64;
    let mut fields = ["—°C".to_string(), String::new(), "—%".into(), "—%".into()];
    if let Some(r) = get(
        "api.open-meteo.com",
        &format!("/v1/forecast?{place}&current=temperature_2m,weather_code&forecast_days=1"),
    )
    .and_then(|v| vpadlu_core::conditions(&v, now))
    {
        fields[0] = format!("{}°C", r.first);
        fields[1] = match r.second {
            0 | 1 => "晴れ",
            2 | 3 => "曇り",
            45 | 48 => "霧",
            51..=55 => "霧雨",
            56 | 57 | 66 | 67 => "着氷性雨",
            61 | 63 | 80 | 81 => "雨",
            65 | 82 => "大雨",
            71 | 73 | 77 | 85 => "雪",
            75 | 86 => "大雪",
            95..=99 => "雷雨",
            _ => "",
        }
        .into();
    }
    if let Some(r) = get(
        "ensemble-api.open-meteo.com",
        &format!("/v1/ensemble?{place}&models=icon_seamless&hourly=rain,snowfall&forecast_hours=3"),
    )
    .and_then(|v| vpadlu_core::chances(&v, now))
    {
        fields[2] = format!("{}%", r.second);
        fields[3] = format!("{}%", r.first);
    }
    fields
}
