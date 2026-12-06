use std::collections::VecDeque;
use std::ffi::{CStr, CString};
use std::os::fd::{BorrowedFd, FromRawFd, OwnedFd};
use std::os::raw::c_char;
use std::ptr;
use std::slice;

use wayland_client::protocol::{
    wl_buffer, wl_compositor, wl_keyboard, wl_pointer, wl_registry, wl_seat, wl_shm, wl_shm_pool,
    wl_surface,
};
use wayland_client::{Connection, Dispatch, EventQueue, QueueHandle, WEnum};
use wayland_protocols::xdg::shell::client::{xdg_surface, xdg_toplevel, xdg_wm_base};

// Packed event codes shared with Java WaylandWindow
const EVT_POINTER_DOWN: i32 = 1;
const EVT_POINTER_MOVE: i32 = 2;
const EVT_POINTER_UP: i32 = 3;
const EVT_KEY_DOWN: i32 = 4;
const EVT_KEY_UP: i32 = 5;
const EVT_RESIZE: i32 = 6;
const EVT_CLOSE: i32 = 7;

struct ShmBuffer {
    _fd: OwnedFd,
    mmap_ptr: *mut u8,
    mmap_len: usize,
    pool: wl_shm_pool::WlShmPool,
    buffer: wl_buffer::WlBuffer,
    width: i32,
    height: i32,
}

impl Drop for ShmBuffer {
    fn drop(&mut self) {
        self.buffer.destroy();
        self.pool.destroy();
        if !self.mmap_ptr.is_null() && self.mmap_len > 0 {
            unsafe {
                libc::munmap(self.mmap_ptr as *mut libc::c_void, self.mmap_len);
            }
        }
    }
}

struct WaylandState {
    compositor: Option<wl_compositor::WlCompositor>,
    shm: Option<wl_shm::WlShm>,
    wm_base: Option<xdg_wm_base::XdgWmBase>,
    seat: Option<wl_seat::WlSeat>,
    pointer: Option<wl_pointer::WlPointer>,
    keyboard: Option<wl_keyboard::WlKeyboard>,

    surface: Option<wl_surface::WlSurface>,
    xdg_surface: Option<xdg_surface::XdgSurface>,
    xdg_toplevel: Option<xdg_toplevel::XdgToplevel>,

    configured: bool,
    width: i32,
    height: i32,
    pointer_x: i32,
    pointer_y: i32,
    events: VecDeque<[i32; 4]>,
    shm_buf: Option<ShmBuffer>,
}

impl WaylandState {
    fn new(width: i32, height: i32) -> Self {
        Self {
            compositor: None,
            shm: None,
            wm_base: None,
            seat: None,
            pointer: None,
            keyboard: None,
            surface: None,
            xdg_surface: None,
            xdg_toplevel: None,
            configured: false,
            width,
            height,
            pointer_x: 0,
            pointer_y: 0,
            events: VecDeque::new(),
            shm_buf: None,
        }
    }
}

impl Dispatch<wl_registry::WlRegistry, ()> for WaylandState {
    fn event(
        state: &mut Self,
        registry: &wl_registry::WlRegistry,
        event: wl_registry::Event,
        _: &(),
        _: &Connection,
        qh: &QueueHandle<Self>,
    ) {
        if let wl_registry::Event::Global {
            name,
            interface,
            version,
        } = event
        {
            match interface.as_str() {
                "wl_compositor" => {
                    state.compositor =
                        Some(registry.bind::<wl_compositor::WlCompositor, _, _>(name, version.min(4), qh, ()));
                }
                "wl_shm" => {
                    state.shm = Some(registry.bind::<wl_shm::WlShm, _, _>(name, 1, qh, ()));
                }
                "xdg_wm_base" => {
                    state.wm_base =
                        Some(registry.bind::<xdg_wm_base::XdgWmBase, _, _>(name, version.min(2), qh, ()));
                }
                "wl_seat" => {
                    state.seat = Some(registry.bind::<wl_seat::WlSeat, _, _>(name, version.min(5), qh, ()));
                }
                _ => {}
            }
        }
    }
}

