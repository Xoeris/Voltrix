use std::collections::HashMap;
use std::sync::Arc;
use tokio::sync::Mutex;
use tracing::info;
use zbus::zvariant::{ObjectPath, OwnedObjectPath, OwnedValue, Value};
use zbus::{interface, ObjectServer};

use crate::compositor;
use crate::pw::PwVideoStream;

#[derive(Default)]
pub struct SessionState {
    pub handle: String,
    pub devices: u32,
    pub source_types: u32,
    pub stream: Option<Arc<PwVideoStream>>,
    pub capture_task: Option<tokio::task::JoinHandle<()>>,
}

pub type SessionMap = Arc<Mutex<HashMap<String, SessionState>>>;

pub struct PortalSession {
    handle: String,
    sessions: SessionMap,
}

#[interface(name = "org.freedesktop.impl.portal.Session")]
impl PortalSession {
    async fn close(&self) -> zbus::fdo::Result<()> {
        let mut map = self.sessions.lock().await;
        if let Some(mut st) = map.remove(&self.handle) {
            if let Some(task) = st.capture_task.take() {
                task.abort();
            }
            st.stream = None;
            if map.is_empty() {
                compositor::send_command("serpher-capture-stop");
            }
            info!(session = %self.handle, "Closed serpher portal session");
        }
        Ok(())
    }

    #[zbus(property)]
    fn version(&self) -> u32 {
        1
    }
}

pub struct ScreenCastPortal {
    pub sessions: SessionMap,
}

#[interface(name = "org.freedesktop.impl.portal.ScreenCast")]
impl ScreenCastPortal {
    #[zbus(property)]
    fn available_source_types(&self) -> u32 {
        1 // Monitor
    }

    #[zbus(property)]
    fn available_cursor_modes(&self) -> u32 {
        1 | 2 // Hidden | Embedded
    }

    #[zbus(property)]
    fn version(&self) -> u32 {
        4
    }

    async fn create_session(
        &self,
        #[zbus(object_server)] server: &ObjectServer,
        _handle: ObjectPath<'_>,
        session_handle: ObjectPath<'_>,
        _app_id: &str,
        _options: HashMap<String, OwnedValue>,
    ) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
        let key = session_handle.as_str().to_string();
        {
            let mut map = self.sessions.lock().await;
            map.entry(key.clone()).or_insert_with(|| SessionState {
                handle: key.clone(),
                ..Default::default()
            });
        }
        let _ = server
            .at(
                OwnedObjectPath::from(session_handle.to_owned()),
                PortalSession {
                    handle: key.clone(),
                    sessions: self.sessions.clone(),
                },
            )
            .await;
        info!(session = %key, "ScreenCast.CreateSession");
        Ok((0, HashMap::new()))
    }

    async fn select_sources(
        &self,
        _handle: ObjectPath<'_>,
        session_handle: ObjectPath<'_>,
        _app_id: &str,
        options: HashMap<String, OwnedValue>,
    ) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
        let key = session_handle.as_str().to_string();
        let types = options
            .get("types")
            .and_then(|v| u32::try_from(v).ok())
            .unwrap_or(1);
        let mut map = self.sessions.lock().await;
        if let Some(st) = map.get_mut(&key) {
            st.source_types = types;
        }
        info!(session = %key, types, "ScreenCast.SelectSources");
        Ok((0, HashMap::new()))
    }

    async fn start(
        &self,
        _handle: ObjectPath<'_>,
        session_handle: ObjectPath<'_>,
        _app_id: &str,
        _parent_window: &str,
        _options: HashMap<String, OwnedValue>,
    ) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
        let key = session_handle.as_str().to_string();
        start_screencast_stream(&self.sessions, &key).await
    }
}

pub struct RemoteDesktopPortal {
    pub sessions: SessionMap,
}

#[interface(name = "org.freedesktop.impl.portal.RemoteDesktop")]
impl RemoteDesktopPortal {
    #[zbus(property)]
    fn available_device_types(&self) -> u32 {
        1 | 2 // Keyboard | Pointer
    }

    #[zbus(property)]
    fn version(&self) -> u32 {
        2
    }

