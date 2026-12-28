//! The smallest use of the widgets: state, events and one painted frame. It runs on any
//! platform; on Windows, `fast_ui::d2d::Renderer` measures the text and draws the shapes.

use fast_ui::input::Event;
use fast_ui::paint::{Font, Measure, Painter, Rect};
use fast_ui::theme::{CONTROL, LIGHT};
use fast_ui::widgets::{Button, ButtonKind, Items, List, Row};

struct Guess;

impl Measure for Guess {
    fn measure(&self, text: &str, font: Font, _wrap: Option<f32>) -> (f32, f32) {
        (text.chars().count() as f32 * font.size(), font.line())
    }
}

/// Each note with its own id, which it keeps wherever it goes.
struct Notes(Vec<(u64, String)>);

impl Items for Notes {
    fn count(&self) -> usize {
        self.0.len()
    }
    fn id(&self, index: usize) -> u64 {
        self.0[index].0
    }
    fn row(&self, index: usize) -> Row {
        Row::new(self.0[index].1.clone())
    }
}

fn main() {
    let notes = Notes(vec![(1, "First".into()), (2, "Second".into())]);
    let mut list = List::new("No notes");
    list.set_rect(Rect::new(0.0, 40.0, 240.0, 200.0));
    list.update(&notes);

    let mut save = Button::new("Save", ButtonKind::Primary);
    save.rect = Rect::new(0.0, 0.0, save.width(&Guess), CONTROL);
    if save.event(&Event::Down(4.0, 4.0)) | save.event(&Event::Up(4.0, 4.0)) {
        println!("saved");
    }

    let mut painter = Painter::new(LIGHT, 1.0, &Guess);
    save.paint(&mut painter);
    list.paint(&mut painter, &notes);
    println!("{} shapes", painter.finish().len());
}
