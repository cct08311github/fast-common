use super::*;
use crate::fake::Fake;
use crate::paint::Measure;
use crate::paint::{Painter, Shape};
use crate::theme::LIGHT;

/// Ids in order; odd multiples of 1000 cannot be chosen.
pub(crate) struct Ids(pub Vec<u64>);
impl Items for Ids {
    fn count(&self) -> usize {
        self.0.len()
    }
    fn id(&self, i: usize) -> u64 {
        self.0[i]
    }
    fn row(&self, i: usize) -> Row {
        Row { text: format!("項目 {}", self.0[i]), ..Row::default() }
    }
    fn enabled(&self, i: usize) -> bool {
        self.0[i] % 2000 != 1000
    }
}
pub(crate) fn ids(n: u64) -> Ids {
    Ids((1..=n).collect())
}

/// Ten rows high, at 10, 20.
fn list(items: &Ids) -> List {
    let mut l = List::new("還沒有筆記");
    l.set_rect(Rect::new(10.0, 20.0, 300.0, 10.0 * ROW));
    l.update(items);
    l
}
fn key(l: &mut List, items: &Ids, k: Key) -> Option<ListAction> {
    l.event(&Event::Key(k), items)
}
/// The middle of the n-th row on screen.
fn row(n: usize) -> (f32, f32) {
    (30.0, 20.0 + (n as f32 + 0.5) * ROW)
}
fn down(at: (f32, f32)) -> Event {
    Event::Down(at.0, at.1)
}
fn up(at: (f32, f32)) -> Event {
    Event::Up(at.0, at.1)
}
fn click(l: &mut List, items: &Ids, at: (f32, f32)) -> Option<ListAction> {
    l.event(&down(at), items);
    l.event(&up(at), items)
}

#[test]
fn empty_and_single() {
    let none = ids(0);
    let mut l = list(&none);
    assert_eq!((l.selected(), l.visible()), (None, 0..0));
    for k in [Key::Down, Key::End, Key::Enter, Key::PageDown] {
        assert_eq!(key(&mut l, &none, k), None);
    }
    assert_eq!(click(&mut l, &none, row(0)), None);
    l.select(3, &none);
    let one = ids(1);
    l.update(&one);
    assert_eq!((l.selected(), l.visible()), (Some(0), 0..1));
    assert_eq!(key(&mut l, &one, Key::Down), None);
    assert_eq!(key(&mut l, &one, Key::Enter), Some(ListAction::Activated(0, one.id(0))));
    assert_eq!(key(&mut l, &one, Key::Tab), None);
    assert_eq!(click(&mut l, &one, row(3)), None);
}

#[test]
fn a_click_selects_and_a_double_click_opens() {
    let items = ids(10);
    let mut l = list(&items);
    l.focus = Focus::Keyboard;
    assert_eq!(click(&mut l, &items, row(2)), Some(ListAction::Selected(2, items.id(2))));
    assert_eq!(l.focus, Focus::Pointer);
    assert_eq!(l.event(&Event::DoubleClick(row(2).0, row(2).1), &items), Some(ListAction::Activated(2, items.id(2))));
    assert_eq!(l.event(&up(row(2)), &items), None);
    assert_eq!(key(&mut l, &items, Key::Down), Some(ListAction::Selected(3, items.id(3))));
    assert_eq!(l.focus, Focus::Keyboard);
}

#[test]
fn the_button_of_an_empty_list() {
    let none = ids(0);
    let mut l = List::new("還沒有筆記").with_action("新增筆記");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
    l.update(&none);
    let at = (150.0, 8.0 + ROW + 10.0);
    assert_eq!(click(&mut l, &none, at), Some(ListAction::EmptyAction));
    // Keys reach the button only while the list has the focus.
    assert_eq!(key(&mut l, &none, Key::Enter), None);
    l.focus = Focus::Keyboard;
    assert_eq!(key(&mut l, &none, Key::Enter), Some(ListAction::EmptyAction));
    // With items again, the button is not there to press.
    let some = ids(10);
    l.update(&some);
    assert_eq!(click(&mut l, &some, at), Some(ListAction::Selected(1, some.id(1))));
}

#[test]
fn a_million_rows() {
    let items = ids(1_000_000);
    let mut l = list(&items);
    assert_eq!(l.visible(), 0..10);
    key(&mut l, &items, Key::End);
    // The last id is a multiple of 2000 with nothing over, so it can be chosen.
    assert_eq!((l.selected(), l.visible()), (Some(999_999), 999_990..1_000_000));
    key(&mut l, &items, Key::PageUp);
    assert_eq!(l.selected(), Some(999_989));
    key(&mut l, &items, Key::Up);
    assert_eq!((l.selected(), l.visible()), (Some(999_988), 999_988..999_998));
    key(&mut l, &items, Key::Home);
    assert_eq!(key(&mut l, &items, Key::Up), None);
    key(&mut l, &items, Key::PageDown);
    assert_eq!((l.selected(), l.visible()), (Some(10), 1..11));
    assert_eq!(click(&mut l, &items, row(2)), Some(ListAction::Selected(3, items.id(3))));
}

#[test]
fn keys_and_clicks_pass_over_disabled_items() {
    let items = Ids(vec![1000, 1, 3000, 2, 5000]);
    let mut l = list(&items);
    assert_eq!(l.selected(), Some(1));
    key(&mut l, &items, Key::Down);
    assert_eq!(l.selected(), Some(3));
    key(&mut l, &items, Key::Down);
    key(&mut l, &items, Key::End);
    assert_eq!(l.selected(), Some(3));
    key(&mut l, &items, Key::Up);
    key(&mut l, &items, Key::Up);
    assert_eq!(l.selected(), Some(1));
    assert_eq!(click(&mut l, &items, row(2)), None);
    l.select(2, &items);
    assert_eq!(l.selected(), Some(1));
    let all_off = Ids(vec![1000, 3000]);
    l.update(&all_off);
    assert_eq!(l.selected(), None);
    assert_eq!(key(&mut l, &all_off, Key::Enter), None);
}

