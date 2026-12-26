//! WebView2 is only created on demand. We keep the music, library and
//! temporary lyrics profiles separate. COM callbacks only enqueue messages.
use serde_json::Value;
use std::{cell::RefCell, path::Path, rc::Rc};
use webview2_com::{Microsoft::Web::WebView2::Win32::*, *};
use windows::{
    Win32::Foundation::{HWND, RECT},
    core::*,
};

pub const LIKE: &str = include_str!(concat!(env!("OUT_DIR"), "/LikeControl.js"));
pub const CARDS: &str = include_str!(concat!(env!("OUT_DIR"), "/Cards.js"));
pub const LINES: &str = include_str!(concat!(env!("OUT_DIR"), "/Lines.js"));
pub const LIST: &str = include_str!(concat!(env!("OUT_DIR"), "/ReadList.js"));
pub const SCROLL: &str = include_str!(concat!(env!("OUT_DIR"), "/ScrollDown.js"));
pub const HOST: &str = "player.napovtore.example";
const TEMPLATE: &str = include_str!(concat!(env!("OUT_DIR"), "/Template.js"));
const BOOST: &str = include_str!("../../../src/SoundBoost.js");
pub fn encode(v: &str) -> String {
    url::form_urlencoded::byte_serialize(v.as_bytes())
        .collect::<String>()
        .replace('+', "%20")
}

