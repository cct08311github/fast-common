use super::{Field, FieldAction, Items, List, ListAction};
use crate::icons::Icon;
use crate::input::{Event, Key, WheelStep};
use crate::paint::{Painter, Rect};
use crate::theme::{CONTROL, CORNER, GAP, ROW};

/// Around the rows.
const PAD: f32 = GAP;
/// The part of a panel that holds the input box.
const INPUT: f32 = CONTROL + 4.0 * GAP;

/// What happened to a command list.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[non_exhaustive]
pub enum CommandAction {
    /// The item at this index was chosen: clicked, Enter or Tab.
    Picked(usize, u64),
    /// Escape.
    Dismissed,
    /// The button in the input box was pressed.
    InputButton,
    /// The input box was pressed outside its edit control: give that the focus.
    InputFocus,
}

/// A [`List`] in a panel of its own, where choosing is one click or key. With an input
/// box it is a command bar in the middle of the window; without, a list floating by a
/// text caret that takes no focus — the caller keeps the keyboard and passes on Up,
/// Down, Enter, Tab and Escape.
#[derive(Clone, Debug)]
pub struct CommandList {
    /// The input box, for a command bar. Its label and error message are not shown.
    pub input: Option<Field>,
    rect: Rect,
    list: List,
    /// Whether a press has come here and picked nothing since: a double click after it
    /// is not swallowed. [`CommandList::reset`] leaves it: it is about the clicks. Escape
    /// and [`CommandList::appear`] end them.
    unpicked: bool,
}

impl CommandList {
    /// A floating list; `empty` is what it says without results.
    pub fn new(empty: &str) -> CommandList {
        CommandList { input: None, rect: Rect::default(), list: List::new(empty), unpicked: false }
    }

    /// A command bar with an input box.
    pub fn with_input(empty: &str, placeholder: &str) -> CommandList {
        let mut input = Field::new(placeholder);
        input.icon = Some(Icon::Search);
        CommandList { input: Some(input), ..CommandList::new(empty) }
    }

    fn head(&self) -> f32 {
        if self.input.is_some() {
            INPUT
        } else {
            0.0
        }
    }

    /// The height that shows `count` results, `most` rows at the most.
    pub fn height(&self, count: usize, most: usize) -> f32 {
        self.head() + count.min(most).max(1) as f32 * ROW + 2.0 * PAD
    }

    /// Places the panel.
    pub fn set_rect(&mut self, rect: Rect) {
        if !rect.is_finite() {
            return;
        }
        self.rect = rect;
        let head = self.head();
        if let Some(input) = &mut self.input {
            // No larger than the panel, outside which nothing is drawn.
            let (x, y) = (rect.x + 2.0 * GAP, rect.y + 2.0 * GAP);
            let (w, h) = (rect.w - 4.0 * GAP, CONTROL.min(rect.bottom() - y));
            input.place_box(Rect::new(x, y, w, h));
        }
        let rows = Rect::new(rect.x + PAD, rect.y + head + PAD, rect.w - 2.0 * PAD, rect.h - head - 2.0 * PAD);
        self.list.set_rect(rows);
    }

    /// Where the panel is.
    pub fn rect(&self) -> Rect {
        self.rect
    }

    /// Where the edit control goes; `None` without an input box.
    pub fn edit_rect(&self) -> Option<Rect> {
        self.input.as_ref().map(Field::edit_rect)
    }

    /// Changes what it says without results.
    pub fn set_empty(&mut self, words: &str) {
        self.list.set_empty(words, None);
    }

    /// What a notch of the wheel moves.
    pub fn set_wheel(&mut self, step: WheelStep) {
        self.list.wheel = step;
    }

    /// Call this when the panel comes on screen, also again after it was closed by any
    /// other means than Escape: a press from before does not count for a double click
    /// that opens it. Not for new results while it stays, which is [`CommandList::reset`].
    pub fn appear(&mut self) {
        self.unpicked = false;
        // Nothing stays held: no row, not the scrollbar, not the button of the input box.
        self.list.release();
        if let Some(b) = self.input.as_mut().and_then(|i| i.button.as_mut()) {
            b.release();
        }
    }

    /// See [`List::reset`].
    pub fn reset(&mut self) {
        self.list.reset();
    }

    /// See [`List::update`].
    pub fn update(&mut self, items: &dyn Items) {
        self.list.update(items);
    }

    /// The index of the selected result.
    pub fn selected(&self) -> Option<usize> {
        self.list.selected()
    }

