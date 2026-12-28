use super::{outline_if_alike, Button, ButtonKind, Focus, Press, Scrollbar, Visual};
use crate::icons::{self, Icon};
use crate::input::{Event, Key, WheelStep};
use crate::paint::{Font, Painter, Rect, Text};
use crate::theme::{CONTROL, CORNER, FOCUS, GAP, ROW};
use std::ops::Range;

/// Height of a row with a second line.
const TALL: f32 = 44.0;
/// Width of the button of an empty list.
const ACTION: f32 = 160.0;

/// What a row shows. The list asks only for rows on screen.
///
/// Make one with [`Row::new`] and the methods that follow it.
#[derive(Clone, Default)]
#[non_exhaustive]
pub struct Row {
    /// The main text.
    pub text: String,
    /// Dimmer: after the main text, or under it in a list of two lines.
    pub detail: String,
    /// At the right, such as a shortcut or a date.
    pub trailing: String,
    /// Byte ranges of `text` that matched a search; shown bold and underlined.
    pub matched: Vec<Range<usize>>,
    /// Before the text.
    pub icon: Option<Icon>,
    /// Shorten a text too long in its middle, so that its end, such as the extension
    /// of a file name, stays in sight.
    pub middle: bool,
    /// Draw the text with every character as wide as the next.
    pub mono: bool,
    /// Keep the renderer from remembering anything of this row.
    pub sensitive: bool,
    /// The title of the rows that follow it: small and dim. [`Items::enabled`] must say
    /// that it cannot be chosen.
    pub heading: bool,
}

/// The words stay out: they may be someone's.
impl std::fmt::Debug for Row {
    fn fmt(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
        f.debug_struct("Row").field("icon", &self.icon).finish_non_exhaustive()
    }
}

impl Row {
    /// A row of this text and nothing else.
    pub fn new(text: impl Into<String>) -> Row {
        Row { text: text.into(), ..Row::default() }
    }
    /// Sets [`Row::detail`].
    pub fn detail(mut self, detail: impl Into<String>) -> Row {
        self.detail = detail.into();
        self
    }
    /// Sets [`Row::trailing`].
    pub fn trailing(mut self, trailing: impl Into<String>) -> Row {
        self.trailing = trailing.into();
        self
    }
    /// Sets [`Row::matched`].
    pub fn matched(mut self, matched: Vec<Range<usize>>) -> Row {
        self.matched = matched;
        self
    }
    /// Sets [`Row::icon`].
    pub fn icon(mut self, icon: Icon) -> Row {
        self.icon = Some(icon);
        self
    }
    /// Sets [`Row::middle`].
    pub fn middle(mut self) -> Row {
        self.middle = true;
        self
    }
    /// Sets [`Row::mono`].
    pub fn mono(mut self) -> Row {
        self.mono = true;
        self
    }
    /// Sets [`Row::sensitive`].
    pub fn sensitive(mut self) -> Row {
        self.sensitive = true;
        self
    }
    /// Sets [`Row::heading`].
    pub fn heading(mut self) -> Row {
        self.heading = true;
        self
    }
}

/// The data a list shows, held by the caller and asked for by index only as needed.
pub trait Items {
    /// How many there are.
    fn count(&self) -> usize;
    /// What stays the same for an item while others come and go around it. No two
    /// items may share one; a debug build checks this on every update.
    fn id(&self, index: usize) -> u64;
    /// How an item looks.
    fn row(&self, index: usize) -> Row;
    /// Whether an item can be chosen.
    fn enabled(&self, _index: usize) -> bool {
        true
    }
    /// Where the item with this id is now. Override it if a scan is too slow.
    fn position(&self, id: u64) -> Option<usize> {
        (0..self.count()).find(|&i| self.id(i) == id)
    }
}

/// What happened to a list.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[non_exhaustive]
pub enum ListAction {
    /// The item at this index, with this id, was selected by a click or a key.
    Selected(usize, u64),
    /// Open the item at this index, with this id: a double click or Enter.
    Activated(usize, u64),
    /// The button of the empty list was pressed.
    EmptyAction,
}

