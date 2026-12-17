use std::{
    ffi::OsString,
    fs::{self, OpenOptions},
    io::{self, Write},
    os::windows::ffi::OsStringExt,
    path::Path,
    slice,
    sync::atomic::{AtomicU64, Ordering},
};

// Write a sibling file, then replace the old version in a single rename.
// create_new prevents following a stale temporary file or colliding with a
// second player. The caller retains its mutex for read/merge/write operations.
pub fn save(path: &Path, content: &[u8]) -> io::Result<()> {
    static NEXT: AtomicU64 = AtomicU64::new(0);
    let parent = path.parent().ok_or(io::ErrorKind::InvalidInput)?;
    fs::create_dir_all(parent)?;
    for _ in 0..16 {
        let n = NEXT.fetch_add(1, Ordering::Relaxed);
        let temp = parent.join(format!(".vpadlu-{}-{n}.tmp", std::process::id()));
        let mut file = match OpenOptions::new().create_new(true).write(true).open(&temp) {
            Ok(f) => f,
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        };
        let result = file.write_all(content).and_then(|_| file.flush());
        drop(file);
        let result = result.and_then(|_| fs::rename(&temp, path));
        if result.is_err() {
            let _ = fs::remove_file(&temp);
        }
        return result;
    }
    Err(io::ErrorKind::AlreadyExists.into())
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_save(path: *const u16, len: i32, data: *const u8, size: i32) -> i32 {
    if path.is_null() || len <= 0 || size < 0 || (size > 0 && data.is_null()) {
        return 87;
    }
    let name = OsString::from_wide(unsafe { slice::from_raw_parts(path, len as usize) });
    let bytes = if size == 0 {
        &[]
    } else {
        unsafe { slice::from_raw_parts(data, size as usize) }
    };
    match save(Path::new(&name), bytes) {
        Ok(()) => 0,
        Err(e) => e.raw_os_error().unwrap_or(1),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::os::windows::fs::OpenOptionsExt;
    #[test]
    fn locked_destination_survives_failed_replacement() {
        let dir = std::env::temp_dir().join(format!(
            "vpadlu-test-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir(&dir).unwrap();
        let path = dir.join("Тест.json");
        save(&path, b"first").unwrap();
        let lock = OpenOptions::new()
            .read(true)
            .share_mode(0)
            .open(&path)
            .unwrap();
        assert!(save(&path, b"second").is_err());
        drop(lock);
        assert_eq!(fs::read(&path).unwrap(), b"first");
        assert_eq!(fs::read_dir(&dir).unwrap().count(), 1);
        save(&path, b"second").unwrap();
        assert_eq!(fs::read(&path).unwrap(), b"second");
        fs::remove_file(path).unwrap();
        fs::remove_dir(dir).unwrap();
    }
}
