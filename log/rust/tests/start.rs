//! In a program of its own, because the log is one for the whole program.
use std::path::Path;
use std::sync::Barrier;

#[test]
fn only_the_first_start_opens_anything() {
    let place = Path::new(env!("CARGO_TARGET_TMPDIR")).join(format!("fast-log-start-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&place);
    // One that fails does not count.
    assert!(!fast_log::start(Path::new("relative"), "1"));
    let folders: Vec<_> = (0..8).map(|nth| place.join(nth.to_string())).collect();
    let together = Barrier::new(folders.len());
    let started: Vec<bool> = std::thread::scope(|scope| {
        let threads: Vec<_> = folders
            .iter()
            .map(|folder| {
                let together = &together;
                scope.spawn(move || {
                    together.wait();
                    fast_log::start(folder, "1")
                })
            })
            .collect();
        threads.into_iter().map(|thread| thread.join().unwrap()).collect()
    });
    assert_eq!(started.iter().filter(|started| **started).count(), 1, "{started:?}");
    for (folder, started) in folders.iter().zip(&started) {
        assert_eq!(folder.exists(), *started, "{}", folder.display());
    }
    assert!(!fast_log::start(&place.join("later"), "1"));
    assert!(!place.join("later").exists());
}