/// A list of any length with one item selected. Only rows on screen cost anything.
///
/// The selection belongs to an item, not to a place. Call [`List::update`] when the data
/// change. A count or a selected item that no longer matches is noticed by itself at the
/// next event or painting, so no order of calls reaches past the data.
#[derive(Clone)]
pub struct List {
    /// Keyboard focus, set by the caller. A floating list is left without.
    pub focus: Focus,
    /// What a notch of the wheel moves.
    pub wheel: WheelStep,
    /// Words of guidance while there is nothing to show.
    empty: String,
    /// Offered under those words.
    action: Option<Button>,
    row_height: f32,
    rect: Rect,
    count: usize,
    /// Index and id.
    selected: Option<(usize, u64)>,
    /// By id.
    press: Press<u64>,
    /// The item the button last went down on.
    pressed: Option<u64>,
    /// Whether the last press was on an item that had not been drawn there, and so did
    /// nothing. [`List::reset`] leaves it: it is about the clicks, not the data.
    refused: bool,
    /// What Enter would act on has changed (another item under the selection, or the
    /// empty list or its button come in), and it has been neither drawn nor chosen since.
    unseen: bool,
    /// Whether it has been painted, so that there is a picture to be behind.
    painted: bool,
    /// Where the last painting showed each item, by id, and `None` for the button of
    /// the empty list.
    drawn: Vec<(Rect, Option<u64>)>,
    /// While there is no room for a row: whether the selected one is to show once
    /// there is.
    show_later: bool,
    /// Where the mouse was last seen over the window.
    pointer: Option<(f32, f32)>,
    bar: Scrollbar,
}

impl std::fmt::Debug for List {
    fn fmt(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
        let mut s = f.debug_struct("List");
        s.field("rect", &self.rect).field("count", &self.count).field("selected", &self.selected());
        s.finish_non_exhaustive()
    }
}

impl List {
    /// An empty list with rows of one line; `empty` is what it says without items.
    pub fn new(empty: &str) -> List {
        List {
            focus: Focus::None,
            wheel: WheelStep::default(),
            empty: empty.into(),
            action: None,
            row_height: ROW,
            rect: Rect::default(),
            count: 0,
            selected: None,
            press: Press::default(),
            pressed: None,
            refused: false,
            unseen: false,
            painted: false,
            drawn: vec![],
            show_later: true,
            pointer: None,
            bar: Scrollbar::default(),
        }
    }

    /// The same with rows of two lines, the detail under the text.
    pub fn two_line(empty: &str) -> List {
        List { row_height: TALL, ..List::new(empty) }
    }

    /// Puts a button under the words of the empty list.
    pub fn with_action(mut self, label: &str) -> List {
        self.action = Some(Button::new(label, ButtonKind::Normal));
        self.layout();
        self
    }

    /// Changes the words of the empty list and its button, as for an empty folder, no
    /// results, or still loading.
    pub fn set_empty(&mut self, words: &str, action: Option<&str>) {
        let same_button = self.action.as_ref().map(|b| b.label.as_str()) == action;
        self.unseen |= self.painted && self.count == 0 && !(same_button && self.empty == words);
        self.empty = words.into();
        // A new button would forget a press held on this one.
        if !same_button {
            self.action = action.map(|a| Button::new(a, ButtonKind::Normal));
        }
        self.layout();
    }

    /// Height of one row.
    pub fn row_height(&self) -> f32 {
        self.row_height
    }

    /// Places the list. A selected row that showed still shows afterwards; scrolled
    /// away from, it stays away. While there is no room for a row the position is kept.
    pub fn set_rect(&mut self, rect: Rect) {
        if !rect.is_finite() {
            return;
        }
        let show = self.selected.is_none_or(|s| self.shows(s.0));
        self.rect = rect;
        self.layout();
        if !self.has_room() {
            self.show_later = show;
        } else if let Some((i, _)) = self.selected.filter(|_| show) {
            self.reveal(i);
        }
    }

    /// Where the list is.
    pub fn rect(&self) -> Rect {
        self.rect
    }

    fn layout(&mut self) {
        let r = self.rect;
        let w = Scrollbar::WIDTH.min(r.w);
        self.bar.rect = Rect::new(r.right() - w, r.y, w, r.h);
        self.bar.set_range(self.count as f64 * f64::from(self.row_height), f64::from(r.h));
        if let Some(b) = &mut self.action {
            let width = ACTION.min(r.w);
            let y = r.y + 2.0 * GAP + ROW;
            // Only what shows can be clicked.
            b.rect = Rect::new(r.x + ((r.w - width) / 2.0).floor(), y, width, CONTROL.min(r.bottom() - y));
        }
    }

