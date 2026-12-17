use serde_json::Value;
use std::slice;

// Pass timestamps in UTC seconds. Time zone formatting and all localized
// strings belong to the view. Forecast values are two independent percentages.
#[repr(C)]
pub struct Report {
    pub time: i64,
    pub first: i32,
    pub second: i32,
}

pub fn conditions(root: &Value, now: i64) -> Option<Report> {
    let current = root.get("current")?;
    let time = current.get("time")?.as_i64()?;
    let degrees = current.get("temperature_2m")?.as_f64()?;
    if !(-80.0..=65.0).contains(&degrees) || !(now - 5400..=now + 900).contains(&time) {
        return None;
    }
    let code = current
        .get("weather_code")
        .and_then(Value::as_i64)
        .and_then(|n| i32::try_from(n).ok())
        .unwrap_or(-1);
    Some(Report {
        time,
        first: degrees.round() as i32,
        second: code,
    })
}

pub fn chances(root: &Value, now: i64) -> Option<Report> {
    // ICON labels an accumulation by the end of the observation hour.
    let time = (now / 3600 + 1) * 3600;
    let hourly = root.get("hourly")?.as_object()?;
    let index = hourly
        .get("time")?
        .as_array()?
        .iter()
        .position(|v| v.as_i64() == Some(time))?;
    let mut valid = 0;
    let mut rain = 0;
    let mut snow = 0;
    let amount = |v: &Value| v.get(index)?.as_f64().filter(|n| *n >= 0.);
    for (name, values) in hourly {
        if name != "rain" && !name.starts_with("rain_member") {
            continue;
        }
        let Some(mm) = amount(values) else {
            continue;
        };
        let Some(cm) = hourly
            .get(&format!("snowfall{}", &name[4..]))
            .and_then(amount)
        else {
            continue;
        };
        valid += 1;
        rain += i32::from(mm >= 0.1);
        snow += i32::from(cm >= 0.07);
    }
    if valid < 20 {
        return None;
    }
    let percent = |n: i32| (100 * n + valid / 2) / valid;
    Some(Report {
        time,
        first: percent(snow),
        second: percent(rain),
    })
}

#[unsafe(no_mangle)]
unsafe extern "C" fn vp_weather(
    data: *const u8,
    len: i32,
    now: i64,
    forecast: i32,
    output: *mut Report,
) -> i32 {
    if data.is_null()
        || output.is_null()
        || len <= 0
        || len > 128 * 1024
        || !(0..=253402300799).contains(&now)
    {
        return 0;
    }
    let bytes = unsafe { slice::from_raw_parts(data, len as usize) };
    let Ok(root) = serde_json::from_slice::<Value>(bytes) else {
        return 0;
    };
    let report = if forecast != 0 {
        chances(&root, now)
    } else {
        conditions(&root, now)
    };
    let Some(report) = report else {
        return 0;
    };
    unsafe {
        *output = report;
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn report_expires_and_rounds() {
        let v =
            serde_json::json!({"current":{"time":20000,"weather_code":71,"temperature_2m":-5.5}});
        let c = conditions(&v, 20000).unwrap();
        assert_eq!((c.first, c.second), (-6, 71));
        assert!(conditions(&v, 26000).is_none());
    }
    #[test]
    fn incomplete_member_pairs_are_ignored() {
        let mut v = serde_json::json!({"hourly":{"time":[7200]}});
        for i in 0..20 {
            v["hourly"][format!("rain_member{i}")] = serde_json::json!([0.1]);
            v["hourly"][format!("snowfall_member{i}")] = serde_json::json!([0.07]);
        }
        let c = chances(&v, 4900).unwrap();
        assert_eq!((c.first, c.second), (100, 100));
        v["hourly"]["rain_member19"] = serde_json::json!([null]);
        assert!(chances(&v, 4900).is_none());
    }
}
