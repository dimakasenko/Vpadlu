// The same policy handles window controls, keyboard shortcuts, the Windows
// transport and end-of-stream. Nonnegative results are indices in the current
// queue. Negative results are commands executed by the dispatcher.
use std::slice;
const STOP: i32 = -1;
const RESTART: i32 = -2;
const REPLAY: i32 = -3;
const REFILL: i32 = -4;

pub fn select(
    current: i32,
    len: i32,
    step: i32,
    repeat: bool,
    station: bool,
    blocked: &[u8],
) -> i32 {
    if !(-1..=1).contains(&step) || len < 0 {
        return STOP;
    }
    let finished = step == 0;
    if finished && repeat {
        return REPLAY;
    }
    if len == 0 || current >= len {
        return STOP;
    }
    let by = if step < 0 { -1 } else { 1 };
    let mut next = current.max(-1) + by;
    if !station {
        if finished && next >= len {
            return STOP;
        }
        return next.rem_euclid(len);
    }
    while (0..len).contains(&next) && blocked.get(next as usize) == Some(&1) {
        next += by;
    }
    if next < 0 {
        RESTART
    } else if next >= len {
        REFILL
    } else {
        next
    }
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_next(
    current: i32,
    len: i32,
    step: i32,
    repeat: i32,
    station: i32,
    blocked: *const u8,
) -> i32 {
    let blocked = if blocked.is_null() || len <= 0 {
        &[][..]
    } else {
        unsafe { slice::from_raw_parts(blocked, len as usize) }
    };
    select(current, len, step, repeat != 0, station != 0, blocked)
}

#[unsafe(no_mangle)]
extern "C" fn vp_rating(seconds: f64, finished: i32, skipped: i32) -> i32 {
    if finished != 0 {
        2
    } else if seconds >= 45. {
        1
    } else if skipped != 0 && seconds < 25. {
        -1
    } else {
        0
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_manual_navigation_wraps() {
        assert_eq!(select(2, 3, 0, false, false, &[]), STOP);
        assert_eq!(select(2, 3, 1, false, false, &[]), 0);
        assert_eq!(select(0, 3, -1, false, false, &[]), 2);
        assert_eq!(select(1, 3, 0, true, false, &[]), REPLAY);
        assert_eq!(select(1, 3, 1, true, false, &[]), 2);
        assert_eq!(select(0, 0, 1, false, false, &[]), STOP);
    }

    #[test]
    fn station_skips_blocks_in_both_directions() {
        let flags = [0, 1, 1, 0, 1];
        assert_eq!(select(0, 5, 0, false, true, &flags), 3);
        assert_eq!(select(3, 5, -1, false, true, &flags), 0);
        assert_eq!(select(3, 5, 1, false, true, &flags), REFILL);
        assert_eq!(select(0, 5, -1, false, true, &flags), RESTART);
        assert_eq!(select(3, 5, 0, true, true, &flags), REPLAY);
    }

    #[test]
    fn listen_boundaries() {
        assert_eq!(vp_rating(24.99, 0, 1), -1);
        assert_eq!(vp_rating(25., 0, 1), 0);
        assert_eq!(vp_rating(45., 0, 1), 1);
        assert_eq!(vp_rating(2., 1, 0), 2);
    }
}
