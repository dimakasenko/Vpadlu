use memchr::memmem::Finder;
use std::slice;

// UTF-8 titles and artists are normalized once in the host, using its Unicode
// tables. Each end offset marks an independent track, with no sentinel bytes.
fn filter(text: &[u8], ends: &[i32], query: &str, output: &mut [i32]) -> Option<usize> {
    let words: Vec<_> = query
        .split_whitespace()
        .map(|w| Finder::new(w.as_bytes()))
        .collect();
    let mut start = 0;
    let mut count = 0;
    for (i, &end) in ends.iter().enumerate() {
        let row = text.get(start..end as usize)?;
        if words.iter().all(|w| w.find(row).is_some()) {
            output[count] = i as i32;
            count += 1;
        }
        start = end as usize;
    }
    Some(count)
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_likes(
    text: *const u8,
    len: i32,
    ends: *const i32,
    rows: i32,
    query: *const u8,
    size: i32,
    output: *mut i32,
) -> i32 {
    if len <= 0
        || rows <= 0
        || size <= 0
        || text.is_null()
        || ends.is_null()
        || query.is_null()
        || output.is_null()
    {
        return -1;
    }
    let text = unsafe { slice::from_raw_parts(text, len as usize) };
    let ends = unsafe { slice::from_raw_parts(ends, rows as usize) };
    let query = unsafe { slice::from_raw_parts(query, size as usize) };
    let output = unsafe { slice::from_raw_parts_mut(output, rows as usize) };
    let Ok(query) = std::str::from_utf8(query) else {
        return -1;
    };
    filter(text, ends, query, output).map_or(-1, |n| n as i32)
}

// A WebView snapshot can change several times while the page is loading.
// Borrow unescaped strings from the incoming JSON, keep the first occurrence
// of each track and pack a projection for the UI. No input pointer escapes.
#[derive(serde::Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Track<'a> {
    #[serde(borrow)]
    link: std::borrow::Cow<'a, str>,
    #[serde(borrow)]
    name: std::borrow::Cow<'a, str>,
    #[serde(borrow, default)]
    artist: std::borrow::Cow<'a, str>,
    #[serde(borrow, default)]
    artwork: std::borrow::Cow<'a, str>,
    #[serde(default)]
    is_playlist: bool,
    #[serde(default)]
    is_liked: bool,
}

pub(super) fn page(input: &[u8]) -> Option<Vec<u8>> {
    let tracks: Vec<Track<'_>> = serde_json::from_slice(input).ok()?;
    let mut seen = std::collections::HashSet::with_capacity(tracks.len());
    // u32 count, one byte hasArtwork. Rows contain flags and four UTF-8 fields,
    // each prefixed with its byte count. The caller still validates all URIs.
    let mut out = vec![0; 5];
    for t in &tracks {
        if t.name.trim().is_empty()
            || !t.link.starts_with("https://soundcloud.com/")
            || !seen.insert(t.link.as_ref())
        {
            continue;
        }
        out[4] |= u8::from(!t.artwork.is_empty());
        out.push(u8::from(t.is_playlist) | (u8::from(t.is_liked) << 1));
        for value in [&t.link, &t.name, &t.artist, &t.artwork] {
            out.extend_from_slice(&u32::try_from(value.len()).ok()?.to_le_bytes());
            out.extend_from_slice(value.as_bytes());
        }
    }
    out[..4].copy_from_slice(&u32::try_from(seen.len()).ok()?.to_le_bytes());
    Some(out)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn stable_unique_projection() {
        let data = br#"[
            {"Name":"A","Link":"https://soundcloud.com/test/track","IsLiked":true},
            {"Name":"B","Link":"https://soundcloud.com/test/track","Artwork":"ignored"},
            {"Name":"C","Link":"https://outside.example/test/track"},
            {"Name":" ","Link":"https://soundcloud.com/test/track2"}]"#;
        let result = page(data).unwrap();
        assert_eq!(&result[..6], &[1, 0, 0, 0, 0, 2]);
        assert!(page(b"null").is_none());
    }
    #[test]
    fn all_terms_must_belong_to_one_track() {
        let mut out = [-1; 2];
        let a = "группа свет";
        let b = "вторая группа";
        let text = format!("{a}{b}");
        let ends = [a.len() as i32, text.len() as i32];
        assert_eq!(
            filter(text.as_bytes(), &ends, "свет втор", &mut out),
            Some(0)
        );
        assert_eq!(
            filter(text.as_bytes(), &ends, "груп  втор", &mut out),
            Some(1)
        );
        assert_eq!(out[0], 1);
        assert_eq!(filter(text.as_bytes(), &[5, 3], "x", &mut out), None);
    }
}