    /// The offset nearest to the present one that shows a row. In a list lower than a
    /// row, its top wins.
    fn revealing(&self, index: usize) -> f64 {
        let h = f64::from(self.row_height);
        let top = index as f64 * h;
        self.bar.offset().max(top + h - self.bar.view()).min(top)
    }

    fn has_room(&self) -> bool {
        self.bar.view() >= f64::from(self.row_height)
    }

    /// Whether the selected row, at `index`, is to be kept in sight: it shows whole, or,
    /// without room for a row, it did before or has been chosen since. Before the list
    /// has a size, it counts as shown.
    fn shows(&self, index: usize) -> bool {
        if self.has_room() {
            self.revealing(index) == self.bar.offset()
        } else {
            self.show_later
        }
    }

    /// Scrolls a row into sight. Before the list has a size, there is nowhere to.
    fn reveal(&mut self, index: usize) {
        if self.bar.view() > 0.0 {
            self.bar.scroll_to(self.revealing(index));
        }
    }

    /// The same, and with the first item of a section its title, as far as both fit.
    /// Not for the mouse: a row must not move from under it.
    fn reveal_titled(&mut self, index: usize, items: &dyn Items) {
        self.show_later = true;
        let mut from = index;
        while from > 0 && !items.enabled(from - 1) && items.row(from - 1).heading {
            from -= 1;
        }
        // What is above the first item of all can be reached in no other way.
        if index > 0 && index < self.page() && self.scan(items, index - 1, true).is_none() {
            from = 0;
        }
        self.reveal(from);
        self.reveal(index);
    }

    /// The scroll position, in DIPs from the top of the first row.
    pub fn offset(&self) -> f64 {
        self.bar.offset()
    }

    /// Scrolls, as to restore a position; kept within the data of the last update.
    pub fn scroll_to(&mut self, offset: f64) {
        self.show_later = false;
        self.bar.scroll_to(offset);
        self.press.hover = None;
    }

    /// Forgets selection and scrolling: for a list opened again or given other data.
    pub fn reset(&mut self) {
        (self.count, self.selected) = (0, None);
        (self.unseen, self.show_later) = (self.painted, true);
        self.release();
        // Opened again in the same place, it has shown nothing there yet.
        self.drawn.clear();
        self.bar = Scrollbar::default();
        self.layout();
    }

    /// Takes changed data. The selected item stays selected wherever it now is; if it
    /// has gone, the one nearest its place is. The view moves only if the selected row
    /// was showing, so what the person scrolled to stays.
    pub fn update(&mut self, items: &dyn Items) {
        let was = self.selected;
        // With nothing selected yet, choose by what is at the top now.
        let shown = was.is_none_or(|s| self.shows(s.0));
        let top = (self.bar.offset() / f64::from(self.row_height)) as usize;
        let count = items.count();
        // What was held belonged to the other of the two faces of the list.
        if (count == 0) != (self.count == 0) {
            self.release();
            self.unseen |= self.painted;
        }
        debug_assert!(unique(items, count), "Items::id must be unique");
        self.count = count;
        self.layout();
        let kept = was.and_then(|(_, id)| items.position(id)).filter(|&i| i < self.count && items.enabled(i));
        let found = kept.or_else(|| self.nearest(items, was.map_or(top, |s| s.0)));
        self.selected = found.map(|i| (i, items.id(i)));
        let changed = self.selected_id() != was.map(|s| s.1);
        // Without a painting yet, a first selection replaces nothing anyone saw.
        self.unseen |= changed && (was.is_some() || self.painted);
        self.let_go(items);
        // Without room for a row, the position stays for when there is.
        if let Some(i) = found.filter(|_| shown && self.has_room()) {
            self.reveal(i);
        }
        self.rehover(items);
    }

    /// A press on an item that has gone or cannot be chosen any more is over, also if
    /// it is back before the button is released. What the last press was on, which a
    /// double click goes by, is forgotten only for one that cannot be chosen.
    fn let_go(&mut self, items: &dyn Items) {
        let at = |id| items.position(id).filter(|&i| i < self.count);
        if self.press.held.is_some_and(|id| !at(id).is_some_and(|i| items.enabled(i))) {
            self.press.held = None;
        }
        let off = |id| at(id).is_some_and(|i| !items.enabled(i));
        if self.pressed.is_some_and(off) {
            self.pressed = None;
        }
    }