impl Dispatch<wl_compositor::WlCompositor, ()> for WaylandState {
    fn event(_: &mut Self, _: &wl_compositor::WlCompositor, _: wl_compositor::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {}
}

impl Dispatch<wl_surface::WlSurface, ()> for WaylandState {
    fn event(_: &mut Self, _: &wl_surface::WlSurface, _: wl_surface::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {}
}

impl Dispatch<wl_shm::WlShm, ()> for WaylandState {
    fn event(_: &mut Self, _: &wl_shm::WlShm, _: wl_shm::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {}
}

impl Dispatch<wl_shm_pool::WlShmPool, ()> for WaylandState {
    fn event(_: &mut Self, _: &wl_shm_pool::WlShmPool, _: wl_shm_pool::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {}
}

impl Dispatch<wl_buffer::WlBuffer, ()> for WaylandState {
    fn event(_: &mut Self, _: &wl_buffer::WlBuffer, _: wl_buffer::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {}
}

impl Dispatch<xdg_wm_base::XdgWmBase, ()> for WaylandState {
    fn event(_: &mut Self, wm_base: &xdg_wm_base::XdgWmBase, event: xdg_wm_base::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        if let xdg_wm_base::Event::Ping { serial } = event {
            wm_base.pong(serial);
        }
    }
}

impl Dispatch<xdg_surface::XdgSurface, ()> for WaylandState {
    fn event(state: &mut Self, xdg_surface: &xdg_surface::XdgSurface, event: xdg_surface::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        if let xdg_surface::Event::Configure { serial } = event {
            xdg_surface.ack_configure(serial);
            state.configured = true;
        }
    }
}

impl Dispatch<xdg_toplevel::XdgToplevel, ()> for WaylandState {
    fn event(state: &mut Self, _: &xdg_toplevel::XdgToplevel, event: xdg_toplevel::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        match event {
            xdg_toplevel::Event::Configure { width, height, .. } => {
                if width > 0 && height > 0 && (width != state.width || height != state.height) {
                    state.width = width;
                    state.height = height;
                    state.events.push_back([EVT_RESIZE, width, height, 0]);
                }
            }
            xdg_toplevel::Event::Close => {
                state.events.push_back([EVT_CLOSE, 0, 0, 0]);
            }
            _ => {}
        }
    }
}

impl Dispatch<wl_seat::WlSeat, ()> for WaylandState {
    fn event(state: &mut Self, seat: &wl_seat::WlSeat, event: wl_seat::Event, _: &(), _: &Connection, qh: &QueueHandle<Self>) {
        if let wl_seat::Event::Capabilities {
            capabilities: WEnum::Value(caps),
        } = event
        {
            if caps.contains(wl_seat::Capability::Pointer) && state.pointer.is_none() {
                state.pointer = Some(seat.get_pointer(qh, ()));
            }
            if caps.contains(wl_seat::Capability::Keyboard) && state.keyboard.is_none() {
                state.keyboard = Some(seat.get_keyboard(qh, ()));
            }
        }
    }
}

impl Dispatch<wl_pointer::WlPointer, ()> for WaylandState {
    fn event(state: &mut Self, _: &wl_pointer::WlPointer, event: wl_pointer::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        match event {
            wl_pointer::Event::Enter { surface_x, surface_y, .. }
            | wl_pointer::Event::Motion { surface_x, surface_y, .. } => {
                state.pointer_x = surface_x as i32;
                state.pointer_y = surface_y as i32;
                state.events.push_back([EVT_POINTER_MOVE, state.pointer_x, state.pointer_y, 0]);
            }
            wl_pointer::Event::Button { button, state: WEnum::Value(btn_state), .. } => {
                let kind = match btn_state {
                    wl_pointer::ButtonState::Pressed => EVT_POINTER_DOWN,
                    wl_pointer::ButtonState::Released => EVT_POINTER_UP,
                    _ => return,
                };
                state.events.push_back([kind, state.pointer_x, state.pointer_y, button as i32]);
            }
            _ => {}
        }
    }
}

impl Dispatch<wl_keyboard::WlKeyboard, ()> for WaylandState {
    fn event(state: &mut Self, _: &wl_keyboard::WlKeyboard, event: wl_keyboard::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        if let wl_keyboard::Event::Key { key, state: WEnum::Value(kstate), .. } = event {
            let android_keycode = linux_key_to_android(key);
            let kind = match kstate {
                wl_keyboard::KeyState::Pressed => EVT_KEY_DOWN,
                wl_keyboard::KeyState::Released => EVT_KEY_UP,
                _ => return,
            };
            state.events.push_back([kind, android_keycode, key as i32, 0]);
        }
    }
}

pub fn linux_key_to_android(evdev_key: u32) -> i32 {
    match evdev_key {
        1 => 4,    // KEY_ESC -> KEYCODE_BACK
        14 => 67,  // KEY_BACKSPACE -> KEYCODE_DEL
        15 => 61,  // KEY_TAB -> KEYCODE_TAB
        28 => 66,  // KEY_ENTER -> KEYCODE_ENTER
        57 => 62,  // KEY_SPACE -> KEYCODE_SPACE
        103 => 19, // KEY_UP -> KEYCODE_DPAD_UP
        108 => 20, // KEY_DOWN -> KEYCODE_DPAD_DOWN
        105 => 21, // KEY_LEFT -> KEYCODE_DPAD_LEFT
        106 => 22, // KEY_RIGHT -> KEYCODE_DPAD_RIGHT
        _ => 0,
    }
}

struct WindowHandle {
    conn: Connection,
    queue: EventQueue<WaylandState>,
    state: WaylandState,
}

fn create_shm_buffer(shm: &wl_shm::WlShm, qh: &QueueHandle<WaylandState>, width: i32, height: i32) -> Option<ShmBuffer> {
    let stride = width.checked_mul(4)?;
    let size = (stride as usize).checked_mul(height as usize)?;
    if size == 0 {
        return None;
    }

    let name = CString::new("raven-shm").ok()?;
    let raw_fd = unsafe { libc::memfd_create(name.as_ptr(), libc::MFD_CLOEXEC) };
    if raw_fd < 0 {
        return None;
    }
    let fd = unsafe { OwnedFd::from_raw_fd(raw_fd) };
    if unsafe { libc::ftruncate(raw_fd, size as libc::off_t) } != 0 {
        return None;
    }

    let mmap_ptr = unsafe {
        libc::mmap(
            ptr::null_mut(),
            size,
            libc::PROT_READ | libc::PROT_WRITE,
            libc::MAP_SHARED,
            raw_fd,
            0,
        )
    };
    if mmap_ptr == libc::MAP_FAILED {
        return None;
    }

    let pool = shm.create_pool(unsafe { BorrowedFd::borrow_raw(raw_fd) }, size as i32, qh, ());
    let buffer = pool.create_buffer(0, width, height, stride, wl_shm::Format::Argb8888, qh, ());

    Some(ShmBuffer {
        _fd: fd,
        mmap_ptr: mmap_ptr as *mut u8,
        mmap_len: size,
        pool,
        buffer,
        width,
        height,
    })
}

#[no_mangle]
pub extern "C" fn raven_wl_create(
    title: *const c_char,
    app_id: *const c_char,
    width: i32,
    height: i32,
) -> i64 {
    let Ok(conn) = Connection::connect_to_env() else {
        return 0;
    };
    let display = conn.display();
    let mut queue = conn.new_event_queue::<WaylandState>();
    let qh = queue.handle();
    let mut state = WaylandState::new(width.max(1), height.max(1));

    let _registry = display.get_registry(&qh, ());
    if queue.roundtrip(&mut state).is_err() {
        return 0;
    }

    let (Some(compositor), Some(wm_base)) = (state.compositor.as_ref(), state.wm_base.as_ref()) else {
        return 0;
    };

    let surface = compositor.create_surface(&qh, ());
    let xdg_surface = wm_base.get_xdg_surface(&surface, &qh, ());
    let toplevel = xdg_surface.get_toplevel(&qh, ());

    let title_str = if title.is_null() {
        "RAVEN"
    } else {
        unsafe { CStr::from_ptr(title) }.to_str().unwrap_or("RAVEN")
    };
    let app_id_str = if app_id.is_null() {
        "raven.app"
    } else {
        unsafe { CStr::from_ptr(app_id) }.to_str().unwrap_or("raven.app")
    };
    toplevel.set_title(title_str.to_string());
    toplevel.set_app_id(app_id_str.to_string());
    surface.commit();

    state.surface = Some(surface);
    state.xdg_surface = Some(xdg_surface);
    state.xdg_toplevel = Some(toplevel);

    let _ = queue.roundtrip(&mut state);

    let boxed = Box::new(WindowHandle { conn, queue, state });
    Box::into_raw(boxed) as i64
}

#[no_mangle]
pub extern "C" fn raven_wl_present(
    handle: i64,
    pixels: *const u32,
    width: i32,
    height: i32,
) -> i32 {
    if handle == 0 || pixels.is_null() || width <= 0 || height <= 0 {
        return 0;
    }
    let wh = unsafe { &mut *(handle as *mut WindowHandle) };
    let qh = wh.queue.handle();

    let need_alloc = match wh.state.shm_buf.as_ref() {
        Some(b) => b.width != width || b.height != height,
        None => true,
    };
    if need_alloc {
        let Some(shm) = wh.state.shm.as_ref() else {
            return 0;
        };
        wh.state.shm_buf = create_shm_buffer(shm, &qh, width, height);
    }

    let (Some(buf), Some(surface)) = (wh.state.shm_buf.as_ref(), wh.state.surface.as_ref()) else {
        return 0;
    };

    let byte_len = (width as usize) * (height as usize) * 4;
    if byte_len > buf.mmap_len {
        return 0;
    }
    unsafe {
        let src = slice::from_raw_parts(pixels as *const u8, byte_len);
        let dst = slice::from_raw_parts_mut(buf.mmap_ptr, byte_len);
        dst.copy_from_slice(src);
    }

    surface.attach(Some(&buf.buffer), 0, 0);
    surface.damage_buffer(0, 0, width, height);
    surface.commit();
    let _ = wh.conn.flush();
    1
}

#[no_mangle]
pub extern "C" fn raven_wl_poll_events(handle: i64, out_buf: *mut i32, max_ints: i32) -> i32 {
    if handle == 0 || out_buf.is_null() || max_ints < 4 {
        return 0;
    }
    let wh = unsafe { &mut *(handle as *mut WindowHandle) };
    let _ = wh.queue.dispatch_pending(&mut wh.state);
    if let Some(guard) = wh.conn.prepare_read() {
        let _ = guard.read();
    }
    let _ = wh.queue.dispatch_pending(&mut wh.state);

    let mut written = 0;
    let out = unsafe { slice::from_raw_parts_mut(out_buf, max_ints as usize) };
    while written + 4 <= max_ints as usize {
        let Some(evt) = wh.state.events.pop_front() else {
            break;
        };
        out[written..written + 4].copy_from_slice(&evt);
        written += 4;
    }
    written as i32
}

#[no_mangle]
pub extern "C" fn raven_wl_destroy(handle: i64) {
    if handle != 0 {
        unsafe {
            drop(Box::from_raw(handle as *mut WindowHandle));
        }
    }
}

extern "C" {
    fn raven_jni_create(env: *mut libc::c_void, cls: *mut libc::c_void, title: *mut libc::c_void, app_id: *mut libc::c_void, w: i32, h: i32) -> i64;
    fn raven_jni_present(env: *mut libc::c_void, cls: *mut libc::c_void, handle: i64, pixels: *mut libc::c_void, w: i32, h: i32) -> u8;
    fn raven_jni_poll_events(env: *mut libc::c_void, cls: *mut libc::c_void, handle: i64) -> *mut libc::c_void;
    fn raven_jni_destroy(env: *mut libc::c_void, cls: *mut libc::c_void, handle: i64);
}

#[no_mangle]
pub unsafe extern "C" fn Java_com_xoeris_raven_runtime_WaylandWindow_nativeCreate(
    env: *mut libc::c_void, cls: *mut libc::c_void, title: *mut libc::c_void, app_id: *mut libc::c_void, w: i32, h: i32,
) -> i64 {
    raven_jni_create(env, cls, title, app_id, w, h)
}

#[no_mangle]
pub unsafe extern "C" fn Java_com_xoeris_raven_runtime_WaylandWindow_nativePresent(
    env: *mut libc::c_void, cls: *mut libc::c_void, handle: i64, pixels: *mut libc::c_void, w: i32, h: i32,
) -> u8 {
    raven_jni_present(env, cls, handle, pixels, w, h)
}

#[no_mangle]
pub unsafe extern "C" fn Java_com_xoeris_raven_runtime_WaylandWindow_nativePollEvents(
    env: *mut libc::c_void, cls: *mut libc::c_void, handle: i64,
) -> *mut libc::c_void {
    raven_jni_poll_events(env, cls, handle)
}

#[no_mangle]
pub unsafe extern "C" fn Java_com_xoeris_raven_runtime_WaylandWindow_nativeDestroy(
    env: *mut libc::c_void, cls: *mut libc::c_void, handle: i64,
) {
    raven_jni_destroy(env, cls, handle)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_common_evdev_keys_to_android_keycodes() {
        assert_eq!(linux_key_to_android(1), 4);   // ESC -> BACK
        assert_eq!(linux_key_to_android(28), 66); // ENTER -> ENTER
        assert_eq!(linux_key_to_android(57), 62); // SPACE -> SPACE
    }
}
