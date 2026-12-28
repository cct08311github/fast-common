use crate::paint::{Font, Painter, Rect, Text};
use crate::theme::{CORNER, GAP};
use std::time::{Duration, Instant};

/// How long the pointer rests before a tooltip shows.
const DELAY: Duration = Duration::from_millis(500);
/// The widest a tooltip gets.
const WIDEST: f32 = 320.0;

/// A note that shows by what the pointer rests on. It keeps no timer: the caller says
/// what time it is, and wakes when [`Tooltip::wake`] says.
#[derive(Clone, Default)]
pub struct Tooltip {
    target: Option<Target>,
}

#[derive(Clone)]
struct Target {
    anchor: Rect,
    words: String,
    /// When to show.
    at: Instant,
    /// The words must not be remembered.
    secret: bool,
}

/// The words stay out: they may be someone's.
impl std::fmt::Debug for Tooltip {
    fn fmt(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
        f.debug_struct("Tooltip").field("open", &self.target.is_some()).finish_non_exhaustive()
    }
}

impl Tooltip {
    /// Says what the pointer is over now, `None` for nothing that has a note. Moving
    /// within one target does not start the wait again.
    pub fn over(&mut self, target: Option<(Rect, &str)>, now: Instant) {
        self.set(target, now, false);
    }

    /// The same for words that hold something secret, which the renderer then does not
    /// remember.
    pub fn over_sensitive(&mut self, target: Option<(Rect, &str)>, now: Instant) {
        self.set(target, now, true);
    }

    fn set(&mut self, target: Option<(Rect, &str)>, now: Instant, secret: bool) {
        let target = target.filter(|t| !t.1.is_empty());
        match (&mut self.target, target) {
            // Words that were secret once stay so while they show.
            (Some(t), Some((anchor, words))) if t.anchor == anchor && t.words == words => t.secret |= secret,
            (old, new) => {
                *old = new.map(|(anchor, words)| Target { anchor, words: words.into(), at: now + DELAY, secret });
            }
        }
    }

    /// Takes it away, as on a click or a key, and lets go of its words.
    pub fn hide(&mut self) {
        self.target = None;
    }

    /// Whether it shows at this time.
    pub fn visible(&self, now: Instant) -> bool {
        self.target.as_ref().is_some_and(|t| now >= t.at)
    }

    /// When to draw again for it to appear. `None` once that time has come, painted or
    /// not, so draw on waking.
    pub fn wake(&self, now: Instant) -> Option<Instant> {
        self.target.as_ref().map(|t| t.at).filter(|&at| at > now)
    }

    /// Draws it below the target, or above if there is no room, always inside `bounds`.
    pub fn paint(&self, p: &mut Painter, bounds: Rect, now: Instant) {
        let Some(target) = self.target.as_ref().filter(|_| self.visible(now)) else { return };
        let (anchor, text) = (target.anchor, target.words.as_str());
        let t = p.theme;
        let room = (bounds.w - 4.0 * GAP).clamp(1.0, WIDEST);
        let (tw, th) = match target.secret {
            true => p.measure_sensitive(text, Font::Small, Some(room)),
            false => p.measure(text, Font::Small, Some(room)),
        };
        // Never larger than what it has to stay inside.
        let (w, h) = (tw.ceil().min(room) + 4.0 * GAP, (th.ceil() + 2.0 * GAP).min(bounds.h));
        let x = anchor.x.min(bounds.right() - w).max(bounds.x);
        let below = anchor.bottom() + GAP;
        let y = if below + h <= bounds.bottom() { below } else { anchor.y - GAP - h };
        // Also for a target that is itself outside.
        let y = y.min(bounds.bottom() - h).max(bounds.y);
        let r = Rect::new(x, y, w, h);
        if r.h <= 0.0 {
            return;
        }
        p.fill(r, CORNER, t.tip);
        // In high contrast the fill is the window's own.
        if t.tip == t.bg {
            p.frame(r, CORNER, 1.0, t.on_tip);
        }
        let words = Rect::new(r.x + 2.0 * GAP, r.y + GAP, w - 4.0 * GAP, th.ceil());
        let shown = Text::wrapped(words, text, Font::Small, t.on_tip);
        p.clip(r, |p| p.text(if target.secret { shown.sensitive() } else { shown }));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::fake::{Fake, NoMemory};
    use crate::paint::Shape;
    use crate::theme::LIGHT;

    #[test]
    fn waits_then_shows_until_the_target_changes() {
        let (a, b) = (Rect::new(0.0, 0.0, 28.0, 28.0), Rect::new(40.0, 0.0, 28.0, 28.0));
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut t = Tooltip::default();
        t.over(Some((a, "新增")), at(0));
        assert!(!t.visible(at(499)) && t.wake(at(0)) == Some(at(500)));
        t.over(Some((a, "新增")), at(400));
        assert!(t.visible(at(500)) && t.wake(at(500)).is_none());
        t.over(Some((b, "關閉")), at(600));
        assert!(!t.visible(at(700)));
        t.hide();
        assert!(!t.visible(at(5000)) && t.wake(at(0)).is_none());
        t.over(Some((a, "")), at(0));
        assert!(!t.visible(at(5000)));
    }

    #[test]
    fn secret_words_stay_secret_while_they_show() {
        let (a, now) = (Rect::new(0.0, 0.0, 28.0, 28.0), Instant::now());
        let mut t = Tooltip::default();
        t.over_sensitive(Some((a, "秘密")), now);
        t.over(Some((a, "秘密")), now);
        // This stand-in for the measurement panics if it may remember them.
        let mut p = Painter::new(LIGHT, 1.0, &NoMemory);
        t.paint(&mut p, Rect::new(0.0, 0.0, 200.0, 200.0), now + DELAY);
        assert!(p.finish().iter().any(|s| matches!(s, Shape::Text(t) if t.is_sensitive())));
    }

    #[test]
    fn inside_also_for_a_target_outside() {
        let now = Instant::now();
        let bounds = Rect::new(0.0, 0.0, 200.0, 200.0);
        for (x, y) in [(10.0, -100.0), (10.0, 500.0), (-100.0, 10.0), (500.0, 10.0)] {
            let mut t = Tooltip::default();
            t.over(Some((Rect::new(x, y, 10.0, 10.0), "說明")), now);
            let mut p = Painter::new(LIGHT, 1.0, &Fake);
            t.paint(&mut p, bounds, now + DELAY);
            let Some(&Shape::Fill { rect: r, .. }) = p.finish().first() else { panic!("nothing drawn") };
            assert!(r.x >= 0.0 && r.right() <= 200.0 && r.y >= 0.0 && r.bottom() <= 200.0, "{r:?} for {x},{y}");
        }
    }

    #[test]
    fn never_taller_than_what_holds_it() {
        let now = Instant::now();
        let mut t = Tooltip::default();
        t.over(Some((Rect::new(0.0, 0.0, 10.0, 10.0), &"很長的說明".repeat(200))), now);
        for h in [0.0, 5.0, 40.0, 600.0] {
            let bounds = Rect::new(0.0, 0.0, 200.0, h);
            let mut p = Painter::new(LIGHT, 1.0, &Fake);
            t.paint(&mut p, bounds, now + DELAY);
            for shape in p.finish() {
                if let Shape::Fill { rect, .. } = shape {
                    assert!(rect.y >= bounds.y && rect.bottom() <= bounds.bottom(), "{rect:?} in {h}");
                }
            }
        }
    }
}