    fn release(&mut self) {
        self.press = Press::default();
        self.pressed = None;
        self.bar.event(&Event::CaptureLost);
        if let Some(b) = &mut self.action {
            b.release();
        }
    }

    /// Updates if the data no longer match what is held.
    fn follow(&mut self, items: &dyn Items) {
        let count = items.count();
        let gone = |(i, id): (usize, u64)| i >= count || items.id(i) != id || !items.enabled(i);
        if count == self.count && !self.selected.is_some_and(gone) {
            return;
        }
        self.update(items);
    }

    /// The index of the selected item, as of the last update, event or painting.
    pub fn selected(&self) -> Option<usize> {
        self.selected.map(|s| s.0)
    }

    /// The id of the selected item.
    pub fn selected_id(&self) -> Option<u64> {
        self.selected.map(|s| s.1)
    }

    /// Selects an item and scrolls it into sight; one that is not there is ignored.
    /// Once the list has been painted, Enter waits for another item chosen this way to
    /// be drawn.
    pub fn select(&mut self, index: usize, items: &dyn Items) {
        self.follow(items);
        let was = self.selected_id();
        if self.choose(index, items) {
            self.unseen |= self.painted && self.selected_id() != was;
            self.reveal_titled(index, items);
        }
    }

    /// Selects without scrolling; false for one that is not there.
    fn choose(&mut self, index: usize, items: &dyn Items) -> bool {
        let there = index < self.count && items.enabled(index);
        if there {
            self.selected = Some((index, items.id(index)));
        }
        there
    }

    /// Selects what the mouse is on.
    fn pick(&mut self, index: usize, items: &dyn Items) {
        if self.choose(index, items) {
            (self.unseen, self.show_later) = (false, true);
            self.reveal(index);
        }
    }

    /// The first enabled item from `from` on, or with `back` from there towards the start.
    fn scan(&self, items: &dyn Items, from: usize, back: bool) -> Option<usize> {
        if back {
            (0..self.count.min(from.saturating_add(1))).rev().find(|&i| items.enabled(i))
        } else {
            (from..self.count).find(|&i| items.enabled(i))
        }
    }

    /// The enabled item closest to a place; the one after wins a tie.
    fn nearest(&self, items: &dyn Items, at: usize) -> Option<usize> {
        let at = at.min(self.count.checked_sub(1)?);
        let after = self.scan(items, at, false);
        let before = at.checked_sub(1).and_then(|i| self.scan(items, i, true));
        match (before, after) {
            (Some(b), Some(a)) => Some(if at - b < a - at { b } else { a }),
            (b, a) => a.or(b),
        }
    }

    /// The rows that show, wholly or in part.
    fn visible(&self) -> Range<usize> {
        if self.bar.view() <= 0.0 {
            return 0..0;
        }
        let h = f64::from(self.row_height);
        let first = (self.bar.offset() / h) as usize;
        let end = ((self.bar.offset() + self.bar.view()) / h).ceil() as usize;
        first.min(self.count)..end.min(self.count)
    }

    /// Where a row is, also one scrolled out of sight; `None` for a row that is not
    /// there.
    pub fn row_rect(&self, index: usize) -> Option<Rect> {
        (index < self.count).then(|| self.place_of(index))
    }

    fn place_of(&self, index: usize) -> Rect {
        let y = (index as f64 * f64::from(self.row_height) - self.bar.offset()) as f32;
        let w = self.rect.w - if self.bar.needed() { Scrollbar::WIDTH } else { 0.0 };
        Rect::new(self.rect.x, self.rect.y + y, w, self.row_height)
    }

    /// The row at a point, enabled or not, as for a context menu.
    pub fn row_at(&self, x: f32, y: f32) -> Option<usize> {
        if !self.rect.contains(x, y) || self.on_bar(x, y) {
            return None;
        }
        let row = ((f64::from(y - self.rect.y) + self.bar.offset()) / f64::from(self.row_height)) as usize;
        (row < self.count).then_some(row)
    }

    pub(crate) fn on_bar(&self, x: f32, y: f32) -> bool {
        self.bar.needed() && self.bar.rect.contains(x, y)
    }

    /// See `refused`.
    pub(crate) fn refused(&self) -> bool {
        self.refused
    }

