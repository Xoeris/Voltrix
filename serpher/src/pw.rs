use std::ffi::c_void;

#[repr(C)]
struct SerpherPwStreamOpaque {
    _private: [u8; 0],
}

extern "C" {
    fn serpher_pw_create(
        width: u32,
        height: u32,
        fps: u32,
        out_node_id: *mut u32,
    ) -> *mut SerpherPwStreamOpaque;
    fn serpher_pw_push_rgba(
        s: *mut SerpherPwStreamOpaque,
        rgba: *const u8,
        width: u32,
        height: u32,
    );
    fn serpher_pw_destroy(s: *mut SerpherPwStreamOpaque);
}

pub struct PwVideoStream {
    raw: *mut SerpherPwStreamOpaque,
    pub node_id: u32,
    pub width: u32,
    pub height: u32,
}

unsafe impl Send for PwVideoStream {}
unsafe impl Sync for PwVideoStream {}

impl PwVideoStream {
    pub fn new(width: u32, height: u32, fps: u32) -> Option<Self> {
        let mut node_id: u32 = 0;
        let raw = unsafe { serpher_pw_create(width, height, fps, &mut node_id) };
        if raw.is_null() || node_id == 0 {
            return None;
        }
        Some(Self {
            raw,
            node_id,
            width,
            height,
        })
    }

    pub fn push_rgba(&self, rgba: &[u8]) {
        if rgba.len() == (self.width as usize) * (self.height as usize) * 4 {
            unsafe {
                serpher_pw_push_rgba(self.raw, rgba.as_ptr(), self.width, self.height);
            }
        }
    }
}

impl Drop for PwVideoStream {
    fn drop(&mut self) {
        if !self.raw.is_null() {
            let ptr = self.raw;
            self.raw = std::ptr::null_mut();
            let _ = ptr as *mut c_void;
            unsafe { serpher_pw_destroy(ptr) };
        }
    }
}