    /// The id of the selected result.
    pub fn selected_id(&self) -> Option<u64> {
        self.list.selected_id()
    }

    /// Follows the mouse, the wheel and the keys.
    ///
    /// A double click is swallowed where the first click has picked. Where the press
    /// before it picked nothing, as on an item not drawn yet or on a list that was still
    /// empty, it is a press like any other, which picks on release.
    /// The caller that closed the panel on a click has to swallow the rest of the same
    /// clicks itself.
    pub fn event(&mut self, event: &Event, items: &dyn Items) -> Option<CommandAction> {
        if !event.is_finite() {
            return None;
        }
        if let Some(input) = &mut self.input {
            match input.event(event) {
                Some(FieldAction::Button) => return Some(CommandAction::InputButton),
                Some(FieldAction::Focus) => return Some(CommandAction::InputFocus),
                None => {}
            }
        }
        // Before asking where the scrollbar is: the data may have changed since the list was laid out.
        if let Event::DoubleClick(..) = event {
            self.list.follow(items);
        }
        let action = match *event {
            Event::Key(Key::Escape) => {
                self.appear();
                return Some(CommandAction::Dismissed);
            }
            Event::Key(Key::Tab) => self.list.event(&Event::Key(Key::Enter), items),
            // On the scrollbar it is one more press.
            Event::DoubleClick(x, y) if !self.list.on_bar(x, y) => {
                // Nothing stays held, so the release after it picks nothing again.
                if !self.unpicked {
                    self.list.cancel_press();
                    return None;
                }
                // As a press, so that it opens nothing before the release.
                self.list.event(&Event::Down(x, y), items)
            }
            Event::Down(..) => {
                self.unpicked = true;
                self.list.event(event, items)
            }
            _ => self.list.event(event, items),
        };
        let picked = match action? {
            ListAction::Activated(i, id) => Some(CommandAction::Picked(i, id)),
            // A key only moves the selection; a click picks.
            ListAction::Selected(i, id) => (!matches!(event, Event::Key(_))).then_some(CommandAction::Picked(i, id)),
            ListAction::EmptyAction => None,
        };
        self.unpicked &= picked.is_none();
        picked
    }

