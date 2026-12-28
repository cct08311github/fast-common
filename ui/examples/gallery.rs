//! Every widget on screen, or written to a PNG:
//! `gallery [--theme light|dark|contrast] [--scale 1.5] [--png out.png]`
//! In a window, a theme of the system for high contrast comes before `--theme`, and
//! `--scale` stands in for the monitor's.
#[cfg(windows)]
#[path = "gallery/offscreen.rs"]
mod offscreen;
#[cfg(windows)]
#[path = "gallery/rules.rs"]
mod rules;
#[cfg(windows)]
#[path = "gallery/scene.rs"]
mod scene;
#[cfg(windows)]
#[path = "gallery/typing.rs"]
mod typing;
#[cfg(windows)]
#[path = "gallery/window.rs"]
mod window;

#[cfg(windows)]
fn main() -> windows::core::Result<()> {
    use fast_ui::paint::{Painter, Shape};
    use fast_ui::theme::{Theme, DARK, LIGHT};

    let Some(rules::Options { png, scheme, scale }) = rules::options(std::env::args_os().skip(1)) else {
        eprintln!("{}", rules::USAGE);
        std::process::exit(2);
    };
    let theme = match scheme {
        rules::Scheme::Light => LIGHT,
        rules::Scheme::Dark => DARK,
        rules::Scheme::Contrast => Theme::high_contrast(scene::contrast_colors()),
    };
    let Some(path) = png else { return window::run(theme, scale) };
    let scale = scale.unwrap_or(1.0);

    offscreen::com()?;
    let renderer = fast_ui::d2d::Renderer::new()?;
    let mut p = Painter::new(theme, scale, &renderer);
    let (w, h) = scene::sheet(&mut p);
    let shapes: Vec<Shape> = p.finish();
    let size = ((w * scale).ceil() as u32, (h * scale).ceil() as u32);
    let mut drawn = Ok(());
    let image = offscreen::render(size, 96.0 * scale, |t| drawn = renderer.draw(t, &shapes))?;
    drawn?;
    if let Some(folder) = path.parent().filter(|f| !f.as_os_str().is_empty()) {
        std::fs::create_dir_all(folder).map_err(|_| windows::core::Error::from(windows::Win32::Foundation::E_FAIL))?;
    }
    offscreen::save(&image, &path)
}

#[cfg(not(windows))]
fn main() {}