    /// Lets go of whatever is held.
    pub(crate) fn cancel_press(&mut self) {
        self.press.held = None;
    }

    /// The enabled item at a point.
    fn item_at(&self, x: f32, y: f32, items: &dyn Items) -> Option<usize> {
        self.row_at(x, y).filter(|&i| items.enabled(i))
    }

    /// Whether the last painting showed this item, or with `None` the button of the
    /// empty list, at this point. Before the first there is no picture to go by.
    fn as_drawn(&self, x: f32, y: f32, id: Option<u64>) -> bool {
        !self.painted || self.drawn.iter().any(|d| d.1 == id && d.0.contains(x, y))
    }

    /// What is under the pointer after the rows have moved under it.
    fn rehover(&mut self, items: &dyn Items) {
        let at = self.pointer.and_then(|(x, y)| self.item_at(x, y, items));
        self.press.hover = at.map(|i| items.id(i));
    }

    /// Rows that fit, never none.
    fn page(&self) -> usize {
        ((self.bar.view() / f64::from(self.row_height)) as usize).max(1)
    }

    /// Keys while nothing can be selected: they scroll.
    fn scroll_key(&mut self, key: Key) {
        let (h, page) = (f64::from(self.row_height), self.page() as f64);
        let to = match key {
            Key::Up => self.bar.offset() - h,
            Key::Down => self.bar.offset() + h,
            Key::PageUp => self.bar.offset() - page * h,
            Key::PageDown => self.bar.offset() + page * h,
            Key::Home => 0.0,
            Key::End => self.bar.max(),
            _ => return,
        };
        self.show_later = false;
        self.bar.scroll_to(to);
    }

    fn key(&mut self, key: Key, items: &dyn Items) -> Option<ListAction> {
        let Some((at, id)) = self.selected else {
            self.scroll_key(key);
            return None;
        };
        let page = self.page();
        let to = match key {
            Key::Enter => return Some(ListAction::Activated(at, id)),
            Key::Up => at.checked_sub(1).and_then(|i| self.scan(items, i, true)),
            Key::Down => self.scan(items, at + 1, false),
            Key::Home => self.scan(items, 0, false),
            Key::End => self.scan(items, usize::MAX, true),
            Key::PageUp => {
                let i = at.saturating_sub(page);
                self.scan(items, i, true).or_else(|| self.scan(items, i, false))
            }
            Key::PageDown => {
                let i = at.saturating_add(page).min(self.count.saturating_sub(1));
                self.scan(items, i, false).or_else(|| self.scan(items, i, true))
            }
            _ => return None,
        };
        // At an end, stay, but bring the selection back into sight.
        let Some(to) = to.filter(|&to| to != at) else {
            self.reveal_titled(at, items);
            return None;
        };
        self.select(to, items);
        self.unseen = false;
        Some(ListAction::Selected(to, self.selected?.1))
    }