#[test]
fn the_selection_follows_its_item() {
    let mut l = list(&ids(100));
    l.select(20, &ids(100));
    // Item 21 moves to the front, then results grow above it, then it goes.
    let moved = Ids(vec![7, 21, 9]);
    l.update(&moved);
    assert_eq!((l.selected(), l.visible()), (Some(1), 0..3));
    let grown = Ids((100..160).chain([21]).collect());
    l.update(&grown);
    assert_eq!(l.selected(), Some(60));
    assert!(l.visible().contains(&60));
    // Gone: the item now nearest its place.
    l.update(&Ids(vec![5, 6]));
    assert_eq!(l.selected(), Some(1));
    l.reset();
    l.update(&moved);
    assert_eq!(l.selected(), Some(0));
}

#[test]
fn stale_data_choose_nothing_else() {
    let mut l = list(&ids(5));
    let changed = Ids(vec![9, 8]);
    assert_eq!(key(&mut l, &changed, Key::Enter), None);
    let mut l = list(&ids(5));
    // Pressed on one item, released after another took its place.
    l.event(&down(row(0)), &ids(5));
    l.update(&changed);
    assert_eq!(l.event(&up(row(0)), &changed), None);
}

#[test]
fn moving_away_or_losing_the_capture_selects_nothing() {
    let items = ids(10);
    let mut l = list(&items);
    l.event(&down(row(0)), &items);
    assert_eq!(l.event(&up(row(2)), &items), None);
    l.event(&down(row(2)), &items);
    l.event(&Event::CaptureLost, &items);
    assert_eq!(l.event(&up(row(2)), &items), None);
}

#[test]
fn wheel_low_flat_and_tall_rows() {
    let items = ids(100);
    let mut l = list(&items);
    // Positive is away from the person: towards the start, as Windows has it.
    l.event(&Event::Wheel(-1.0), &items);
    assert_eq!(l.visible(), 3..13);
    l.event(&Event::Wheel(99.0), &items);
    assert_eq!(l.visible(), 0..10);
    l.set_rect(Rect::new(0.0, 0.0, 200.0, 5.0));
    assert_eq!(l.visible(), 0..1);
    key(&mut l, &items, Key::PageDown);
    assert_eq!((l.selected(), l.visible()), (Some(1), 1..2));
    l.set_rect(Rect::default());
    assert_eq!(l.visible(), 0..0);
    key(&mut l, &items, Key::End);
    let mut two = List::two_line("");
    two.set_rect(Rect::new(0.0, 0.0, 200.0, 440.0));
    two.update(&items);
    assert_eq!((two.row_height(), two.visible()), (TALL, 0..10));
}

/// Data that shrank without a word: the old code indexed past its end.
#[test]
fn data_changed_without_update_are_noticed() {
    for k in [Key::Down, Key::Up, Key::End, Key::PageDown, Key::PageUp, Key::Home, Key::Enter] {
        let mut l = list(&ids(100));
        l.select(90, &ids(100));
        key(&mut l, &ids(3), k);
        assert!(l.selected().is_some_and(|i| i < 3));
    }
    let mut l = list(&ids(100));
    l.select(90, &ids(100));
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    l.paint(&mut p, &ids(3));
    assert_eq!((l.selected(), l.offset()), (Some(2), 0.0));
    l.paint(&mut p, &ids(0));
    assert_eq!(l.selected(), None);
}

#[test]
fn update_and_resize_leave_a_scrolled_view_alone() {
    let items = ids(100);
    let mut l = list(&items);
    l.scroll_to(50.0 * f64::from(ROW));
    l.update(&items);
    l.set_rect(Rect::new(10.0, 20.0, 300.0, 8.0 * ROW));
    assert_eq!(l.visible(), 50..58);
    // A selected row that shows is kept showing.
    l.select(57, &items);
    l.set_rect(Rect::new(10.0, 20.0, 300.0, 4.0 * ROW));
    assert_eq!(l.visible(), 54..58);
}

#[test]
fn a_vanished_item_leaves_place_and_view() {
    let mut l = list(&ids(100));
    l.scroll_to(40.0 * f64::from(ROW));
    l.select(45, &ids(100));
    let without = Ids((1..=100).filter(|&i| i != 46).collect());
    l.update(&without);
    assert_eq!((l.selected(), l.visible()), (Some(45), 40..50));
    // The one after cannot be chosen: the one before is nearest.
    let mut off = Ids((1..=45).collect());
    off.0.push(1000);
    l.update(&off);
    assert_eq!(l.selected(), Some(44));
}

#[test]
fn with_nothing_to_select_keys_scroll_and_focus_shows() {
    let items = Ids((0..40).map(|i| 1000 + 2000 * i).collect());
    let mut l = list(&items);
    l.focus = Focus::Keyboard;
    let top = |l: &mut List, k| {
        assert_eq!(key(l, &items, k), None);
        l.visible().start
    };
    assert_eq!(top(&mut l, Key::Down), 1);
    assert_eq!(top(&mut l, Key::PageDown), 11);
    assert_eq!(top(&mut l, Key::End), 30);
    assert_eq!(top(&mut l, Key::PageUp), 20);
    assert_eq!(top(&mut l, Key::Up), 19);
    assert_eq!(top(&mut l, Key::Home), 0);
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    l.paint(&mut p, &items);
    let ringed = |s: &Shape| matches!(s, Shape::Frame { rect, .. } if *rect == l.rect());
    assert!(p.finish().iter().any(ringed));
}

