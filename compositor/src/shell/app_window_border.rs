use smithay::backend::renderer::element::solid::SolidColorBuffer;

const ACTIVE_GOLD: [f32; 4] = [1.0, 0.902, 0.0, 1.0];
const HOVERED_GOLD: [f32; 4] = [0.62, 0.56, 0.18, 1.0];
const INACTIVE_GRAY: [f32; 4] = [0.32, 0.31, 0.36, 1.0];

/// Solid active/inactive frame outline for application windows.
#[derive(Clone)]
pub struct AppWindowBorder {
    pub edges: [SolidColorBuffer; 4],
}

impl Default for AppWindowBorder {
    fn default() -> Self {
        Self { edges: std::array::from_fn(|_| SolidColorBuffer::default()) }
    }
}

impl AppWindowBorder {
    pub fn update(&mut self, width: i32, height: i32, thickness: i32, active: bool, hovered: bool, server_decorated: bool) {
        let color = if active { ACTIVE_GOLD } else if hovered { HOVERED_GOLD } else { INACTIVE_GRAY };
        let sizes = if server_decorated {
            [(width, thickness), (width, thickness), (thickness, height), (thickness, height)]
        } else {
            [(0, 0); 4]
        };

        for (edge, size) in self.edges.iter_mut().zip(sizes) {
            edge.update(size, color);
        }
    }
}
