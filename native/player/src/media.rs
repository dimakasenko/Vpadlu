//! Windows delivers media key callbacks on arbitrary threads. Apply them
//! on the player thread just like keyboard and pointer commands.
use crate::model::Player;
use std::sync::mpsc::{Receiver, channel};
use windows::{
    Foundation::{TimeSpan, TypedEventHandler},
    Media::*,
    Win32::{Foundation::HWND, System::WinRT::ISystemMediaTransportControlsInterop},
    core::*,
};

enum Request {
    Button(SystemMediaTransportControlsButton),
    Seek(f64),
}
pub struct Media {
    control: SystemMediaTransportControls,
    buttons: i64,
    position: i64,
    rx: Receiver<Request>,
    previous: String,
    last_time: i64,
    previous_state: Option<MediaPlaybackStatus>,
}
impl Media {
    pub fn new(window: HWND) -> Result<Self> {
        let interop = windows::core::factory::<
            SystemMediaTransportControls,
            ISystemMediaTransportControlsInterop,
        >()?;
        let control: SystemMediaTransportControls = unsafe { interop.GetForWindow(window)? };
        control.SetIsPlayEnabled(true)?;
        control.SetIsPauseEnabled(true)?;
        control.SetIsNextEnabled(true)?;
        control.SetIsPreviousEnabled(true)?;
        control.SetIsStopEnabled(true)?;
        let (send, rx) = channel();
        let other = send.clone();
        let buttons = control.ButtonPressed(&TypedEventHandler::<
            SystemMediaTransportControls,
            SystemMediaTransportControlsButtonPressedEventArgs,
        >::new(move |_, args| {
            if let Some(args) = args.as_ref() {
                let _ = send.send(Request::Button(args.Button()?));
            }
            Ok(())
        }))?;
        let position =
            control.PlaybackPositionChangeRequested(&TypedEventHandler::<
                SystemMediaTransportControls,
                PlaybackPositionChangeRequestedEventArgs,
            >::new(move |_, args| {
                if let Some(args) = args.as_ref() {
                    let _ = other.send(Request::Seek(
                        args.RequestedPlaybackPosition()?.Duration as f64 / 10_000_000.,
                    ));
                }
                Ok(())
            }))?;
        Ok(Self {
            control,
            buttons,
            position,
            rx,
            previous: String::new(),
            last_time: -2000,
            previous_state: None,
        })
    }
    pub fn update(&mut self, player: &mut Player) -> Result<()> {
        use SystemMediaTransportControlsButton as B;
        while let Ok(command) = self.rx.try_recv() {
            match command {
                Request::Seek(s) => player.seek(s),
                Request::Button(button) => match button {
                    B::Play if !player.play => player.toggle(),
                    B::Pause if player.play => player.toggle(),
                    B::Next => player.step(1),
                    B::Previous => player.step(-1),
                    B::Stop => {
                        if player.play {
                            player.toggle()
                        }
                        player.seek(0.)
                    }
                    _ => {}
                },
            }
        }
        let Some(song) = player.song() else {
            return Ok(());
        };
        let changed = song.link != self.previous;
        let status = if !player.ready {
            MediaPlaybackStatus::Changing
        } else if player.play {
            MediaPlaybackStatus::Playing
        } else if player.elapsed >= player.length {
            MediaPlaybackStatus::Stopped
        } else {
            MediaPlaybackStatus::Paused
        };
        if changed || Some(status) != self.previous_state {
            self.control.SetIsEnabled(true)?;
            self.control.SetPlaybackStatus(status)?;
            let info = self.control.DisplayUpdater()?;
            info.SetType(MediaPlaybackType::Music)?;
            let music = info.MusicProperties()?;
            music.SetTitle(&HSTRING::from(&song.name))?;
            music.SetArtist(&HSTRING::from(if song.local() { "" } else { &song.artist }))?;
            if let Some(url) = crate::covers::validate(&song.artwork) {
                if let Ok(uri) = windows::Foundation::Uri::CreateUri(&HSTRING::from(url.as_str()))
                    && let Ok(art) =
                        windows::Storage::Streams::RandomAccessStreamReference::CreateFromUri(&uri)
                {
                    let _ = info.SetThumbnail(&art);
                }
            } else {
                let _ = info.SetThumbnail(None);
            }
            info.Update()?;
            self.previous.clone_from(&song.link);
            self.previous_state = Some(status);
            self.last_time = -2000;
        }
        if player.now() - self.last_time >= 1000 && player.ready {
            self.last_time = player.now();
            self.control.SetPlaybackRate(player.speed)?;
            let time = |s: f64| TimeSpan {
                Duration: (s * 10_000_000.) as i64,
            };
            let timeline = SystemMediaTransportControlsTimelineProperties::new()?;
            timeline.SetStartTime(time(0.))?;
            timeline.SetMinSeekTime(time(0.))?;
            timeline.SetEndTime(time(player.length))?;
            timeline.SetMaxSeekTime(time(player.length))?;
            timeline.SetPosition(time(player.elapsed.clamp(0., player.length)))?;
            self.control.UpdateTimelineProperties(&timeline)?;
        }
        Ok(())
    }
}
impl Drop for Media {
    fn drop(&mut self) {
        let _ = self.control.RemoveButtonPressed(self.buttons);
        let _ = self
            .control
            .RemovePlaybackPositionChangeRequested(self.position);
        let _ = self.control.SetIsEnabled(false);
    }
}