    /// Follows the mouse, the wheel and the keys.
    pub fn event(&mut self, event: &Event, items: &dyn Items) -> Option<ListAction> {
        if !event.is_finite() {
            return None;
        }
        self.follow(items);
        match *event {
            Event::Move(x, y) | Event::Down(x, y) | Event::DoubleClick(x, y) | Event::Up(x, y) => {
                self.pointer = Some((x, y));
            }
            Event::Leave => self.pointer = None,
            _ => {}
        }
        if self.count == 0 {
            // Nor press a button that has not been shown.
            let press = matches!(event, Event::Key(Key::Enter | Key::Space) | Event::Down(..) | Event::DoubleClick(..));
            if self.unseen && press {
                return None;
            }
            if let Event::Down(x, y) | Event::DoubleClick(x, y) | Event::Up(x, y) = *event {
                let moved = self.action.as_ref().is_some_and(|b| b.rect.contains(x, y)) && !self.as_drawn(x, y, None);
                if let Some(b) = self.action.as_mut().filter(|_| moved) {
                    b.release();
                    return None;
                }
            }
            let button = self.action.as_mut()?;
            button.focus = self.focus;
            let pressed = button.event(event);
            self.focus = button.focus;
            return pressed.then_some(ListAction::EmptyAction);
        }
        match *event {
            Event::Key(key) => {
                if self.focus == Focus::Pointer {
                    self.focus = Focus::Keyboard;
                }
                // Never open an item that no painting has had as the selected one, in view
                // or scrolled out of it. The press is dropped, not kept for later.
                if self.unseen && key == Key::Enter {
                    return None;
                }
                let action = self.key(key, items);
                self.rehover(items);
                return action;
            }
            Event::Wheel(notches) => {
                let rows = match self.wheel {
                    WheelStep::Rows(n) => f64::from(n),
                    WheelStep::Page => self.page() as f64,
                };
                let by = f64::from(notches) * rows * f64::from(self.row_height);
                self.show_later = false;
                self.bar.scroll_to(self.bar.offset() - by);
                self.rehover(items);
                return None;
            }
            Event::Down(x, y) | Event::DoubleClick(x, y)
                if self.rect.contains(x, y) && self.focus == Focus::Keyboard =>
            {
                self.focus = Focus::Pointer;
            }
            _ => {}
        }
        // A double click opens only what the press before it was on; where another item
        // has taken that place in between, this is one more press.
        let first = self.pressed;
        if let Event::Down(x, y) | Event::DoubleClick(x, y) = *event {
            let hit = self.item_at(x, y, items).map(|i| items.id(i));
            // Nor choose by the mouse what has not been drawn where it is pressed.
            self.refused = hit.is_some_and(|id| !self.as_drawn(x, y, Some(id)));
            if self.refused {
                (self.press.held, self.pressed) = (None, None);
                return None;
            }
            self.pressed = hit;
        }
        let was_dragging = self.bar.dragging();
        if self.bar.event(event) {
            self.show_later = false;
        }
        if was_dragging || self.bar.dragging() {
            self.press = Press::default();
            return None;
        }
        if let Event::DoubleClick(x, y) = *event {
            let hit = self.item_at(x, y, items).map(|i| (i, items.id(i)));
            if let Some((index, id)) = hit.filter(|h| Some(h.1) == first) {
                self.pick(index, items);
                return Some(ListAction::Activated(index, id));
            }
        }
        let mut press = self.press;
        let clicked = press.pointer(event, |x, y| self.item_at(x, y, items).map(|i| items.id(i)));
        self.press = press;
        let id = clicked?;
        // The release too: the rows may hold other items than were drawn.
        if matches!(*event, Event::Up(x, y) if !self.as_drawn(x, y, Some(id))) {
            return None;
        }
        let index = items.position(id).filter(|&i| i < self.count && items.enabled(i))?;
        self.pick(index, items);
        Some(ListAction::Selected(index, id))
    }

    /// Draws the rows on screen, or the guidance of an empty list.
    pub fn paint(&mut self, p: &mut Painter, items: &dyn Items) {
        self.follow(items);
        // Rows may have moved under a resting pointer, as after a new size or selection.
        self.rehover(items);
        // What has no width or height has not been seen.
        let seen = match &self.action {
            Some(b) if self.count == 0 => b.rect.w > 0.0 && b.rect.h > 0.0,
            _ => self.place_of(0).w > 0.0 && self.rect.h > 0.0,
        };
        if seen {
            (self.unseen, self.painted) = (false, true);
        }
        self.drawn.clear();
        for i in self.visible() {
            // Only the part inside the list shows.
            let r = self.place_of(i);
            let y = r.y.max(self.rect.y);
            self.drawn.push((Rect::new(r.x, y, r.w, r.bottom().min(self.rect.bottom()) - y), Some(items.id(i))));
        }
        if let Some(b) = self.action.as_ref().filter(|_| self.count == 0) {
            self.drawn.push((b.rect, None));
        }
        let t = p.theme;
        p.fill(self.rect, 0.0, t.surface);
        p.clip(self.rect, |p| {
            if self.count == 0 {
                let r = self.rect;
                let words = Rect::new(r.x + 2.0 * GAP, r.y, r.w - 4.0 * GAP, ROW.min(r.h));
                p.text(Text::new(words, &self.empty, Font::Body, t.text_dim).centered());
                if let Some(mut b) = self.action.clone() {
                    b.focus = self.focus;
                    b.paint(p);
                }
                return;
            }
            for i in self.visible() {
                self.paint_row(p, i, items);
            }
            self.bar.paint(p);
        });
        // Without a selected row or a button to carry it, the list itself shows focus.
        let carried = if self.count == 0 { self.action.is_some() } else { self.selected.is_some() };
        if self.focus == Focus::Keyboard && !carried {
            p.frame(self.rect, CORNER, FOCUS, t.accent);
        }
    }