#[test]
fn wheel_step_hover_and_nonsense() {
    let items = ids(100);
    let mut l = list(&items);
    l.event(&Event::Move(row(2).0, row(2).1), &items);
    l.wheel = WheelStep::Rows(5);
    l.event(&Event::Wheel(-1.0), &items);
    assert_eq!((l.visible().start, l.press.hover), (5, Some(8)));
    l.wheel = WheelStep::Page;
    l.event(&Event::Wheel(-1.0), &items);
    assert_eq!(l.visible().start, 15);
    for n in [f32::NAN, f32::INFINITY, f32::NEG_INFINITY] {
        for e in [Event::Wheel(n), Event::Move(n, 0.0), Event::Down(0.0, n)] {
            assert_eq!(l.event(&e, &items), None);
        }
        l.set_rect(Rect { x: n, y: 0.0, w: 10.0, h: 10.0 });
    }
    assert_eq!((l.visible().start, l.press.hover, l.rect().h), (15, Some(18), 10.0 * ROW));
}

#[test]
fn rows_points_and_offset_are_open_to_the_caller() {
    let items = ids(100);
    let mut l = list(&items);
    l.scroll_to(2.0 * f64::from(ROW));
    assert_eq!(l.offset(), 2.0 * f64::from(ROW));
    assert_eq!(l.row_at(row(0).0, row(0).1), Some(2));
    assert_eq!(l.row_rect(2).map(|r| (r.y, r.h)), Some((20.0, ROW)));
    assert_eq!((l.row_rect(100), l.row_at(0.0, 0.0)), (None, None));
}

/// Any event, any change of the data with or without saying so, any size, any order.
/// Indexing past the end of `Ids` panics, and Enter opens only what was seen or chosen.
#[test]
fn random_use_never_reaches_past_the_data() {
    for seed in 1..=60u64 {
        let mut state = seed.wrapping_mul(0x9E37_79B9_7F4A_7C15);
        let mut next = move |n: u64| {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            state % n
        };
        let mut items = ids(20);
        let mut l = if seed % 2 == 0 { List::new("") } else { List::two_line("").with_action("新增") };
        let coords = [-5.0, 0.0, 15.0, 40.0, 100.0, 299.0, 5000.0, f32::NAN, f32::INFINITY];
        let keys = [Key::Up, Key::Down, Key::Home, Key::End, Key::PageUp, Key::PageDown, Key::Enter, Key::Tab];
        let mut p = Painter::new(LIGHT, 1.0, &Fake);
        // What the last painting with room showed as selected, `None` before any, and
        // what the person has chosen by mouse or key since.
        let (mut drawn, mut chosen) = (None::<Option<u64>>, None::<u64>);
        // The item under the pointer at the last press, seen before the press scrolls.
        let mut pressed = None;
        let under = |l: &mut List, items: &Ids, x, y| {
            l.follow(items);
            let at = (l.count > 0).then(|| l.row_at(x, y)).flatten();
            at.filter(|&i| items.enabled(i)).map(|i| items.id(i))
        };
        for _ in 0..600 {
            let (x, y) = (coords[next(9) as usize], coords[next(9) as usize]);
            match next(20) {
                0 => {
                    let n = [0, 1, 2, 9, 30, 200][next(6) as usize];
                    let base = next(50);
                    items = Ids((base..base + n).map(|i| if next(4) == 0 { 1000 + 2000 * i } else { i }).collect());
                }
                1 => l.update(&items),
                2 => l.set_rect(Rect::new(0.0, 0.0, x, y)),
                3 => drop(l.event(&Event::Move(x, y), &items)),
                // A list ignores a position that is no number.
                4 if x.is_finite() && y.is_finite() => {
                    pressed = under(&mut l, &items, x, y);
                    l.event(&Event::Down(x, y), &items);
                }
                4 => drop(l.event(&Event::Down(x, y), &items)),
                5 if x.is_finite() && y.is_finite() => {
                    let now = under(&mut l, &items, x, y);
                    if let Some(ListAction::Activated(_, id)) = l.event(&Event::DoubleClick(x, y), &items) {
                        assert_eq!(Some(id), pressed);
                        chosen = Some(id);
                    }
                    pressed = now;
                }
                5 => drop(l.event(&Event::DoubleClick(x, y), &items)),
                6 => {
                    if let Some(ListAction::Selected(_, id)) = l.event(&Event::Up(x, y), &items) {
                        chosen = Some(id);
                    }
                }
                7 => drop(l.event(&Event::Wheel(x - 40.0), &items)),
                8 | 9 => match l.event(&Event::Key(keys[next(8) as usize]), &items) {
                    Some(ListAction::Activated(_, id)) => {
                        let seen = drawn.is_none_or(|d| d == Some(id) || chosen == Some(id));
                        assert!(seen, "seed {seed}: {id} opened unseen, {drawn:?} {chosen:?}");
                    }
                    Some(ListAction::Selected(_, id)) => chosen = Some(id),
                    _ => {}
                },
                10 => drop(l.event(&Event::CaptureLost, &items)),
                11 => drop(l.event(&Event::Leave, &items)),
                12 => l.select(next(300) as usize, &items),
                13 => l.scroll_to(f64::from(x) * 7.0),
                14 => l.reset(),
                // A click, the clicked item gone, and the second click.
                15 => {
                    l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
                    l.update(&items);
                    let (x, y) = (15.0, [15.0, 40.0, 100.0][next(3) as usize]);
                    let first = under(&mut l, &items, x, y);
                    l.event(&Event::Down(x, y), &items);
                    if let Some(ListAction::Selected(_, id)) = l.event(&Event::Up(x, y), &items) {
                        chosen = Some(id);
                    }
                    items.0.retain(|&id| Some(id) != first);
                    l.update(&items);
                    pressed = under(&mut l, &items, x, y);
                    if let Some(ListAction::Activated(_, id)) = l.event(&Event::DoubleClick(x, y), &items) {
                        assert_eq!(Some(id), first);
                        chosen = Some(id);
                    }
                }
                // Emptied while the thumb is dragged.
                16 => {
                    l.set_rect(Rect::new(0.0, 0.0, 300.0, 100.0));
                    l.update(&items);
                    let x = 300.0 - Scrollbar::WIDTH / 2.0;
                    pressed = under(&mut l, &items, x, 2.0);
                    l.event(&Event::Down(x, 2.0), &items);
                    items = ids(0);
                    l.update(&items);
                }
                _ => {
                    l.paint(&mut p, &items);
                    if l.rect().h > 0.0 {
                        (drawn, chosen) = (Some(l.selected_id()), None);
                    }
                    assert!(l.selected().is_none_or(|i| i < items.count()));
                    assert!(l.offset() >= 0.0 && l.offset().is_finite());
                }
            }
            // Nothing to scroll, nothing to drag.
            assert!(l.count > 0 || !l.bar.dragging(), "seed {seed}");
        }
    }
}

