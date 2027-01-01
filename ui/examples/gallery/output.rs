//! Publish a picture only after all its bytes have been written.
use std::fs::{self, File};
use std::io::{self, ErrorKind};
use std::path::Path;

/// Keep the original in place until we can rename the finished neighbour over it.
pub fn replace(path: &Path, write: impl FnOnce(&mut File) -> io::Result<()>) -> io::Result<()> {
    for i in 0..64 {
        let temp = path.with_file_name(format!(".gallery-{}-{i}.tmp", std::process::id()));
        if temp == path {
            continue;
        }
        let mut file = match File::create_new(&temp) {
            Ok(file) => file,
            Err(e) if e.kind() == ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        };
        let result = write(&mut file).and_then(|()| file.sync_all());
        drop(file);
        let result = result.and_then(|()| fs::rename(&temp, path));
        if result.is_err() {
            let _ = fs::remove_file(&temp);
        }
        return result;
    }
    Err(io::Error::new(ErrorKind::AlreadyExists, "no free file for the new picture"))
}
