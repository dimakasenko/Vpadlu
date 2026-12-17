use std::slice;

// Numeric widget events and spectrum frames arrive continuously. Decode
// directly into the host buffer. Strings (trackInfo) stay on the metadata path.
const EVENTS: [&str; 12] = [
    "ready",
    "duration",
    "speed",
    "noSpeed",
    "eqApplied",
    "noEq",
    "play",
    "pause",
    "end",
    "position",
    "blocked",
    "noBoost",
];

fn message(json: &[u8], bands: &mut [f32; 16], value: &mut f64) -> i32 {
    if json.windows(10).any(|s| s == br#""spectrum""#) {
        let Ok(("spectrum", values)) = serde_json::from_slice::<(&str, [f32; 16])>(json) else {
            return -1;
        };
        if !values.iter().all(|n| n.is_finite()) {
            return -1;
        }
        *bands = values.map(|db| db.clamp(-200., 30.));
        return 1;
    }
    let Ok((name, number)) = serde_json::from_slice::<(&str, f64)>(json) else {
        return 0;
    };
    if !number.is_finite() || number < 0. {
        return 0;
    }
    *value = number;
    EVENTS
        .iter()
        .position(|&s| s == name)
        .map_or(0, |i| i as i32 + 2)
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_widget(
    json: *const u8,
    len: i32,
    bands: *mut [f32; 16],
    value: *mut f64,
) -> i32 {
    if json.is_null() || len <= 0 || bands.is_null() || value.is_null() {
        return 0;
    }
    let input = unsafe { slice::from_raw_parts(json, len as usize) };
    message(input, unsafe { &mut *bands }, unsafe { &mut *value })
}

// One scan per WebView navigation. All navigation, timeouts, origin checks
// and cancellation remain in the host, including during automatic pagination.
#[repr(C)]
struct Scan {
    limit: i32,
    previous: i32,
    steady: i32,
    known: i32,
    more: i32,
    search: i32,
}

impl Scan {
    fn observe(&mut self, step: i32, rows: i32, artwork: bool) -> i32 {
        if rows < 0 {
            self.limit = (self.limit + 1).min(100);
            return 0;
        }
        let scroll = self.more != 0 && rows > 0 && rows <= self.known && rows > self.previous;
        if scroll {
            self.limit = self.limit.max((step + 16).min(120));
        }
        self.steady = if rows > 0 && rows == self.previous {
            self.steady + 1
        } else {
            0
        };
        self.previous = rows;
        let threshold = if self.more != 0 {
            8
        } else if self.search != 0 {
            2
        } else {
            4
        };
        if self.steady >= threshold && (artwork || self.steady > 9) {
            return 2;
        }
        i32::from(scroll)
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_scan(state: *mut Scan, step: i32, rows: i32, artwork: i32) -> i32 {
    if state.is_null() {
        return 2;
    }
    unsafe { &mut *state }.observe(step, rows, artwork != 0)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn numeric_events() {
        let mut bands = [0.; 16];
        let mut v = 0.;
        assert_eq!(message(br#"["position",12.5]"#, &mut bands, &mut v), 11);
        assert_eq!(v, 12.5);
        assert_eq!(message(br#"["position",-1]"#, &mut bands, &mut v), 0);
        assert_eq!(message(br#"["spectrum",[1]]"#, &mut bands, &mut v), -1);
        assert_eq!(
            message(
                br#"["spectrum",[-250,50,0,0,0,0,0,0,0,0,0,0,0,0,0,0]]"#,
                &mut bands,
                &mut v
            ),
            1
        );
        assert_eq!(&bands[..2], &[-200., 30.]);
    }

    #[test]
    fn paging_waits_for_stable_page() {
        let mut state = Scan {
            limit: 24,
            previous: -1,
            steady: 0,
            known: 50,
            more: 1,
            search: 0,
        };
        assert_eq!(state.observe(0, -1, false), 0);
        assert_eq!(state.observe(10, 25, true), 1);
        assert_eq!(state.observe(11, 50, true), 1);
        assert_eq!(state.limit, 27);
        for step in 12..20 {
            assert_eq!(state.observe(step, 70, true), 0);
        }
        assert_eq!(state.observe(20, 70, true), 2);
    }
}