#[test]
fn a_long_name_keeps_its_end() {
    let width = |s: &str| Fake.measure(s, Font::Body, None).0;
    let name = "二〇二六年第四季度跨部門工作會議紀錄與後續追蹤事項彙整.docx";
    let at = |s: &str| name.find(s).map(|a| a..a + s.len()).unwrap();
    let (short, marked) = elide_middle(name, &[at("二〇"), at("docx"), at("部門")], 200.0, |s, _| width(s));
    assert!(short.starts_with("二〇") && short.ends_with("彙整.docx") && short.contains('…'), "{short}");
    assert!(width(&short) <= 200.0);
    let shown: Vec<&str> = marked.iter().map(|m| &short[m.clone()]).collect();
    assert_eq!(shown, ["二〇", "docx"]);
    assert_eq!(elide_middle("短.txt", &[], 200.0, |s, _| width(s)).0, "短.txt");
    for w in [0.0, 5.0, 40.0] {
        let (s, m) = elide_middle(name, std::slice::from_ref(&(0..name.len())), w, |s, _| width(s));
        assert!(s.contains('…') && m.iter().all(|m| s.get(m.clone()).is_some()), "{s}");
    }
    assert!(elide_middle(&"a".repeat(100_000), &[], 100.0, |s, _| width(s)).0.len() < 40);
    // Marks stay with their letter, and an emoji of several stays one.
    for one in ["e\u{301}", "👩\u{200D}💻", "葛\u{E0100}", "🇹🇼"] {
        let name = one.repeat(60);
        for w in 0..400 {
            let short = elide_middle(&name, &[], w as f32, |s, _| width(s)).0;
            assert!(short.split('\u{2026}').all(|part| part.replace(one, "").is_empty()), "{short} at {w}");
        }
    }
    assert!(elide_middle(&"\u{301}".repeat(1000), &[], 100.0, |s, _| width(s)).0.len() < 40);
}

fn texts(l: &mut List, items: &dyn Items) -> Vec<(String, bool)> {
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    l.paint(&mut p, items);
    let text = |s| match s {
        Shape::Text(t) => Some((t.text().to_string(), t.is_sensitive())),
        _ => None,
    };
    p.finish().into_iter().filter_map(text).collect()
}

#[test]
fn what_an_empty_list_says_can_change() {
    let none = ids(0);
    let mut l = list(&none);
    l.set_empty("讀取中", None);
    assert_eq!(texts(&mut l, &none), [("讀取中".to_string(), false)]);
    l.set_empty("沒有結果", Some("清除搜尋"));
    assert_eq!(texts(&mut l, &none).len(), 2);
    assert_eq!(click(&mut l, &none, (160.0, 20.0 + 8.0 + ROW + 4.0)), Some(ListAction::EmptyAction));
}

struct Secret;
impl Items for Secret {
    fn count(&self) -> usize {
        1
    }
    fn id(&self, _: usize) -> u64 {
        1
    }
    fn row(&self, _: usize) -> Row {
        let word = String::from("秘密");
        Row { text: word.clone(), detail: word.clone(), trailing: word, sensitive: true, ..Row::default() }
    }
}

#[test]
fn a_sensitive_row_is_marked_so_and_stays_out_of_debug() {
    let mut l = List::new("");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 100.0));
    let drawn = texts(&mut l, &Secret);
    assert!(drawn.len() == 3 && drawn.iter().all(|t| t.1), "{drawn:?}");
    let mut card = crate::widgets::Card::new(crate::widgets::CardKind::Info, "秘密", "秘密", "秘密", vec![]);
    card.place(0.0, 0.0, 300.0, &Fake);
    let mut toast = crate::widgets::Toast::default();
    toast.show("秘密", Some("秘密"), std::time::Instant::now());
    let mut tip = crate::widgets::Tooltip::default();
    tip.over(Some((Rect::default(), "秘密")), std::time::Instant::now());
    let button = Button::new("秘密", ButtonKind::Normal);
    let all = format!("{:?}{card:?}{toast:?}{tip:?}{button:?}{l:?}", Secret.row(0));
    assert!(!all.contains('秘'), "{all}");
}