    fn paint_row(&self, p: &mut Painter, i: usize, items: &dyn Items) {
        let t = p.theme;
        let r = self.place_of(i);
        let row = items.row(i);
        let (id, enabled) = (items.id(i), items.enabled(i));
        debug_assert!(!(row.heading && enabled), "a heading cannot be chosen");
        let selected = self.selected.is_some_and(|s| s.1 == id);
        if selected {
            p.fill(r, CORNER, t.selected);
            // A bar as well as a colour marks the selection.
            let color = if t.accent == t.selected { t.on_selected } else { t.accent };
            p.mark(Rect::new(r.x + 2.0, r.y + 6.0, 3.0, r.h - 12.0), 1.5, color);
            if self.focus == Focus::Keyboard {
                // Inside the selection, which is what it has to stand out from.
                p.frame(r.inset(1.0), CORNER - 1.0, FOCUS, color);
            }
        } else if !row.heading {
            let visual = self.press.visual(id, !enabled);
            let fill = match visual {
                Visual::Hover => Some(t.hover),
                Visual::Pressed => Some(t.pressed),
                Visual::Disabled => Some(t.disabled),
                Visual::Normal => None,
            };
            if let Some(fill) = fill {
                p.fill(r, CORNER, fill);
                outline_if_alike(p, r, visual, fill, t.surface, t.accent);
                // The fills of hover and press are close: an edge says it is held.
                if visual == Visual::Pressed && fill != t.surface {
                    p.frame(r, CORNER, 1.0, t.accent);
                }
                // Where the fill cannot say disabled, a dash does.
                if visual == Visual::Disabled && fill == t.surface {
                    p.mark(Rect::new(r.x + 2.0, r.y + r.h / 2.0 - 1.0, 6.0, 2.0), 0.0, t.text_disabled);
                }
            }
        }
        let (ink, dim) = match () {
            _ if selected => (t.on_selected, t.on_selected),
            _ if row.heading => (t.text_dim, t.text_dim),
            _ if !enabled => (t.text_disabled, t.text_disabled),
            // Explaining text is not promised to show on a held row.
            _ if self.press.visual(id, false) == Visual::Pressed => (t.text, t.text),
            _ => (t.text, t.text_dim),
        };
        let tall = self.row_height >= TALL;
        // The first line: in a tall row, above the middle.
        let top = if tall { Rect::new(r.x, r.y + 3.0, r.w, Font::Body.line()) } else { r };
        let mut x = r.x + 3.0 * GAP;
        if let Some(icon) = row.icon {
            p.icon(Rect::new(x, r.y, icons::SIZE, r.h), icon, dim);
            x += icons::SIZE + 2.0 * GAP;
        }
        let mut end = r.right() - 2.0 * GAP;
        let keep = |t: Text| if row.sensitive { t.sensitive() } else { t };
        // Marks are drawn bold, which is wider.
        let measure = |p: &Painter, s: &str, marked: &[Range<usize>], font: Font| {
            let width = if !marked.is_empty() {
                let line = Rect::new(0.0, 0.0, 1.0e6, font.line());
                p.measure_text(&keep(Text::new(line, s, font, 0).marked(marked))).0
            } else if row.sensitive {
                p.measure_sensitive(s, font, None).0
            } else {
                p.measure(s, font, None).0
            };
            width.ceil()
        };
        if !row.trailing.is_empty() {
            let w = measure(p, &row.trailing, &[], Font::Small).min((end - x).max(0.0) * 0.5);
            p.text(keep(Text::new(Rect::new(end - w, top.y, w, top.h), &row.trailing, Font::Small, dim).end()));
            end -= w + 3.0 * GAP;
        }
        let font = match () {
            _ if row.heading => Font::Small,
            _ if row.mono => Font::Mono,
            _ => Font::Body,
        };
        let (words, matched) = if row.middle {
            elide_middle(&row.text, &row.matched, end - x, |s, m| measure(p, s, m, font))
        } else {
            (row.text.clone(), row.matched.clone())
        };
        p.text(keep(Text::new(Rect::new(x, top.y, end - x, top.h), &words, font, ink).marked(&matched)));
        if tall {
            let under = Rect::new(x, top.bottom(), r.right() - 2.0 * GAP - x, Font::Small.line());
            p.text(keep(Text::new(under, &row.detail, Font::Small, dim)));
        } else {
            let after = x + measure(p, &words, &matched, font) + 3.0 * GAP;
            // A detail cut to a few letters says nothing.
            if end - after >= 6.0 * GAP {
                p.text(keep(Text::new(Rect::new(after, r.y, end - after, r.h), &row.detail, Font::Small, dim)));
            }
        }
    }
}

