use serde::{Deserialize, Serialize};

// Slider position is intentionally nonlinear below 10%. Percentages in saved
// profiles, the Windows controls and the renderer always use the physical level.
pub fn position(p: f64) -> f64 {
    if p <= 0.1 {
        p * 100.
    } else if p <= 1. {
        10. + (p - 0.1) * 10.
    } else if p <= 10. {
        19. + (p - 1.)
    } else if p <= 100. {
        28. + (p - 10.) / 2.
    } else {
        73. + (p - 100.) / 5.
    }
}

pub fn percent(x: f64) -> f64 {
    let level = if x <= 10. {
        x / 100.
    } else if x <= 19. {
        0.1 + (x - 10.) / 10.
    } else if x <= 28. {
        1. + (x - 19.)
    } else if x <= 73. {
        10. + (x - 28.) * 2.
    } else {
        100. + (x - 73.) * 5.
    };
    (level * 100.).round_ties_even() / 100.
}

#[unsafe(no_mangle)]
extern "C" fn vp_position(level: f64) -> f64 {
    position(level)
}
#[unsafe(no_mangle)]
extern "C" fn vp_percent(x: f64) -> f64 {
    percent(x)
}
#[unsafe(no_mangle)]
pub extern "C" fn vp_step(x: f64, direction: i32) -> f64 {
    let level = percent(x);
    let step = direction.signum() as f64;
    if direction == 0 {
        x
    } else if level < 10. || (level == 10. && direction < 0) {
        (x.round_ties_even() + step).max(0.)
    } else {
        position((level + step * 5.).max(10.))
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub struct Appearance<'a> {
    pub theme: u8,
    pub color: &'a str,
    pub grain: [u8; 3],
    pub glow: [u8; 3],
}

fn levels(line: Option<&str>, mut defaults: [u8; 3]) -> [u8; 3] {
    for (value, field) in defaults.iter_mut().zip(line.unwrap_or_default().split(',')) {
        if let Ok(n) = field.trim().parse::<u8>()
            && n <= 100
        {
            *value = n;
        }
    }
    defaults
}

pub fn appearance(text: &str) -> Appearance<'_> {
    let mut lines = text.lines();
    let theme = match lines.next() {
        Some("Classic" | "Modern") => 1,
        Some("Mono") => 2,
        _ => 0,
    };
    Appearance {
        theme,
        color: lines.next().unwrap_or_default(),
        grain: levels(lines.next(), [0, 50, 50]),
        glow: levels(lines.next(), [50; 3]),
    }
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "PascalCase", default)]
pub struct Equalizer {
    pub preset: String,
    pub enabled: bool,
    pub custom: [f64; 11],
    pub space: i32,
}

impl Default for Equalizer {
    fn default() -> Self {
        Self {
            preset: "FLAT".into(),
            enabled: true,
            custom: [0.; 11],
            space: 60,
        }
    }
}

pub fn equalizer(bytes: &[u8]) -> Option<Equalizer> {
    let mut eq: Equalizer = serde_json::from_slice(bytes).ok()?;
    // Keep saved custom bands and power state when retiring ELECTRONIC.
    if eq.preset == "ELECTRONIC" {
        eq.preset = "FLAT".into();
    }
    eq.space = eq.space.clamp(0, 100);
    for db in &mut eq.custom {
        if !db.is_finite() || db.abs() > 12. {
            return None;
        }
        *db = (*db * 2.).round_ties_even() / 2.;
    }
    Some(eq)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_volume_scale_and_steps() {
        for i in 0..=30000 {
            let p = f64::from(i) / 100.;
            assert_eq!(percent(position(p)), p);
        }
        assert_eq!(percent(vp_step(position(10.), -1)), 9.);
        assert_eq!(percent(vp_step(position(10.), 1)), 15.);
        assert_eq!(percent(vp_step(0., 1)), 0.01);
    }
    #[test]
    fn settings_survive_legacy_formats() {
        let a = appearance("Classic\r\n#F00\r\n1,200,40\r\n");
        assert_eq!(a.theme, 1);
        assert_eq!(a.grain, [1, 50, 40]);
        assert_eq!(a.glow, [50, 50, 50]);
        let eq = equalizer(br#"{"Custom":[0.25,0.75,-1.25,0,0,0,0,0,0,0,0]}"#).unwrap();
        assert_eq!(eq.custom[..3], [0., 1., -1.]);
        assert_eq!(eq.space, 60);
        let old = equalizer(
            br#"{"Preset":"ELECTRONIC","Enabled":false,"Custom":[2,0,0,0,0,0,0,0,0,0,0]}"#,
        )
        .unwrap();
        assert_eq!(old.preset, "FLAT");
        assert!(!old.enabled);
        assert_eq!(old.custom[0], 2.);
        let saved = equalizer(br#"{"Preset":"SURROUND","Space":73}"#).unwrap();
        assert_eq!(saved.space, 73);
        assert_eq!(equalizer(br#"{"Space":110}"#).unwrap().space, 100);
        assert_eq!(equalizer(br#"{"Space":-1}"#).unwrap().space, 0);
        assert!(equalizer(br#"{"Custom":[0,1]}"#).is_none());
    }
}
