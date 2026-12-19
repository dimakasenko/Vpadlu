use super::*;
use std::sync::mpsc::channel;

fn player() -> Player {
    let mut p = Player::new(HWND::default(), Profile::default(), 1190, 838, false);
    p.queue.push(Arc::new(Track {
        name: "Signal".into(),
        artist: "Test".into(),
        link: "https://soundcloud.com/test/signal".into(),
        ..Default::default()
    }));
    p.index = Some(0);
    p.ready = true;
    p.play = true;
    p.lyrics.prefetch_at = 4000;
    p
}

#[test]
fn prefetch_waits_for_playback_and_panel_reuses_plain_lyrics() {
    let mut p = player();
    let link = p.queue[0].link.clone();
    p.lyric_cache.insert(link, "First line\nSecond line".into());
    p.elapsed = 2.;
    p.lyric_tick(10000);
    assert!(p.lyrics.data.is_none());
    p.elapsed = 5.;
    p.lyric_tick(3999);
    assert!(p.lyrics.data.is_none());
    p.lyric_tick(4000);
    assert!(p.lyrics.data.is_some());
    p.popup("Lyrics");
    assert_eq!(p.lyrics.data.as_ref().unwrap().lines[0].text, "First line");
    assert!(p.lyrics.browser.target.is_empty() && p.lyrics.job.is_none());
}

#[test]
fn first_plain_response_stops_genius_and_is_cached() {
    let mut p = player();
    let (sender, rx) = channel();
    p.lyrics.stage = LyricStage::Lookup;
    p.lyrics.deadline = 30000;
    p.lyrics.job = Some(rx);
    p.popup("Lyrics");
    assert!(p.lyrics.job.is_some());
    p.lyrics.stage = LyricStage::Search;
    p.lyrics.browser.target = "https://genius.com/search".into();
    sender.send(Some("First line\nSecond line".into())).unwrap();
    p.lyric_tick(100);
    assert!(p.lyrics.browser.target.is_empty() && p.lyrics.data.is_some());
    assert_eq!(p.lyric_cache[&p.queue[0].link], "First line\nSecond line");
}

#[test]
fn missing_prefetch_never_opens_a_hidden_browser() {
    let mut p = player();
    let (sender, rx) = channel();
    p.lyrics.stage = LyricStage::Lookup;
    p.lyrics.job = Some(rx);
    sender.send(None).unwrap();
    p.lyric_tick(50000);
    assert!(p.lyrics.stage == LyricStage::AwaitPanel && p.lyrics.browser.target.is_empty());
    p.lyrics.stage = LyricStage::Page;
    p.lyrics.deadline = 50100;
    p.lyrics.browser.target = "https://genius.com/test-lyrics".into();
    p.popup = "Lyrics".into();
    Arc::make_mut(&mut p.queue[0]).artist.clear(); // No network fallback in the test.
    p.lyric_tick(50101);
    assert!(p.lyrics.stage == LyricStage::Done && p.lyrics.browser.target.is_empty());
}

#[test]
fn switching_tracks_drops_the_old_receiver() {
    let mut p = player();
    let (sender, rx) = channel();
    p.lyrics.stage = LyricStage::Lookup;
    p.lyrics.job = Some(rx);
    // A non-existent local file keeps this test independent of audio devices and the network.
    p.queue.push(Arc::new(Track {
        link: "missing-for-lyric-test.wav".into(),
        ..Default::default()
    }));
    p.start_song(1);
    assert!(sender.send(Some("Old song".into())).is_err());
    assert!(p.lyrics.data.is_none() && p.lyric_cache.is_empty());
}