#[test]
fn a_secret_is_never_measured_or_drawn_to_be_remembered() {
    use crate::fake::NoMemory;
    let drawn = |shapes: Vec<Shape>| {
        let secret = |s: &Shape| matches!(s, Shape::Text(t) if t.text().contains('秘'));
        assert!(shapes.iter().any(secret));
        assert!(shapes.iter().all(|s| !matches!(s, Shape::Text(t) if t.text().contains('秘') && !t.is_sensitive())));
    };
    struct Long;
    impl Items for Long {
        fn count(&self) -> usize {
            1
        }
        fn id(&self, _: usize) -> u64 {
            1
        }
        fn row(&self, _: usize) -> Row {
            Row::new("秘".repeat(80))
                .matched(std::iter::once(0..3).collect())
                .detail("秘密")
                .trailing("秘密")
                .middle()
                .sensitive()
        }
    }
    let now = std::time::Instant::now();
    let bounds = Rect::new(0.0, 0.0, 300.0, 200.0);

    let mut p = Painter::new(LIGHT, 1.0, &NoMemory);
    let mut l = List::new("");
    l.set_rect(bounds);
    l.paint(&mut p, &Long);
    drawn(p.finish());

    let mut p = Painter::new(LIGHT, 1.0, &NoMemory);
    let mut toast = crate::widgets::Toast::default();
    toast.show_sensitive("秘密", None, now);
    toast.place(bounds, &NoMemory);
    toast.paint(&mut p);
    drawn(p.finish());

    let mut p = Painter::new(LIGHT, 1.0, &NoMemory);
    let mut tip = crate::widgets::Tooltip::default();
    tip.over_sensitive(Some((Rect::default(), "秘密")), now);
    tip.paint(&mut p, bounds, now + std::time::Duration::from_secs(1));
    drawn(p.finish());
}

#[test]
fn a_double_click_opens_only_what_the_first_click_selected() {
    let mut items = ids(5);
    let mut l = list(&items);
    click(&mut l, &items, row(2));
    // Other data take the rows before the second click lands.
    items.0.iter_mut().for_each(|i| *i += 100);
    assert_eq!(l.event(&Event::DoubleClick(row(2).0, row(2).1), &items), None);
    let picked = l.event(&Event::Up(row(2).0, row(2).1), &items);
    assert!(matches!(picked, Some(ListAction::Selected(2, id)) if id == items.id(2)), "{picked:?}");
    assert_eq!(l.selected_id(), Some(items.id(2)));
}

#[test]
fn a_press_does_not_outlive_emptiness() {
    let (none, some) = (ids(0), ids(3));
    let mut l = list(&none);
    l.set_empty("", Some("新增"));
    let button = (160.0, 20.0 + 8.0 + ROW + 4.0);
    l.event(&Event::Down(button.0, button.1), &none);
    l.update(&some);
    l.update(&none);
    assert_eq!(l.event(&Event::Up(button.0, button.1), &none), None);
}

#[cfg(debug_assertions)]
#[test]
#[should_panic(expected = "unique")]
fn shared_ids_are_caught() {
    let mut items = ids(3);
    items.0[2] = items.0[0];
    list(&items);
}

#[test]
fn a_heading_is_a_quiet_title_that_stays_in_reach() {
    struct Groups;
    impl Items for Groups {
        fn count(&self) -> usize {
            40
        }
        fn id(&self, i: usize) -> u64 {
            i as u64
        }
        fn row(&self, i: usize) -> Row {
            if self.enabled(i) {
                Row::new("檔案")
            } else {
                Row::new("最近使用").heading()
            }
        }
        fn enabled(&self, i: usize) -> bool {
            !i.is_multiple_of(20)
        }
    }
    let mut l = List::new("");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 5.0 * ROW));
    l.update(&Groups);
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    l.paint(&mut p, &Groups);
    let shapes = p.finish();
    let title = shapes.iter().find_map(|s| match s {
        Shape::Text(t) if t.text() == "最近使用" => Some((t.font(), t.color())),
        _ => None,
    });
    assert_eq!(title, Some((Font::Small, LIGHT.text_dim)));
    assert!(!shapes.iter().any(|s| matches!(s, Shape::Fill { color, .. } if *color == LIGHT.disabled)));
    // Back at the first item, its title shows again.
    l.event(&Event::Key(Key::End), &Groups);
    assert!(l.offset() > 0.0);
    l.event(&Event::Key(Key::Home), &Groups);
    assert_eq!((l.selected(), l.offset()), (Some(1), 0.0));
}

#[test]
fn a_double_click_does_not_open_what_moved_into_place() {
    let mut items = ids(5);
    let mut l = list(&items);
    click(&mut l, &items, row(2));
    // The clicked item goes and the next one, now selected, takes its row.
    items.0.remove(2);
    l.update(&items);
    assert_eq!(l.event(&Event::DoubleClick(row(2).0, row(2).1), &items), None);
    assert_eq!(l.event(&up(row(2)), &items), Some(ListAction::Selected(2, items.id(2))));
}

#[test]
fn a_drag_does_not_outlive_emptiness() {
    let (none, some) = (ids(0), ids(100));
    let mut l = list(&some);
    l.event(&Event::Down(10.0 + 300.0 - 6.0, 22.0), &some);
    assert!(l.bar.dragging());
    l.update(&none);
    l.event(&up(row(0)), &none);
    l.update(&some);
    assert_eq!(click(&mut l, &some, row(1)), Some(ListAction::Selected(1, some.id(1))));
}

#[test]
fn enter_opens_only_a_selection_that_was_drawn_or_chosen() {
    let mut items = ids(5);
    let mut l = list(&items);
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    l.paint(&mut p, &items);
    // Unchanged, the first press opens.
    l.update(&items);
    assert_eq!(key(&mut l, &items, Key::Enter), Some(ListAction::Activated(0, 1)));
    items.0.remove(0);
    l.update(&items);
    assert_eq!(key(&mut l, &items, Key::Enter), None);
    assert_eq!(key(&mut l, &items, Key::Enter), None);
    l.paint(&mut p, &items);
    assert_eq!(key(&mut l, &items, Key::Enter), Some(ListAction::Activated(0, 2)));
    // Moving is the person's own choice, drawn or not.
    items.0.remove(0);
    l.update(&items);
    key(&mut l, &items, Key::Down);
    assert_eq!(key(&mut l, &items, Key::Enter), Some(ListAction::Activated(1, 4)));
    // So is a click, on what has been drawn.
    items.0.remove(1);
    l.update(&items);
    l.paint(&mut p, &items);
    click(&mut l, &items, row(0));
    assert_eq!(key(&mut l, &items, Key::Enter), Some(ListAction::Activated(0, 3)));
    // Results that arrive in a list drawn without any.
    for again in [false, true] {
        if again {
            l.reset();
        } else {
            l.update(&ids(0));
        }
        l.paint(&mut p, &ids(0));
        l.update(&items);
        assert_eq!(key(&mut l, &items, Key::Enter), None);
        l.paint(&mut p, &items);
        assert!(key(&mut l, &items, Key::Enter).is_some());
    }
}

