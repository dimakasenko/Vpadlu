//! Private win-x64 ABI. Pinned slices belong to the caller for one call only.
//! Opaque objects are returned to this DLL for destruction via SafeHandle.
// Safe Rust API for the standalone Windows player. The existing DLL keeps
// the same exports for the WPF reference build.
pub use audio::gain;
pub use decoder::Stream;
pub use lyrics::{Line, Lyrics, Word, parse};
pub use meter::Meter;
pub use settings::{Appearance, Equalizer, appearance, equalizer, percent, position, vp_step};
pub use spectrum::Analyzer;
pub use storage::save;
pub use surround::Surround;
pub use transport::select;
pub use weather::{Report, chances, conditions};

mod audio;
mod cloud;
mod decoder;
mod genius;
mod library;
mod lyrics;
mod meter;
mod settings;
mod spectrum;
mod storage;
mod surround;
mod transport;
mod wave;
mod weather;

use std::{panic::catch_unwind, ptr, slice};

#[unsafe(no_mangle)]
pub extern "C" fn vpadlu_abi() -> u32 {
    2
}

// Variable-size requests run off the audio path. Only return fully serialized
// results. A null pointer signals an invalid request, distinct from JSON null.
pub fn request(op: i32, input: &[u8]) -> Option<Vec<u8>> {
    match op {
        1 => serde_json::to_vec(&lyrics::parse(std::str::from_utf8(input).ok()?)).ok(),
        2 => serde_json::to_vec(&lyrics::rank(serde_json::from_slice(input).ok()?)).ok(),
        3 => serde_json::to_vec(&wave::select(serde_json::from_slice(input).ok()?)).ok(),
        4 => serde_json::to_vec(&wave::station(serde_json::from_slice(input).ok()?)).ok(),
        5 => serde_json::to_vec(&settings::appearance(std::str::from_utf8(input).ok()?)).ok(),
        6 => serde_json::to_vec(&settings::equalizer(input)).ok(),
        7 => library::page(input),
        8 => serde_json::to_vec(&genius::pick(serde_json::from_slice(input).ok()?)).ok(),
        _ => None,
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_request(op: i32, data: *const u8, len: i32, written: *mut i32) -> *mut u8 {
    if data.is_null() || len <= 0 || written.is_null() {
        return ptr::null_mut();
    }
    let input = unsafe { slice::from_raw_parts(data, len as usize) };
    let Ok(Some(bytes)) = catch_unwind(|| request(op, input)) else {
        return ptr::null_mut();
    };
    let Ok(size) = i32::try_from(bytes.len()) else {
        return ptr::null_mut();
    };
    unsafe {
        *written = size;
    }
    Box::into_raw(bytes.into_boxed_slice()).cast::<u8>()
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_release(data: *mut u8, len: i32) {
    if !data.is_null() && len > 0 {
        drop(unsafe { Box::from_raw(ptr::slice_from_raw_parts_mut(data, len as usize)) });
    }
}
