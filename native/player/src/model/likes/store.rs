//! Per-profile cache. Connections and SQLite page caches live only for a
//! read or checkpoint. Writes happen in one transaction on the save worker.
use super::{Snapshot, Song, Track, valid};
use rusqlite::{Connection, OpenFlags, Result, params};
use std::path::Path;

fn reader(path: &Path) -> Result<Connection> {
    let db = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY)?;
    db.busy_timeout(std::time::Duration::from_millis(40))?;
    Ok(db)
}

pub(super) fn last_sync(path: &Path) -> Option<i64> {
    reader(path)
        .ok()?
        .query_row("SELECT synced FROM state WHERE id = 1", [], |row| {
            row.get(0)
        })
        .ok()
}

fn tracks(db: &Connection, limit: i64) -> Result<Vec<Song>> {
    let mut statement = db.prepare(
        "SELECT link, name, artist, artwork, playlist, liked FROM tracks
         WHERE ?1 < 0 OR playlist = 0 ORDER BY pos LIMIT ?1",
    )?;
    let rows = statement.query_map([limit], |row| {
        Ok(Song::new(Track {
            link: row.get(0)?,
            name: row.get(1)?,
            artist: row.get(2)?,
            artwork: row.get(3)?,
            is_playlist: row.get(4)?,
            is_liked: row.get(5)?,
        }))
    })?;
    rows.collect()
}

pub(super) fn seeds(path: &Path) -> Result<Vec<Song>> {
    let mut songs = tracks(&reader(path)?, 80)?;
    songs.retain(valid);
    Ok(songs)
}

pub(super) fn load(path: &Path) -> Result<Snapshot> {
    let mut db = reader(path)?;
    let tx = db.transaction()?;
    let (complete_at, synced) = tx.query_row(
        "SELECT complete_at, synced FROM state WHERE id = 1",
        [],
        |row| Ok((row.get(0)?, row.get(1)?)),
    )?;
    let songs = tracks(&tx, -1)?;
    tx.commit()?;
    Ok(Snapshot {
        complete_at,
        synced,
        tracks: songs,
    })
}

pub(super) fn save(path: &Path, snapshot: &Snapshot) -> Result<()> {
    let mut db = Connection::open(path)?;
    db.busy_timeout(std::time::Duration::from_millis(500))?;
    db.pragma_update(None, "cache_size", -512)?;
    let tx = db.transaction()?;
    tx.execute_batch(
        "CREATE TABLE IF NOT EXISTS state (
            id INTEGER PRIMARY KEY CHECK(id=1), complete_at INTEGER NOT NULL, synced INTEGER NOT NULL
         );
         CREATE TABLE IF NOT EXISTS tracks (
            pos INTEGER PRIMARY KEY, link TEXT NOT NULL, name TEXT NOT NULL,
            artist TEXT NOT NULL, artwork TEXT NOT NULL, playlist INTEGER NOT NULL, liked INTEGER NOT NULL
         );"
    )?;
    {
        // Keep stable positions untouched during incremental page checkpoints.
        let mut write = tx.prepare(
            "INSERT INTO tracks(pos,link,name,artist,artwork,playlist,liked)
             VALUES(?1,?2,?3,?4,?5,?6,?7)
             ON CONFLICT(pos) DO UPDATE SET
             (link,name,artist,artwork,playlist,liked)=(?2,?3,?4,?5,?6,?7)
             WHERE (link,name,artist,artwork,playlist,liked)<>(?2,?3,?4,?5,?6,?7)",
        )?;
        for (n, song) in snapshot.tracks.iter().enumerate() {
            write.execute(params![
                n as i64,
                song.link,
                song.name,
                song.artist,
                song.artwork,
                song.is_playlist,
                song.is_liked
            ])?;
        }
    }
    tx.execute(
        "DELETE FROM tracks WHERE pos >= ?1",
        [snapshot.tracks.len() as i64],
    )?;
    tx.execute(
        "INSERT OR REPLACE INTO state(id,complete_at,synced) VALUES(1,?1,?2)",
        params![snapshot.complete_at, snapshot.synced],
    )?;
    tx.commit()
}