struct View {
    controller: ICoreWebView2Controller,
    web: ICoreWebView2,
}
impl Drop for View {
    fn drop(&mut self) {
        unsafe {
            let _ = self.controller.Close();
        }
    }
}
#[derive(Default)]
struct State {
    view: Option<View>,
    messages: Vec<(u64, Value)>,
    failure: bool,
    installing_audio: bool,
}
#[derive(Default)]
pub struct Browser {
    inner: Option<Rc<RefCell<State>>>,
    pending: Option<String>,
    generation: u64,
    pub target: String,
    clear: bool,
}
impl Browser {
    pub fn close(&mut self) {
        *self = Self::default();
    }
    pub fn open(
        &mut self,
        hwnd: HWND,
        dir: &Path,
        url: String,
        widget: bool,
    ) -> windows::core::Result<()> {
        self.generation += 1;
        self.target = url.clone();
        let lyrics = url.starts_with("https://genius.com/");
        self.pending = Some(url);
        if self.inner.is_some() {
            if !lyrics {
                self.visible(true)
            }
            return Ok(());
        }
        let state = Rc::new(RefCell::new(State::default()));
        self.inner = Some(state.clone());
        let weak = Rc::downgrade(&state);
        let folder = HSTRING::from(dir.as_os_str());
        let assets = dir.join("Widget");
        if widget {
            std::fs::create_dir_all(&assets)?;
            let page=TEMPLATE.replace("field(s.publisher_metadata?.artist)||field(s.user?.username)","field(s.user?.username)||field(s.publisher_metadata?.artist),s.artwork_url||s.user?.avatar_url||'',s.user?.permalink||''").replace("src=\"https://w.soundcloud.com/player/?url=TRACK_URL","data-src=\"https://w.soundcloud.com/player/?url=TRACK_URL")
                .replace("const w=SC.Widget(frame)", "frame.src=frame.dataset.src.replace('TRACK_URL',location.hash.substring(1));const w=SC.Widget(frame)");
            std::fs::write(assets.join("index.html"), page)?;
        }
        let env_cb =
            CreateCoreWebView2EnvironmentCompletedHandler::create(Box::new(move |result, env| {
                let Some(state) = weak.upgrade() else {
                    return Ok(());
                };
                let Some(env) = env.filter(|_| result.is_ok()) else {
                    state.borrow_mut().failure = true;
                    return Ok(());
                };
                let resource_env = env.clone();
                let controller_cb = CreateCoreWebView2ControllerCompletedHandler::create(Box::new(
                    move |result, controller| {
                        let Some(state) = weak.upgrade() else {
                            return Ok(());
                        };
                        let Some(controller) = controller.filter(|_| result.is_ok()) else {
                            state.borrow_mut().failure = true;
                            return Ok(());
                        };
                        state.borrow_mut().failure = true;
                        unsafe {
                            controller.SetBounds(RECT {
                                left: -1600,
                                top: 0,
                                right: -300,
                                bottom: 900,
                            })?;
                            controller.SetIsVisible(!lyrics)?;
                            let web = controller.CoreWebView2()?;
                            if widget || lyrics {
                                web.cast::<ICoreWebView2_8>()?.SetIsMuted(true)?;
                            }
                            if lyrics {
                                for resource in [
                                    COREWEBVIEW2_WEB_RESOURCE_CONTEXT_IMAGE,
                                    COREWEBVIEW2_WEB_RESOURCE_CONTEXT_MEDIA,
                                    COREWEBVIEW2_WEB_RESOURCE_CONTEXT_FONT,
                                ] {
                                    web.AddWebResourceRequestedFilter(w!("*"), resource)?;
                                }
                                let mut token = 0;
                                web.add_WebResourceRequested(
                                    &WebResourceRequestedEventHandler::create(Box::new(
                                        move |_, args| {
                                            if let Some(args) = args {
                                                let response = resource_env
                                                    .CreateWebResourceResponse(
                                                        None,
                                                        204,
                                                        w!("No Content"),
                                                        w!(""),
                                                    )?;
                                                args.SetResponse(&response)?;
                                            }
                                            Ok(())
                                        },
                                    )),
                                    &mut token,
                                )?;
                            }
                            let mut block = 0;
                            web.add_NewWindowRequested(
                                &NewWindowRequestedEventHandler::create(Box::new(|_, args| {
                                    if let Some(args) = args {
                                        args.SetHandled(true)?;
                                    }
                                    Ok(())
                                })),
                                &mut block,
                            )?;
                            let settings = web.Settings()?;
                            settings.SetAreDevToolsEnabled(false)?;
                            settings.SetAreDefaultContextMenusEnabled(false)?;
                            if widget {
                                let v3: ICoreWebView2_3 = web.cast()?;
                                v3.SetVirtualHostNameToFolderMapping(
                                    &HSTRING::from(HOST),
                                    &HSTRING::from(assets.as_os_str()),
                                    COREWEBVIEW2_HOST_RESOURCE_ACCESS_KIND_DENY,
                                )?;
                                // Navigation must wait for the audio hook to be registered
                                // in the new widget, including after a quick track change.
                                state.borrow_mut().installing_audio = true;
                                let audio_state = weak.clone();
                                web.AddScriptToExecuteOnDocumentCreated(
                                    &HSTRING::from(BOOST),
                                    &AddScriptToExecuteOnDocumentCreatedCompletedHandler::create(
                                        Box::new(move |result, _| {
                                            if let Some(state) = audio_state.upgrade() {
                                                let mut state = state.borrow_mut();
                                                state.installing_audio = false;
                                                state.failure |= result.is_err();
                                            }
                                            Ok(())
                                        }),
                                    ),
                                )?;
                                let mut token = 0;
                                web.add_WebMessageReceived(
                                    &WebMessageReceivedEventHandler::create(Box::new(
                                        move |_, args| {
                                            if let (Some(a), Some(state)) = (args, weak.upgrade()) {
                                                let mut source = PWSTR::null();
                                                a.Source(&mut source)?;
                                                let origin =
                                                    CoTaskMemPWSTR::from(source).to_string();
                                                let mut data = PWSTR::null();
                                                a.WebMessageAsJson(&mut data)?;
                                                let raw = CoTaskMemPWSTR::from(data).to_string();
                                                if origin.starts_with(
                                                    "https://player.napovtore.example/index.html#",
                                                ) && let Ok(v) =
                                                    serde_json::from_str::<Value>(&raw)
                                                {
                                                    state
                                                        .borrow_mut()
                                                        .messages
                                                        .push((0, serde_json::json!([origin, v])));
                                                }
                                            }
                                            Ok(())
                                        },
                                    )),
                                    &mut token,
                                )?;
                            }
                            state.borrow_mut().view = Some(View { controller, web });
                            state.borrow_mut().failure = false;
                        }
                        Ok(())
                    },
                ));
                let creating = unsafe {
                    if lyrics {
                        let private: ICoreWebView2Environment10 = env.cast()?;
                        let options = private.CreateCoreWebView2ControllerOptions()?;
                        options.SetProfileName(w!("Genius"))?;
                        options.SetIsInPrivateModeEnabled(true)?;
                        private.CreateCoreWebView2ControllerWithOptions(
                            hwnd,
                            &options,
                            &controller_cb,
                        )
                    } else {
                        env.CreateCoreWebView2Controller(hwnd, &controller_cb)
                    }
                };
                if creating.is_err() {
                    state.borrow_mut().failure = true;
                }
                Ok(())
            }));
        let options: ICoreWebView2EnvironmentOptions =
            CoreWebView2EnvironmentOptions::default().into();
        unsafe {
            if widget {
                options.SetAdditionalBrowserArguments(w!(
                    "--autoplay-policy=no-user-gesture-required"
                ))?;
            }
            CreateCoreWebView2EnvironmentWithOptions(PCWSTR::null(), &folder, &options, &env_cb)
        }
    }
    pub fn login_bounds(&self, bounds: RECT) {
        if let Some(state) = &self.inner
            && let Some(view) = &state.borrow().view
        {
            unsafe {
                let _ = view.controller.SetBounds(bounds);
            }
        }
    }
    pub fn forget(&mut self, hwnd: HWND, dir: &Path) -> windows::core::Result<()> {
        self.close();
        self.open(hwnd, dir, "about:blank".into(), false)?;
        self.clear = true;
        Ok(())
    }
    #[cfg(test)]
    pub fn queue_widget_message(&mut self, message: Value) {
        let state = self.inner.get_or_insert_with(Default::default);
        state
            .borrow_mut()
            .messages
            .push((0, serde_json::json!([self.target, message])));
    }
    pub fn tick(&mut self) -> Vec<Value> {
        let Some(inner) = &self.inner else {
            return vec![];
        };
        let mut state = inner.borrow_mut();
        if state.failure {
            drop(state);
            self.close();
            return vec![Value::String("WebView2 error".into())];
        }
        if !state.installing_audio
            && let Some(view) = &state.view
            && let Some(url) = self.pending.take()
        {
            if self.clear {
                self.clear = false;
                let sender = Rc::downgrade(inner);
                let generation = self.generation;
                let handler = ClearBrowsingDataCompletedHandler::create(Box::new(move |result| {
                    if let Some(s) = sender.upgrade() {
                        s.borrow_mut().messages.push((
                            generation,
                            Value::String(
                                if result.is_ok() {
                                    "cleared"
                                } else {
                                    "clear failed"
                                }
                                .into(),
                            ),
                        ))
                    }
                    Ok(())
                }));
                if unsafe {
                    view.web
                        .cast::<ICoreWebView2_13>()
                        .and_then(|v| v.Profile())
                        .and_then(|p| p.cast::<ICoreWebView2Profile2>())
                        .and_then(|p| p.ClearBrowsingDataAll(&handler))
                }
                .is_err()
                {
                    return vec![Value::String("clear failed".into())];
                }
            }
            let _ = unsafe { view.web.Navigate(&HSTRING::from(url)) };
        }
        std::mem::take(&mut state.messages)
            .into_iter()
            .filter_map(|(id, v)| {
                if id == 0 {
                    (v[0].as_str() == Some(self.target.as_str())).then(|| v[1].clone())
                } else if id == self.generation {
                    Some(v)
                } else {
                    None
                }
            })
            .collect()
    }
    pub fn eval(&self, js: &str) {
        if let Some(inner) = &self.inner
            && self.pending.is_none()
            && let Some(view) = &inner.borrow().view
        {
            let weak = Rc::downgrade(inner);
            let id = self.generation;
            let cb = ExecuteScriptCompletedHandler::create(Box::new(move |_, s| {
                if let Some(state) = weak.upgrade()
                    && let Ok(v) = serde_json::from_str::<Value>(&s)
                {
                    state.borrow_mut().messages.push((id, v));
                }
                Ok(())
            }));
            let _ = unsafe { view.web.ExecuteScript(&HSTRING::from(js), &cb) };
        }
    }
    pub fn visible(&self, visible: bool) {
        if let Some(inner) = &self.inner
            && let Some(view) = &inner.borrow().view
        {
            let _ = unsafe { view.controller.SetIsVisible(visible) };
        }
    }
    pub fn muted(&self, muted: bool) {
        if let Some(inner) = &self.inner
            && let Some(view) = &inner.borrow().view
            && let Ok(v) = view.web.cast::<ICoreWebView2_8>()
        {
            let _ = unsafe { v.SetIsMuted(muted) };
        }
    }
    pub fn post(&self, obj: Value) {
        if let Some(inner) = &self.inner
            && let Some(view) = &inner.borrow().view
        {
            let _ = unsafe {
                view.web
                    .PostWebMessageAsJson(&HSTRING::from(obj.to_string()))
            };
        }
    }
}
