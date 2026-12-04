mod compositor;
mod portal;
mod pw;

use std::collections::HashMap;
use std::sync::Arc;
use tokio::sync::Mutex;
use tracing::info;
use zbus::connection::Builder;

use crate::portal::{RemoteDesktopPortal, ScreenCastPortal, SessionMap};

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    tracing_subscriber::fmt()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("info")),
        )
        .init();

    let sessions: SessionMap = Arc::new(Mutex::new(HashMap::new()));

    let _conn = Builder::session()?
        .name("org.freedesktop.impl.portal.desktop.serpher")?
        .serve_at(
            "/org/freedesktop/portal/desktop",
            ScreenCastPortal {
                sessions: sessions.clone(),
            },
        )?
        .serve_at(
            "/org/freedesktop/portal/desktop",
            RemoteDesktopPortal {
                sessions: sessions.clone(),
            },
        )?
        .build()
        .await?;

    info!("voltrix-serpher ready on org.freedesktop.impl.portal.desktop.serpher");
    std::future::pending::<()>().await;
    Ok(())
}