    /// Draws the panel, the input box and the rows on screen.
    pub fn paint(&mut self, p: &mut Painter, items: &dyn Items) {
        let t = p.theme;
        p.fill(self.rect, CORNER, t.surface);
        p.clip(self.rect, |p| {
            if let Some(input) = &self.input {
                input.paint(p);
                p.hairline(self.rect.x, self.rect.y + INPUT - 1.0, self.rect.w);
            }
            self.list.paint(p, items);
        });
        p.frame(self.rect, CORNER, 1.0, t.border);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::widgets::list::tests::ids;

    #[test]
    fn one_click_or_key_picks() {
        let items = ids(10);
        let mut l = CommandList::new("找不到");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        l.update(&items);
        let key = |l: &mut CommandList, k| l.event(&Event::Key(k), &items);
        assert_eq!(key(&mut l, Key::Down), None);
        assert_eq!(key(&mut l, Key::Enter), Some(CommandAction::Picked(1, items.id(1))));
        assert_eq!(key(&mut l, Key::Tab), Some(CommandAction::Picked(1, items.id(1))));
        assert_eq!(key(&mut l, Key::Escape), Some(CommandAction::Dismissed));
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
        // A double click: down, up, double click, up.
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
        assert_eq!(l.selected(), Some(2));
    }

    #[test]
    fn a_double_click_after_a_press_that_picked_nothing_is_a_press() {
        let mut p = crate::paint::Painter::new(crate::theme::LIGHT, 1.0, &crate::fake::Fake);
        let items = ids(10);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        // No press has come here: the click before was on something else.
        l.update(&items);
        l.paint(&mut p, &items);
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
        // The first click finds the list still empty.
        l.reset();
        l.update(&ids(0));
        l.paint(&mut p, &ids(0));
        assert_eq!(l.event(&Event::Down(x, y), &ids(0)), None);
        assert_eq!(l.event(&Event::Up(x, y), &ids(0)), None);
        l.update(&items);
        l.paint(&mut p, &items);
        // It opens nothing before the release.
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
        // Also where the press before was on the same item and was taken back.
        let off = -10.0;
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(off, y), &items), None);
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
        // What has picked swallows the next one.
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
    }

    #[test]
    fn a_place_that_is_no_number_is_not_taken() {
        let mut l = CommandList::with_input("", "");
        let rect = Rect::new(0.0, 0.0, 300.0, 200.0);
        l.set_rect(rect);
        let edit = l.edit_rect();
        for bad in [f32::NAN, f32::INFINITY, f32::NEG_INFINITY] {
            l.set_rect(Rect { x: bad, ..rect });
            l.set_rect(Rect { h: bad, ..rect });
            assert_eq!((l.rect(), l.edit_rect()), (rect, edit));
        }
    }

    #[test]
    fn a_click_does_not_pick_what_has_not_been_drawn() {
        let mut p = crate::paint::Painter::new(crate::theme::LIGHT, 1.0, &crate::fake::Fake);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        l.update(&ids(10));
        l.paint(&mut p, &ids(10));
        let items = crate::widgets::list::tests::Ids((11..=20).collect());
        l.update(&items);
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
        l.paint(&mut p, &items);
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
    }

    #[test]
    fn a_double_click_after_a_press_that_did_not_count_is_a_press() {
        let mut p = crate::paint::Painter::new(crate::theme::LIGHT, 1.0, &crate::fake::Fake);
        let items = ids(10);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        l.update(&items);
        l.paint(&mut p, &items);
        l.reset();
        l.update(&items);
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        // Not drawn yet: neither counts.
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
        l.paint(&mut p, &items);
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
    }

    #[test]
    fn a_press_from_before_the_panel_was_closed_does_not_count() {
        let mut p = crate::paint::Painter::new(crate::theme::LIGHT, 1.0, &crate::fake::Fake);
        let items = ids(10);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        l.update(&items);
        l.paint(&mut p, &items);
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        let close: [fn(&mut CommandList, &dyn Items); 2] = [
            |l, items| assert_eq!(l.event(&Event::Key(Key::Escape), items), Some(CommandAction::Dismissed)),
            |l, _| l.appear(),
        ];
        for close in close {
            // A press that picks nothing, and then the panel is closed.
            assert_eq!(l.event(&Event::Down(x, y), &items), None);
            assert_eq!(l.event(&Event::Up(-10.0, y), &items), None);
            close(&mut l, &items);
            l.reset();
            l.update(&items);
            l.paint(&mut p, &items);
            assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
            assert_eq!(l.event(&Event::Up(x, y), &items), None);
        }
    }

    #[test]
    fn a_scrollbar_that_the_data_no_longer_need_is_not_double_clicked() {
        let items = ids(3);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(100, 8)));
        l.update(&items);
        // Where the scrollbar of a long list is.
        let (x, y) = (300.0 - PAD - 2.0, PAD + 1.5 * ROW);
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(1, items.id(1))));
        // Longer in between, and short again before anything has looked.
        l.update(&ids(100));
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), None);
    }

    #[test]
    fn closing_lets_go_of_a_row_and_of_the_scrollbar() {
        let items = ids(100);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(100, 8)));
        l.update(&items);
        let (row, bar, y) = (20.0, 300.0 - PAD - 2.0, PAD + 0.5 * ROW);
        let close: [fn(&mut CommandList, &dyn Items); 2] = [
            |l, items| assert_eq!(l.event(&Event::Key(Key::Escape), items), Some(CommandAction::Dismissed)),
            |l, _| l.appear(),
        ];
        for close in close {
            assert_eq!(l.event(&Event::Down(row, y), &items), None);
            close(&mut l, &items);
            assert_eq!(l.event(&Event::Up(row, y), &items), None);
            // The thumb is not dragged along any more.
            assert_eq!(l.event(&Event::Down(bar, y), &items), None);
            close(&mut l, &items);
            assert_eq!(l.event(&Event::Move(bar, y + 4.0 * ROW), &items), None);
            assert_eq!(l.event(&Event::Down(row, y), &items), None);
            assert_eq!(l.event(&Event::Up(row, y), &items), Some(CommandAction::Picked(0, items.id(0))));
        }
    }

    #[test]
    fn closing_lets_go_of_the_button_of_the_input_box() {
        let items = ids(3);
        let mut l = CommandList::with_input("", "");
        if let Some(i) = &mut l.input {
            i.button = Some(crate::widgets::Button::icon_only(Icon::Close, "清除"));
        }
        l.set_rect(Rect::new(0.0, 0.0, 400.0, l.height(3, 8)));
        let r = l.input.as_ref().and_then(|i| i.button.as_ref()).unwrap().rect;
        let (x, y) = (r.x + 1.0, r.y + 1.0);
        let close: [fn(&mut CommandList, &dyn Items); 2] = [
            |l, items| assert_eq!(l.event(&Event::Key(Key::Escape), items), Some(CommandAction::Dismissed)),
            |l, _| l.appear(),
        ];
        for close in close {
            assert_eq!(l.event(&Event::Down(x, y), &items), None);
            close(&mut l, &items);
            assert_eq!(l.event(&Event::Up(x, y), &items), None);
        }
    }

    #[test]
    fn the_second_click_does_not_pick_from_the_results_that_follow() {
        let mut p = crate::paint::Painter::new(crate::theme::LIGHT, 1.0, &crate::fake::Fake);
        let items = ids(10);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        l.update(&items);
        l.paint(&mut p, &items);
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        assert_eq!(l.event(&Event::Down(x, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
        // The next level takes the place of the list before the second click lands.
        let next = crate::widgets::list::tests::Ids((11..=20).collect());
        l.reset();
        l.update(&next);
        l.paint(&mut p, &next);
        assert_eq!(l.event(&Event::DoubleClick(x, y), &next), None);
        assert_eq!(l.event(&Event::Up(x, y), &next), None);
        assert_eq!(l.selected(), Some(0));
    }

    #[test]
    fn a_position_that_is_no_number_lets_nothing_go() {
        let items = ids(10);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(10, 8)));
        l.update(&items);
        let (x, y) = (20.0, PAD + 2.5 * ROW);
        l.event(&Event::Down(x, y), &items);
        assert_eq!(l.event(&Event::DoubleClick(f32::NAN, y), &items), None);
        assert_eq!(l.event(&Event::Up(x, y), &items), Some(CommandAction::Picked(2, items.id(2))));
    }

    #[test]
    fn a_double_click_on_the_scrollbar_is_one_more_press() {
        let items = ids(100);
        let mut l = CommandList::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, l.height(100, 8)));
        l.update(&items);
        // On the track under the thumb: one page further.
        let (x, y) = (300.0 - PAD - 2.0, PAD + 7.5 * ROW);
        assert_eq!(l.event(&Event::DoubleClick(x, y), &items), None);
        assert_eq!(l.list.offset(), 8.0 * f64::from(ROW));
    }

    #[test]
    fn the_button_of_the_input_box_is_reported() {
        let mut l = CommandList::with_input("", "");
        if let Some(i) = &mut l.input {
            i.button = Some(crate::widgets::Button::icon_only(Icon::Close, "清除"));
        }
        l.set_rect(Rect::new(0.0, 0.0, 400.0, l.height(3, 8)));
        let r = l.input.as_ref().and_then(|i| i.button.as_ref()).unwrap().rect;
        assert_eq!(l.event(&Event::Down(r.x + 1.0, r.y + 1.0), &ids(3)), None);
        assert_eq!(l.event(&Event::Up(r.x + 1.0, r.y + 1.0), &ids(3)), Some(CommandAction::InputButton));
    }

    #[test]
    fn the_input_box_stays_inside_a_small_panel() {
        let mut l = CommandList::with_input("", "");
        for (w, h) in [(400.0, 0.0), (400.0, 20.0), (10.0, 100.0)] {
            l.set_rect(Rect::new(0.0, 0.0, w, h));
            let (inside, frame) = (l.rect(), l.input.as_ref().unwrap().box_rect());
            assert!(frame.w == 0.0 || frame.right() <= inside.right(), "{frame:?} in {w} by {h}");
            assert!(frame.h == 0.0 || frame.bottom() <= inside.bottom(), "{frame:?} in {w} by {h}");
        }
    }

    #[test]
    fn the_height_and_the_input_box() {
        let l = CommandList::new("");
        assert_eq!((l.height(0, 8), l.height(3, 8), l.height(50, 8)), (36.0, 92.0, 232.0));
        assert_eq!(l.edit_rect(), None);
        let mut l = CommandList::with_input("", "輸入檔名");
        assert_eq!(l.height(0, 8), 36.0 + INPUT);
        l.set_rect(Rect::new(0.0, 0.0, 400.0, l.height(3, 8)));
        let edit = l.edit_rect().unwrap();
        assert!(edit.y >= 8.0 && edit.bottom() <= 36.0 && edit.w > 300.0);
        l.update(&ids(3));
        assert_eq!(l.selected(), Some(0));
        // Beside the edit control, where the sign of the box is.
        assert_eq!(l.event(&Event::Down(edit.x - 4.0, edit.y + 4.0), &ids(3)), Some(CommandAction::InputFocus));
    }
}