fn unique(items: &dyn Items, count: usize) -> bool {
    let mut seen = std::collections::HashSet::new();
    (0..count).all(|i| seen.insert(items.id(i)))
}

/// The longest ending kept of a shortened name, and the longest extension looked for.
const TAIL: usize = 24;
/// The most characters of the start that are tried; no row is wider.
const HEAD: usize = 512;

/// Whether cutting before `at` takes a character apart that is drawn as one: a letter and
/// its marks, or an emoji of several.
fn splits(text: &str, at: usize) -> bool {
    let joined = text[..at].ends_with('\u{200D}');
    // Flags are pairs of letters, counted from where the letters begin. No more than 64 are counted back,
    // and past that nothing is cut, because where a pair begins is not known there.
    let letter = |c: char| matches!(c, '\u{1F1E6}'..='\u{1F1FF}');
    let letters = || text[..at].chars().rev().take(64).take_while(|&c| letter(c)).count();
    let in_a_flag = text[at..].starts_with(letter) && (letters() % 2 == 1 || letters() == 64);
    joined
        || in_a_flag
        || at > 0
            && text[at..].starts_with(|c| {
                matches!(c, '\u{300}'..='\u{36F}' | '\u{200D}' | '\u{20D0}'..='\u{20FF}'
        | '\u{3099}' | '\u{309A}' | '\u{FE00}'..='\u{FE0F}' | '\u{1F3FB}'..='\u{1F3FF}' | '\u{E0100}'..='\u{E01EF}')
            })
}

/// Shortens `text` in its middle to fit `width`, keeping its extension and a few
/// characters before it, and moves the matched ranges along.
fn elide_middle(
    text: &str,
    matched: &[Range<usize>],
    width: f32,
    measure: impl Fn(&str, &[Range<usize>]) -> f32,
) -> (String, Vec<Range<usize>>) {
    let short = text.chars().nth(HEAD).is_none();
    if short && measure(text, matched) <= width {
        return (text.to_string(), matched.to_vec());
    }
    let whole = |at: &usize| !splits(text, *at);
    let starts: Vec<usize> = text.char_indices().map(|c| c.0).take(HEAD).filter(whole).collect();
    let back: Vec<usize> = text.char_indices().rev().map(|c| c.0).take(TAIL).filter(whole).collect();
    let extension = back.iter().position(|&at| text[at..].starts_with('.')).map_or(0, |n| n + 1);
    let mut tail = (extension + 4).max(8).min(back.len());
    let join = |head: usize, tail: usize| {
        let from = if tail == 0 { text.len() } else { back[tail - 1] };
        // The head stops where the tail starts.
        let to = starts.get(head).copied().unwrap_or(text.len()).min(from);
        (to, from, format!("{}\u{2026}{}", &text[..to], &text[from..]))
    };
    let gap = '\u{2026}'.len_utf8();
    // Where the marks are in a text cut at `to` and `from`.
    let shift = |to: usize, from: usize| {
        let mut moved = vec![];
        for r in matched.iter().filter(|r| r.start < r.end && r.end <= text.len()) {
            if r.start < to {
                moved.push(r.start..r.end.min(to));
            }
            if r.end > from {
                moved.push(r.start.max(from) - from + to + gap..r.end - from + to + gap);
            }
        }
        moved
    };
    let fits = |head: usize, tail: usize| {
        let (to, from, out) = join(head, tail);
        measure(&out, &shift(to, from)) <= width
    };
    while tail > 0 && !fits(0, tail) {
        tail -= 1;
    }
    let (mut low, mut high) = (0, if short { starts.len() } else { starts.len() - 1 });
    while low < high {
        let mid = (low + high).div_ceil(2);
        if fits(mid, tail) {
            low = mid;
        } else {
            high = mid - 1;
        }
    }
    let (to, from, out) = join(low, tail);
    (out, shift(to, from))
}

#[cfg(test)]
pub(crate) mod tests;