/// A title before every twentieth item.
struct Sections;
impl Items for Sections {
    fn count(&self) -> usize {
        60
    }
    fn id(&self, i: usize) -> u64 {
        i as u64
    }
    fn row(&self, i: usize) -> Row {
        let row = Row::new("檔案");
        if self.enabled(i) {
            row
        } else {
            row.heading()
        }
    }
    fn enabled(&self, i: usize) -> bool {
        !i.is_multiple_of(20)
    }
}

fn sections() -> List {
    let mut l = List::new("");
    l.set_rect(Rect::new(10.0, 20.0, 300.0, 10.0 * ROW));
    l.update(&Sections);
    l
}

#[test]
fn a_click_on_the_first_item_does_not_move_it() {
    let h = f64::from(ROW);
    for first in [1, 21] {
        let mut l = sections();
        l.scroll_to(first as f64 * h);
        l.event(&down(row(0)), &Sections);
        l.event(&up(row(0)), &Sections);
        assert_eq!((l.selected(), l.offset()), (Some(first), first as f64 * h));
        let again = l.event(&Event::DoubleClick(row(0).0, row(0).1), &Sections);
        assert_eq!(again, Some(ListAction::Activated(first, first as u64)));
    }
}

#[test]
fn keys_show_the_title_with_the_first_item_of_a_section() {
    let h = f64::from(ROW);
    let mut l = sections();
    l.select(22, &Sections);
    l.scroll_to(21.0 * h);
    l.event(&Event::Key(Key::Up), &Sections);
    assert_eq!((l.selected(), l.offset()), (Some(21), 20.0 * h));
    // Already there: Up at the first item of all.
    l.event(&Event::Key(Key::Home), &Sections);
    l.scroll_to(h);
    l.event(&Event::Key(Key::Up), &Sections);
    assert_eq!((l.selected(), l.offset()), (Some(1), 0.0));
    // With no room for both, the item wins.
    l.set_rect(Rect::new(10.0, 20.0, 300.0, ROW));
    l.select(21, &Sections);
    assert_eq!(l.offset(), 21.0 * h);
}

#[test]
fn a_list_without_height_does_not_scroll() {
    let mut l = List::new("");
    l.update(&Sections);
    l.select(30, &Sections);
    l.event(&Event::Key(Key::Down), &Sections);
    assert_eq!((l.selected(), l.offset()), (Some(31), 0.0));
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 10.0 * ROW));
    assert!(l.visible().contains(&31));
}

fn tall(l: &mut List, h: f32) {
    l.set_rect(Rect::new(10.0, 20.0, 300.0, h));
}

/// Lowered to nothing, or to less than a row, and back.
#[test]
fn a_list_without_room_keeps_its_place() {
    let items = ids(100);
    let h = f64::from(ROW);
    for low in [0.0, 5.0] {
        // Scrolled away from the selection, it stays away.
        let mut l = list(&items);
        l.select(5, &items);
        l.scroll_to(50.0 * h);
        tall(&mut l, low);
        tall(&mut l, low);
        assert_eq!(l.offset(), 50.0 * h, "{low}");
        tall(&mut l, 10.0 * ROW);
        assert_eq!(l.offset(), 50.0 * h, "{low}");
        // A selection that showed does not move the view while there is no room, and
        // shows again after.
        l.select(57, &items);
        tall(&mut l, low);
        assert_eq!(l.offset(), 50.0 * h, "{low}");
        tall(&mut l, 4.0 * ROW);
        assert_eq!((l.selected(), l.visible()), (Some(57), 54..58), "{low}");
    }
}

#[test]
fn what_happens_without_room_counts_when_there_is_room_again() {
    let items = ids(100);
    let h = f64::from(ROW);
    for low in [0.0, 5.0] {
        // The caller chooses another item: it is to show.
        let mut l = list(&items);
        l.scroll_to(50.0 * h);
        tall(&mut l, low);
        l.select(80, &items);
        tall(&mut l, 10.0 * ROW);
        assert!(l.visible().contains(&80), "{low}");
        // So is one clicked, in what little shows.
        if low > 0.0 {
            let mut l = list(&items);
            l.scroll_to(50.0 * h);
            tall(&mut l, low);
            click(&mut l, &items, (30.0, 22.0));
            tall(&mut l, 10.0 * ROW);
            assert!(l.selected() == Some(50) && l.visible().contains(&50));
        }
        // Fewer items: a view that was away from the selection stays away.
        let mut l = list(&items);
        l.select(5, &items);
        l.scroll_to(40.0 * h);
        tall(&mut l, low);
        l.update(&ids(60));
        tall(&mut l, 10.0 * ROW);
        assert_eq!((l.selected(), l.offset()), (Some(5), 40.0 * h), "{low}");
        // Fewer items: a selection that showed still does.
        let mut l = list(&items);
        l.select(57, &items);
        tall(&mut l, low);
        l.update(&ids(30));
        tall(&mut l, 10.0 * ROW);
        assert_eq!((l.selected(), l.visible()), (Some(29), 20..30), "{low}");
        // A position the caller restores is kept.
        let mut l = list(&items);
        tall(&mut l, low);
        l.scroll_to(30.0 * h);
        tall(&mut l, 10.0 * ROW);
        assert_eq!(l.offset(), 30.0 * h, "{low}");
    }
}

