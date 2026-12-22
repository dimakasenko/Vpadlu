//! Finite cache of fully decoded, square thumbnails. Workers own all I/O.
use rusqlite::{Connection, OpenFlags, Result, params};
use std::{path::Path, time::Duration};

const BYTES: usize = (super::SIDE * super::SIDE * 4) as usize;
const MAX_IMAGES: i64 = 1024;

pub(super) fn read(path: &Path, key: &str) -> Option<Vec<u8>> {
    let db = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY).ok()?;
    db.busy_timeout(Duration::from_millis(150)).ok()?;
    db.query_row(
        "SELECT pixels FROM thumbnails WHERE key=?1 AND length(pixels)=?2
         AND saved >= unixepoch()-2592000",
        params![key, BYTES as i64],
        |r| r.get(0),
    )
    .ok()
}

pub(super) fn write(path: &Path, key: &str, artwork: &str, pixels: &[u8]) -> Result<()> {
    let mut db = Connection::open(path)?;
    db.busy_timeout(Duration::from_millis(600))?;
    let tx = db.transaction()?;
    tx.execute_batch(
        "CREATE TABLE IF NOT EXISTS thumbnails(
            key TEXT UNIQUE NOT NULL, source TEXT NOT NULL, saved INTEGER NOT NULL, pixels BLOB NOT NULL
         );"
    )?;
    tx.execute(
        "INSERT OR REPLACE INTO thumbnails(key,source,saved,pixels) VALUES(?1,?2,unixepoch(),?3)",
        params![key, artwork, pixels],
    )?;
    tx.execute(
        "DELETE FROM thumbnails WHERE rowid <=
        (SELECT rowid FROM thumbnails ORDER BY rowid DESC LIMIT 1 OFFSET ?1)",
        [MAX_IMAGES],
    )?;
    tx.commit()
}

pub(super) fn source(path: &Path, key: &str) -> Option<String> {
    let db = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY).ok()?;
    db.busy_timeout(Duration::from_millis(150)).ok()?;
    db.query_row("SELECT source FROM thumbnails WHERE key=?1", [key], |r| {
        r.get(0)
    })
    .ok()
}

// Keep only the last 16 opened images, compressed as received from the CDN.
pub(super) fn large(path: &Path, key: &str) -> Option<Vec<u8>> {
    let db = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY).ok()?;
    db.busy_timeout(Duration::from_millis(150)).ok()?;
    db.query_row("SELECT data FROM large_covers WHERE key=?1 AND saved >= unixepoch()-2592000 AND length(data)<=4194304", [key], |r|r.get(0)).ok()
}

pub(super) fn save_large(path: &Path, key: &str, data: &[u8]) -> Result<()> {
    let mut db = Connection::open(path)?;
    db.busy_timeout(Duration::from_millis(600))?;
    let tx = db.transaction()?;
    tx.execute_batch("CREATE TABLE IF NOT EXISTS large_covers(key TEXT UNIQUE NOT NULL, saved INTEGER NOT NULL, data BLOB NOT NULL);")?;
    tx.execute(
        "INSERT OR REPLACE INTO large_covers(key,saved,data) VALUES(?1,unixepoch(),?2)",
        params![key, data],
    )?;
    tx.execute("DELETE FROM large_covers WHERE rowid <= (SELECT rowid FROM large_covers ORDER BY rowid DESC LIMIT 1 OFFSET 16)",[])?;
    tx.commit()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn survives_reopen_and_ignores_damaged_and_expired_entries() {
        let path =
            std::env::temp_dir().join(format!("vpadlu-thumbs-{}.sqlite3", std::process::id()));
        let pixels = vec![42u8; BYTES];
        write(&path, "a", "url", &pixels).unwrap();
        write(&path, "b", "url2", &[2; 4]).unwrap();
        assert_eq!(read(&path, "a").unwrap(), pixels);
        assert_eq!(source(&path, "a").as_deref(), Some("url"));
        for i in 0..17 {
            save_large(&path, &i.to_string(), &[i]).unwrap();
        }
        assert!(large(&path, "0").is_none());
        assert_eq!(large(&path, "16").unwrap(), [16]);
        // Neither the key nor the permalink can resolve over the network.
        assert_eq!(super::super::load(&path, "a", "", "").unwrap(), pixels);
        assert!(read(&path, "b").is_none());
        Connection::open(&path)
            .unwrap()
            .execute("UPDATE thumbnails SET saved=0", [])
            .unwrap();
        assert!(read(&path, "a").is_none());
        std::fs::remove_file(path).unwrap();
    }
}
