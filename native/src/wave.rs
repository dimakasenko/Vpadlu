use serde::Deserialize;
use std::collections::{HashMap, HashSet};

// IDs have meaning only for one request. The WPF side keeps the actual
// SongItems, including bindings and pending changes to likes.
#[derive(Deserialize)]
pub(super) struct Batch {
    history: Vec<(i32, i32)>,
    previous: Vec<i32>,
    pool: Vec<(i32, i32)>, // (artist, normalized artist + title)
    limit: usize,
    seed: u64,
}

// SplitMix64 for independent, repeatable draws from a per-batch random seed.
fn draw(seed: &mut u64) -> f64 {
    *seed = seed.wrapping_add(0x9e3779b97f4a7c15);
    let mut z = *seed;
    z = (z ^ (z >> 30)).wrapping_mul(0xbf58476d1ce4e5b9);
    z = (z ^ (z >> 27)).wrapping_mul(0x94d049bb133111eb);
    ((z ^ (z >> 31)) >> 11) as f64 / (1_u64 << 53) as f64
}

pub(super) fn select(mut batch: Batch) -> Vec<usize> {
    let mut ratings = HashMap::new();
    for (artist, rating) in batch.history.into_iter().take(60) {
        *ratings.entry(artist).or_insert(0_i64) += i64::from(rating);
    }
    let weights: Vec<_> = batch
        .pool
        .iter()
        .map(|(artist, _)| {
            let rating = ratings
                .get(artist)
                .copied()
                .unwrap_or_default()
                .clamp(-3, 3);
            1.7_f64.powi(rating as i32)
        })
        .collect();
    let mut used = HashSet::new();
    let mut result = Vec::new();
    for _ in 0..batch.limit.min(batch.pool.len()) {
        let previous = &batch.previous[batch.previous.len().saturating_sub(4)..];
        let mut best = None;
        let mut max = -1.0;
        for (i, (artist, title)) in batch.pool.iter().enumerate() {
            if used.contains(title) {
                continue;
            }
            let penalty = if previous.contains(artist) {
                0.025
            } else {
                1.0
            };
            let score = draw(&mut batch.seed) * weights[i] * penalty;
            if score > max {
                max = score;
                best = Some(i);
            }
        }
        let Some(i) = best else { break };
        let (artist, title) = batch.pool[i];
        used.insert(title);
        batch.previous.push(artist);
        result.push(i);
    }
    result
}

#[derive(Deserialize)]
pub(super) struct Station {
    history: Vec<(usize, i32)>,
    roots: Vec<usize>,
    blocked: HashSet<usize>,
    reserve: Vec<usize>,
    seed: u64,
}

pub(super) fn station(mut s: Station) -> Option<usize> {
    let mut seen = s.blocked;
    seen.extend(s.history.iter().filter(|e| e.1 < 0).map(|e| e.0));
    let favorites = s.history.iter().filter(|e| e.1 > 0).map(|e| e.0).take(15);
    let recent = s.history.iter().filter(|e| e.1 == 0).map(|e| e.0).take(5);
    let mut choices: Vec<usize> = favorites
        .chain(s.roots)
        .chain(recent)
        .filter(|&id| seen.insert(id))
        .collect();
    if choices.is_empty() {
        choices.extend(s.reserve.into_iter().filter(|&id| seen.insert(id)));
    }
    if choices.is_empty() {
        return None;
    }
    if draw(&mut s.seed) < 2.0 / 3.0
        && let Some(&(id, _)) = s.history.iter().find(|e| e.1 > 0 && choices.contains(&e.0))
    {
        return Some(id);
    }
    choices
        .get((draw(&mut s.seed) * choices.len() as f64) as usize)
        .copied()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn station_avoids_skips_and_exhausted_roots() {
        let mut s = Station {
            history: vec![(0, -1), (1, 2)],
            roots: vec![0, 1, 2],
            blocked: HashSet::from([1]),
            reserve: vec![3],
            seed: 1,
        };
        assert_eq!(station(s), Some(2));
        s = Station {
            history: vec![(0, -1)],
            roots: vec![0, 1],
            blocked: HashSet::from([1]),
            reserve: vec![3],
            seed: 1,
        };
        assert_eq!(station(s), Some(3));
    }

    #[test]
    fn prefer_favorites_avoid_repeats() {
        let mut favorite = 0;
        for seed in 0..100 {
            let b = Batch {
                history: vec![(1, 3), (2, 3), (3, -3)],
                previous: vec![2],
                pool: vec![(1, 10), (2, 20), (3, 30), (1, 10)],
                limit: 8,
                seed,
            };
            let rows = select(b);
            assert_eq!(rows.len(), 3);
            assert!(rows.contains(&1) && rows.contains(&2));
            if [0, 3].contains(&rows[0]) {
                favorite += 1;
            }
        }
        assert!(favorite > 90);
    }
}
