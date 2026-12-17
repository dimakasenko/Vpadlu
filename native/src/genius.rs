//! Public search cards have no reliable duration. Require both names and
//! reject a tie between different songs instead of guessing from page order.
use serde::Deserialize;

#[derive(Deserialize)]
struct Card {
    artist: String,
    title: String,
}

#[derive(Deserialize)]
pub(super) struct Query {
    artist: String,
    title: String,
    hits: Vec<Card>,
}

fn normalized(name: &str) -> String {
    name.split(|c: char| !c.is_alphanumeric())
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
        .to_lowercase()
        .replace('ё', "е")
}

// Russian names often include an English translation or transliteration.
// Keep version labels so e.g. a slowed mix cannot match the original.
fn score(wanted: &str, name: &str) -> Option<u8> {
    if wanted == normalized(name) {
        return Some(0);
    }
    let (main, alias) = name.trim().strip_suffix(')')?.rsplit_once('(')?;
    let cyrillic = |s: &str| s.chars().any(|c| ('\u{0400}'..='\u{04ff}').contains(&c));
    if cyrillic(main) == cyrillic(alias) {
        return None;
    }
    let alias = normalized(alias);
    if alias.split_whitespace().any(|s| {
        matches!(
            s,
            "edit"
                | "version"
                | "remix"
                | "mix"
                | "live"
                | "acoustic"
                | "cover"
                | "instrumental"
                | "slowed"
                | "sped"
                | "demo"
                | "remastered"
                | "reverb"
                | "ремикс"
                | "кавер"
        )
    }) {
        return None;
    }
    (wanted == normalized(main) || wanted == alias).then_some(1)
}

pub(super) fn pick(q: Query) -> Option<usize> {
    let artist = normalized(&q.artist);
    let title = normalized(&q.title);
    if artist.is_empty() || title.is_empty() {
        return None;
    }
    let mut best = None;
    let mut cost = u8::MAX;
    for (index, hit) in q.hits.iter().enumerate() {
        if let (Some(a), Some(t)) = (score(&artist, &hit.artist), score(&title, &hit.title)) {
            if a + t < cost {
                cost = a + t;
                best = Some(index);
            } else if a + t == cost {
                best = None;
            }
        }
    }
    best
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_alias_version_and_ambiguity() {
        let find = |hits: &[(&str, &str)]| {
            pick(Query {
                artist: "умрувмае".into(),
                title: "кара".into(),
                hits: hits
                    .iter()
                    .map(|(a, t)| Card {
                        artist: a.to_string(),
                        title: t.to_string(),
                    })
                    .collect(),
            })
        };
        let alias = ("умрувмае (umruvmae)", "Кара (punishment)");
        let exact = ("УМРУВМАЕ", "кара");
        assert_eq!(find(&[("другой", "кара"), alias]), Some(1));
        assert_eq!(find(&[alias, exact]), Some(1));
        assert_eq!(find(&[exact, exact]), None);
        assert_eq!(find(&[("умрувмае", "кара (slowed + reverb)")]), None);
        assert_eq!(find(&[("умрувмае", "кара (live)")]), None);
    }
}