    async fn create_session(
        &self,
        #[zbus(object_server)] server: &ObjectServer,
        _handle: ObjectPath<'_>,
        session_handle: ObjectPath<'_>,
        _app_id: &str,
        _options: HashMap<String, OwnedValue>,
    ) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
        let key = session_handle.as_str().to_string();
        {
            let mut map = self.sessions.lock().await;
            map.entry(key.clone()).or_insert_with(|| SessionState {
                handle: key.clone(),
                ..Default::default()
            });
        }
        let _ = server
            .at(
                OwnedObjectPath::from(session_handle.to_owned()),
                PortalSession {
                    handle: key.clone(),
                    sessions: self.sessions.clone(),
                },
            )
            .await;
        info!(session = %key, "RemoteDesktop.CreateSession");
        Ok((0, HashMap::new()))
    }

    async fn select_devices(
        &self,
        _handle: ObjectPath<'_>,
        session_handle: ObjectPath<'_>,
        _app_id: &str,
        options: HashMap<String, OwnedValue>,
    ) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
        let key = session_handle.as_str().to_string();
        let types = options
            .get("types")
            .and_then(|v| u32::try_from(v).ok())
            .unwrap_or(3);
        let mut map = self.sessions.lock().await;
        if let Some(st) = map.get_mut(&key) {
            st.devices = types;
        }
        info!(session = %key, types, "RemoteDesktop.SelectDevices");
        Ok((0, HashMap::new()))
    }

    async fn start(
        &self,
        _handle: ObjectPath<'_>,
        session_handle: ObjectPath<'_>,
        _app_id: &str,
        _parent_window: &str,
        _options: HashMap<String, OwnedValue>,
    ) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
        let key = session_handle.as_str().to_string();
        let (code, mut results) = start_screencast_stream(&self.sessions, &key).await?;
        let devices = {
            let map = self.sessions.lock().await;
            map.get(&key).map(|s| if s.devices != 0 { s.devices } else { 3 }).unwrap_or(3)
        };
        results.insert("devices".into(), Value::from(devices).try_into().unwrap());
        Ok((code, results))
    }

    async fn notify_pointer_motion(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        dx: f64,
        dy: f64,
    ) -> zbus::fdo::Result<()> {
        compositor::send_command(&format!("serpher-pointer-rel {dx:.3} {dy:.3}"));
        Ok(())
    }

    async fn notify_pointer_motion_absolute(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        _stream: u32,
        x: f64,
        y: f64,
    ) -> zbus::fdo::Result<()> {
        compositor::send_command(&format!("serpher-pointer-abs {x:.3} {y:.3}"));
        Ok(())
    }

    async fn notify_pointer_button(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        button: i32,
        state: u32,
    ) -> zbus::fdo::Result<()> {
        compositor::send_command(&format!("serpher-pointer-btn {button} {state}"));
        Ok(())
    }

    async fn notify_pointer_axis(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        dx: f64,
        dy: f64,
    ) -> zbus::fdo::Result<()> {
        compositor::send_command(&format!("serpher-pointer-axis {dx:.3} {dy:.3}"));
        Ok(())
    }

    async fn notify_pointer_axis_discrete(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        axis: u32,
        steps: i32,
    ) -> zbus::fdo::Result<()> {
        let (dx, dy) = if axis == 0 { (0.0, steps as f64 * 15.0) } else { (steps as f64 * 15.0, 0.0) };
        compositor::send_command(&format!("serpher-pointer-axis {dx:.3} {dy:.3}"));
        Ok(())
    }

    async fn notify_keyboard_keycode(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        keycode: i32,
        state: u32,
    ) -> zbus::fdo::Result<()> {
        compositor::send_command(&format!("serpher-key {keycode} {state}"));
        Ok(())
    }

    async fn notify_keyboard_keysym(
        &self,
        _session_handle: ObjectPath<'_>,
        _options: HashMap<String, OwnedValue>,
        keysym: i32,
        state: u32,
    ) -> zbus::fdo::Result<()> {
        compositor::send_command(&format!("serpher-keysym {keysym} {state}"));
        Ok(())
    }
}

async fn start_screencast_stream(
    sessions: &SessionMap,
    key: &str,
) -> zbus::fdo::Result<(u32, HashMap<String, OwnedValue>)> {
    compositor::send_command("serpher-capture-start");
    // Give the compositor a brief moment to publish initial dimensions if available
    tokio::time::sleep(std::time::Duration::from_millis(60)).await;
    let (w, h) = compositor::read_latest_frame()
        .map(|(w, h, _)| (w, h))
        .unwrap_or((1920, 1080));

    let Some(pw) = PwVideoStream::new(w, h, 30) else {
        return Ok((2, HashMap::new()));
    };
    let node_id = pw.node_id;
    let pw = Arc::new(pw);
    let pw_bg = pw.clone();
    let task = tokio::spawn(async move {
        let mut interval = tokio::time::interval(std::time::Duration::from_millis(33));
        loop {
            interval.tick().await;
            if let Some((fw, fh, rgba)) = compositor::read_latest_frame() {
                if fw == pw_bg.width && fh == pw_bg.height {
                    pw_bg.push_rgba(&rgba);
                }
            }
        }
    });

    {
        let mut map = sessions.lock().await;
        if let Some(st) = map.get_mut(key) {
            if let Some(old) = st.capture_task.take() {
                old.abort();
            }
            st.stream = Some(pw);
            st.capture_task = Some(task);
        }
    }

    let mut props: HashMap<String, Value<'static>> = HashMap::new();
    props.insert("position".into(), Value::from((0i32, 0i32)));
    props.insert("size".into(), Value::from((w as i32, h as i32)));
    props.insert("source_type".into(), Value::from(1u32));

    let streams: Vec<(u32, HashMap<String, Value<'static>>)> = vec![(node_id, props)];
    let mut results: HashMap<String, OwnedValue> = HashMap::new();
    results.insert("streams".into(), Value::from(streams).try_into().unwrap());
    info!(session = %key, node_id, w, h, "Started serpher PipeWire ScreenCast stream");
    Ok((0, results))
}