#[test]
fn a_cut_off_button_cannot_be_clicked_where_it_does_not_show() {
    let none = ids(0);
    let top = 2.0 * GAP + ROW;
    let mut l = List::new("").with_action("新增");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, top + 10.0));
    l.update(&none);
    assert_eq!(click(&mut l, &none, (150.0, top + 5.0)), Some(ListAction::EmptyAction));
    assert_eq!(click(&mut l, &none, (150.0, top + 15.0)), None);
    l.set_rect(Rect::new(0.0, 0.0, 300.0, top - 5.0));
    assert_eq!(click(&mut l, &none, (150.0, top + 5.0)), None);
}

#[test]
fn the_tint_under_a_resting_pointer_is_that_of_what_is_there() {
    let items = ids(100);
    let mut l = list(&items);
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let at = row(2);
    let under = |l: &List| l.row_at(at.0, at.1).map(|i| items.id(i));
    l.event(&Event::Move(at.0, at.1), &items);
    l.select(50, &items);
    l.paint(&mut p, &items);
    assert_eq!(l.press.hover, under(&l));
    l.set_rect(Rect::new(10.0, 20.0 - ROW, 300.0, 10.0 * ROW));
    l.paint(&mut p, &items);
    assert_eq!(l.press.hover, under(&l));
}

#[test]
fn enter_and_space_reach_only_what_was_drawn() {
    let (none, some) = (ids(0), ids(3));
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let emptied: [fn(&mut List); 2] = [|l| l.update(&ids(0)), |l| (l.reset(), l.update(&ids(0))).1];
    for empty in emptied {
        let mut l = List::new("").with_action("新增");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
        l.focus = Focus::Keyboard;
        l.update(&some);
        l.paint(&mut p, &some);
        empty(&mut l);
        for k in [Key::Enter, Key::Space] {
            assert_eq!(key(&mut l, &none, k), None);
        }
        l.paint(&mut p, &none);
        assert_eq!(key(&mut l, &none, Key::Enter), Some(ListAction::EmptyAction));
        // Another button in its place is as new.
        l.set_empty("", Some("清除搜尋"));
        assert_eq!(key(&mut l, &none, Key::Enter), None);
        l.paint(&mut p, &none);
        assert_eq!(key(&mut l, &none, Key::Space), Some(ListAction::EmptyAction));
    }
    // Nothing could be chosen, and then nothing was there.
    let off = Ids(vec![1000]);
    let mut l = List::new("").with_action("新增");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
    l.focus = Focus::Keyboard;
    l.update(&off);
    l.paint(&mut p, &off);
    l.update(&none);
    assert_eq!(key(&mut l, &none, Key::Enter), None);
    // The caller's own choice has not been seen either.
    let mut l = list(&some);
    l.paint(&mut p, &some);
    l.select(2, &some);
    assert_eq!(key(&mut l, &some, Key::Enter), None);
    l.paint(&mut p, &some);
    assert_eq!(key(&mut l, &some, Key::Enter), Some(ListAction::Activated(2, 3)));
    // Painted without any height, nothing was seen.
    l.select(0, &some);
    tall(&mut l, 0.0);
    l.paint(&mut p, &some);
    assert_eq!(key(&mut l, &some, Key::Enter), None);
}

#[test]
fn a_press_does_not_outlive_its_item_being_disabled() {
    struct Pair(bool);
    impl Items for Pair {
        fn count(&self) -> usize {
            2
        }
        fn id(&self, i: usize) -> u64 {
            i as u64
        }
        fn row(&self, _: usize) -> Row {
            Row::new("檔案")
        }
        fn enabled(&self, i: usize) -> bool {
            i == 0 || self.0
        }
    }
    let mut l = List::new("");
    l.set_rect(Rect::new(10.0, 20.0, 300.0, 10.0 * ROW));
    l.update(&Pair(true));
    l.event(&down(row(1)), &Pair(true));
    l.update(&Pair(false));
    l.update(&Pair(true));
    assert_eq!(l.event(&up(row(1)), &Pair(true)), None);
}

#[test]
fn saying_the_same_again_keeps_a_press_on_the_button() {
    let items = ids(0);
    let mut l = List::new("無").with_action("新增");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
    l.update(&items);
    let at = (150.0, 2.0 * GAP + ROW + 1.0);
    l.event(&down(at), &items);
    l.set_empty("無", Some("新增"));
    assert_eq!(l.event(&up(at), &items), Some(ListAction::EmptyAction));
}

#[test]
fn a_press_reaches_only_what_was_drawn_there() {
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let mut items = ids(100);
    let mut l = list(&items);
    l.paint(&mut p, &items);
    // Other data, then a scroll, put another item under the mouse.
    let changes: [fn(&mut List, &mut Ids); 2] = [
        |l, items| (items.0.remove(0), l.update(items)).1,
        |l, items| {
            l.event(&Event::Wheel(-1.0), items);
        },
    ];
    for change in changes {
        change(&mut l, &mut items);
        let was = l.selected_id();
        assert_eq!(click(&mut l, &items, row(2)), None);
        for _ in 0..2 {
            assert_eq!(l.event(&Event::DoubleClick(row(2).0, row(2).1), &items), None);
            assert_eq!(l.event(&up(row(2)), &items), None);
        }
        assert_eq!(l.selected_id(), was);
        // Nothing was held for after the painting.
        l.event(&down(row(2)), &items);
        l.paint(&mut p, &items);
        assert_eq!(l.event(&up(row(2)), &items), None);
        assert!(matches!(click(&mut l, &items, row(2)), Some(ListAction::Selected(..))));
        l.paint(&mut p, &items);
    }
    // A list that grew shows nothing yet below what was drawn.
    l.set_rect(Rect::new(10.0, 20.0, 300.0, 12.0 * ROW));
    assert_eq!(click(&mut l, &items, row(11)), None);
    l.paint(&mut p, &items);
    assert!(click(&mut l, &items, row(11)).is_some());
}

