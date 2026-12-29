//! Whole texts with their length in front (section 1): an unsigned 32-bit little-endian number of bytes.
use std::io;

/// What goes in front of a text.
pub(crate) fn length_of(text: &[u8]) -> io::Result<[u8; 4]> {
    u32::try_from(text.len()).map(u32::to_le_bytes).map_err(io::Error::other)
}

/// None when the length says more than `most`. Nothing has been reserved for it then. `read` fills what it is given or
/// fails, and `check` is made after the length has been read and before any of the text is.
pub(crate) fn receive(
    most: usize,
    mut read: impl FnMut(&mut [u8]) -> io::Result<()>,
    check: impl FnOnce() -> io::Result<()>,
) -> io::Result<Option<Vec<u8>>> {
    const PART: usize = 64 * 1024;
    let mut length = [0; 4];
    read(&mut length)?;
    let length = u32::from_le_bytes(length) as usize;
    check()?;
    if length > most {
        return Ok(None);
    }
    // Memory is only reserved as bytes arrive.
    let mut text = Vec::new();
    while text.len() < length {
        let old = text.len();
        text.resize(length.min(old + PART), 0);
        read(&mut text[old..])?;
    }
    Ok(Some(text))
}

#[cfg(test)]
mod tests {
    use std::io::Read;

    use super::{length_of, receive};

    fn from(mut printed: &[u8]) -> Option<Vec<u8>> {
        receive(100_000, |place| printed.read_exact(place), || Ok(())).ok().flatten()
    }

    #[test]
    fn a_text_counts_when_all_that_its_length_says_is_there() {
        // More than one part.
        let text = vec![b'x'; 70_000];
        let mut sent = length_of(&text).unwrap().to_vec();
        sent.extend(&text);
        assert_eq!(from(&sent).as_ref(), Some(&text));
        // What may follow is left alone.
        sent.extend(b"more");
        assert_eq!(from(&sent).as_ref(), Some(&text));
        // Cut off in the text, and in the length.
        assert_eq!(from(&sent[..70_003]), None);
        assert_eq!(from(&sent[..3]), None);
        // A text without its length, and a length that says more than allowed, before any of the text is there.
        assert_eq!(from(br#"{"version":1,"request_id":"r1","code":0}"#), None);
        assert_eq!(from(&100_001_u32.to_le_bytes()), None);
    }
}
