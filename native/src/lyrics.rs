use serde::{Deserialize, Serialize};

#[derive(Serialize, Clone)]
#[serde(rename_all = "PascalCase")]
pub struct Word {
    pub at: i64,
    pub offset: usize,
    pub length: usize,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub struct Line {
    pub at: i64,
    pub text: String,
    pub words: Vec<Word>,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub struct Lyrics {
    pub offset: i32,
    pub lines: Vec<Line>,
}

fn stamp(tag: &str) -> Option<i64> {
    let (minutes, rest) = tag.split_once(':')?;
    let (seconds, fraction) = match rest.split_once(['.', ',', ':']) {
        Some((_, "")) => return None,
        Some(pair) => pair,
        None => (rest, ""),
    };
    if minutes.len() > 4
        || seconds.len() > 2
        || fraction.len() > 3
        || ![minutes, seconds, fraction]
            .iter()
            .all(|s| s.bytes().all(|b| b.is_ascii_digit()))
    {
        return None;
    }
    let m = minutes.parse::<i64>().ok()?;
    let s = seconds.parse::<i64>().ok()?;
    if s >= 60 {
        return None;
    }
    let ms = fraction.parse::<i64>().unwrap_or(0) * 10_i64.pow(3 - fraction.len() as u32);
    Some(60000 * m + 1000 * s + ms)
}

// Keep invalid or literal tags in the displayed text. Limit each lookahead
// to the longest timestamp so repeated opening brackets remain linear.
fn tags(row: &str, open: char, close: char) -> impl Iterator<Item = (usize, usize, i64)> + '_ {
    row.match_indices(open).filter_map(move |(start, _)| {
        let tail = &row[start + 1..];
        let end = tail.bytes().take(12).position(|b| b == close as u8)?;
        Some((start, start + end + 2, stamp(&tail[..end])?))
    })
}

fn inline(body: &str, start: i64) -> (String, Vec<Word>) {
    if tags(body, '<', '>').next().is_none() {
        return (body.to_owned(), vec![]);
    }
    let mut text = String::new();
    let mut words = Vec::new();
    let mut pos = 0;
    let mut at = start;
    let mut units = 0;
    // Offsets are UTF-16 code units, as used by WPF (including surrogate pairs).
    for (begin, end, next) in tags(body, '<', '>').chain([(body.len(), body.len(), 0)]) {
        let fragment = &body[pos..begin];
        let trimmed = fragment.trim();
        if !trimmed.is_empty() {
            let leading = &fragment[..fragment.len() - fragment.trim_start().len()];
            words.push(Word {
                at,
                offset: units + leading.encode_utf16().count(),
                length: trimmed.encode_utf16().count(),
            });
        }
        units += fragment.encode_utf16().count();
        text.push_str(fragment);
        pos = end;
        at = next;
    }
    (text, words)
}

pub fn parse(input: &str) -> Option<Lyrics> {
    if input.encode_utf16().count() > 150000 {
        return None;
    }
    let mut timed = Vec::new();
    let mut plain = Vec::new();
    let mut offset = 0;
    for row in input.lines().map(str::trim).filter(|s| !s.is_empty()) {
        if row.encode_utf16().count() > 2500 {
            return None;
        }
        if let Some((key, value)) = row
            .strip_prefix('[')
            .and_then(|s| s.strip_suffix(']'))
            .and_then(|s| s.split_once(':'))
            && key.eq_ignore_ascii_case("offset")
            && let Ok(n) = value.parse::<i32>()
        {
            offset = n.clamp(-60000, 60000);
            continue;
        }
        let mut stamps = Vec::new();
        let mut body = String::new();
        let mut pos = 0;
        for (begin, end, at) in tags(row, '[', ']') {
            if stamps.len() == 50 || timed.len() + stamps.len() >= 2000 {
                return None;
            }
            body.push_str(&row[pos..begin]);
            pos = end;
            stamps.push(at);
        }
        if stamps.is_empty() {
            let metadata = row
                .strip_prefix('[')
                .and_then(|s| s.split_once(':'))
                .is_some_and(|(key, _)| {
                    ["ar", "ti", "al", "by", "length", "re", "ve"]
                        .iter()
                        .any(|k| key.eq_ignore_ascii_case(k))
                });
            if !metadata && timed.is_empty() && plain.len() <= 2000 {
                plain.push(Line {
                    at: -1,
                    text: row.to_owned(),
                    words: vec![],
                });
            }
            continue;
        }
        body.push_str(&row[pos..]);
        let (text, words) = inline(body.trim(), stamps[0]);
        if text.is_empty() {
            continue;
        }
        for &at in &stamps {
            let mut shifted = words.clone();
            for w in &mut shifted {
                w.at += at - stamps[0];
            }
            timed.push(Line {
                at,
                text: text.clone(),
                words: shifted,
            });
        }
    }
    let lines = if timed.is_empty() {
        plain
    } else {
        timed.sort_by_key(|l| l.at);
        timed
    };
    if lines.is_empty() || lines.len() > 2000 {
        None
    } else {
        Some(Lyrics { offset, lines })
    }
}

// Names have already been normalized with the same .NET Unicode rules
// as the rest of the library. Do not copy song texts into ranking requests.
#[derive(Deserialize)]
struct Hit {
    artist: String,
    title: String,
    duration: f64,
    timed: bool,
}
#[derive(Deserialize)]
pub(super) struct Search {
    artist: String,
    title: String,
    duration: f64,
    hits: Vec<Hit>,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Ranking {
    order: Vec<usize>,
    pick: Option<usize>,
    has_timed: bool,
}

fn contains_name(haystack: &str, needle: &str) -> bool {
    format!(" {haystack} ").contains(&format!(" {needle} "))
}

pub(super) fn rank(q: Search) -> Ranking {
    let mut scores = Vec::with_capacity(q.hits.len());
    let mut has_timed = false;
    let mut exact = None;
    let mut close = None;
    let mut ambiguous = false;
    let allow_repost = q.duration > 0.0 && q.title.encode_utf16().count() >= 8;
    for (i, h) in q.hits.iter().enumerate() {
        let title = !q.title.is_empty()
            && (q.title == h.title
                || h.title
                    .strip_prefix(&h.artist)
                    .and_then(|s| s.strip_prefix(' '))
                    == Some(q.title.as_str()));
        let gap = (h.duration - q.duration).abs();
        let duration =
            q.duration <= 0.0 || h.duration <= 0.0 || gap <= 4.0_f64.max(q.duration * 0.025);
        let matches = title
            && duration
            && !q.artist.is_empty()
            && !h.artist.is_empty()
            && (q.artist == h.artist
                || contains_name(&h.artist, &q.artist)
                || contains_name(&q.artist, &h.artist));
        if matches {
            exact.get_or_insert(i);
            has_timed |= h.timed;
        }
        if allow_repost && title && h.duration > 0.0 && gap <= 1.5 {
            let first = *close.get_or_insert(i);
            ambiguous |= q.hits[first].artist != h.artist;
        }
        scores.push((i, (!matches, !title, !h.timed), gap));
    }
    scores.sort_by(|a, b| a.1.cmp(&b.1).then_with(|| a.2.total_cmp(&b.2)));
    Ranking {
        order: scores.into_iter().map(|x| x.0).collect(),
        pick: exact.or(close.filter(|_| !ambiguous)),
        has_timed,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn word_offsets_and_repeats() {
        let x =
            parse("[offset:-250]\n[ar:test]\n[00:04][00:01.25]<00:04>🎧  <00:05.001>мир\nplain")
                .unwrap();
        assert_eq!(x.offset, -250);
        assert_eq!(x.lines.len(), 2);
        assert_eq!(x.lines[0].at, 1250);
        let w = &x.lines[0].words[1];
        assert_eq!((w.offset, w.length, w.at), (4, 3, 2251));
        assert_eq!(x.lines[1].words[0].length, 2);
    }
    #[test]
    fn plain_invalid_and_limits() {
        let x = parse("[ar:skip]\n[Chorus]\n[02:60]test\n").unwrap();
        assert_eq!(x.lines[1].at, -1);
        assert!(parse("[ti:test]").is_none());
        assert!(parse(&"x".repeat(2501)).is_none());
        assert!(parse(&"[00:01]a\n".repeat(2001)).is_none());
        assert_eq!(stamp("1234:56,789"), Some(74096789));
    }
}