#[test]
fn the_button_of_an_empty_list_is_pressed_only_once_drawn() {
    let (none, some) = (ids(0), ids(3));
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let mut l = List::new("").with_action("新增");
    l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
    l.update(&some);
    l.paint(&mut p, &some);
    l.update(&none);
    let at = (150.0, 2.0 * GAP + ROW + 1.0);
    assert_eq!(click(&mut l, &none, at), None);
    l.paint(&mut p, &none);
    assert_eq!(click(&mut l, &none, at), Some(ListAction::EmptyAction));
}

/// Marked characters are twice as wide, as bold ones are wider.
struct Bold;
impl Measure for Bold {
    fn measure(&self, text: &str, font: Font, wrap: Option<f32>) -> (f32, f32) {
        Fake.measure(text, font, wrap)
    }
    fn measure_text(&self, text: &Text) -> (f32, f32) {
        let width = |s: &str| Fake.measure(s, text.font(), None).0;
        let marked: f32 = text.marks().iter().map(|m| width(&text.text()[m.clone()])).sum();
        (width(text.text()) + marked, text.font().line())
    }
}

#[test]
fn a_name_with_marks_keeps_its_end() {
    struct Name(String);
    impl Items for Name {
        fn count(&self) -> usize {
            1
        }
        fn id(&self, _: usize) -> u64 {
            1
        }
        fn row(&self, _: usize) -> Row {
            let end = self.0.len();
            Row::new(&self.0).matched(vec![0..12, end - 4..end]).detail("說明").middle()
        }
    }
    // Both a name that only just fits unmarked and one that never does.
    for n in [28, 80] {
        let items = Name(format!("{}.docx", "紀".repeat(n / 2)));
        let mut l = List::new("");
        l.set_rect(Rect::new(0.0, 0.0, 300.0, 200.0));
        let mut p = Painter::new(LIGHT, 1.0, &Bold);
        l.paint(&mut p, &items);
        let drawn: Vec<Text> = p
            .finish()
            .into_iter()
            .filter_map(|s| match s {
                Shape::Text(t) => Some(t),
                _ => None,
            })
            .collect();
        let name = &drawn[0];
        assert!(name.text().ends_with(".docx"), "{}", name.text());
        assert!(Bold.measure_text(name).0 <= name.rect().w, "{}", name.text());
        // What follows starts after it.
        assert!(drawn[1..].iter().all(|t| t.rect().x >= name.rect().x + Bold.measure_text(name).0));
    }
}

#[test]
fn a_release_reaches_only_what_was_drawn_there() {
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let mut items = ids(10);
    let mut l = list(&items);
    l.paint(&mut p, &items);
    l.event(&down(row(2)), &items);
    // The held item moves to a row where the picture has another.
    items.0.swap(2, 5);
    l.update(&items);
    assert_eq!(l.event(&up(row(5)), &items), None);
    assert_eq!(l.event(&up(row(5)), &items), None);
}

#[test]
fn a_list_without_width_has_shown_nothing() {
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    for (n, w) in [(3, 0.0), (100, Scrollbar::WIDTH)] {
        let items = ids(n);
        let mut l = list(&items);
        l.paint(&mut p, &items);
        l.focus = Focus::Keyboard;
        l.select(2, &items);
        l.set_rect(Rect::new(10.0, 20.0, w, 2.0 * ROW));
        l.paint(&mut p, &items);
        assert_eq!(key(&mut l, &items, Key::Enter), None, "{n} rows, {w} wide");
    }
}

#[test]
fn a_press_is_over_once_its_item_has_gone() {
    let all = ids(10);
    // Gone from among as many others, or past the end.
    for gone in [Ids(vec![1, 2, 30, 4, 5, 6, 7, 8, 9, 10]), ids(2)] {
        let mut l = list(&all);
        l.event(&down(row(2)), &all);
        l.update(&gone);
        l.update(&all);
        assert_eq!(l.event(&up(row(2)), &all), None);
    }
}

#[test]
fn a_reset_list_has_shown_nothing() {
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let items = ids(10);
    let mut l = list(&items);
    l.paint(&mut p, &items);
    l.reset();
    l.update(&items);
    assert_eq!(click(&mut l, &items, row(2)), None);
    l.paint(&mut p, &items);
    assert!(click(&mut l, &items, row(2)).is_some());
}

#[test]
fn a_moved_button_is_pressed_only_where_it_was_drawn() {
    let none = ids(0);
    let mut p = Painter::new(LIGHT, 1.0, &Fake);
    let mut l = List::new("").with_action("新增");
    let place = |l: &mut List, x: f32| l.set_rect(Rect::new(x, 0.0, 300.0, 200.0));
    place(&mut l, 0.0);
    l.update(&none);
    l.paint(&mut p, &none);
    let (old, new) = ((150.0, 2.0 * GAP + ROW + 1.0), (650.0, 2.0 * GAP + ROW + 1.0));
    place(&mut l, 500.0);
    assert_eq!(click(&mut l, &none, new), None);
    l.paint(&mut p, &none);
    assert_eq!(click(&mut l, &none, new), Some(ListAction::EmptyAction));
    // Nor does the release count on a button that moved while held.
    l.event(&down(new), &none);
    place(&mut l, 0.0);
    assert_eq!(l.event(&up(old), &none), None);
    // What was drawn of the button is no item with the same place.
    let mut l = List::new("").with_action("新增");
    place(&mut l, 0.0);
    l.update(&none);
    l.paint(&mut p, &none);
    let first = Ids(vec![0, 1, 2]);
    l.update(&first);
    assert_eq!(click(&mut l, &first, (150.0, 0.5 * ROW)), None);
}
