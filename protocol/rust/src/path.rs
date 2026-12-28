//! Which paths mean the same file for both programs (section 6), and whether two files are one (section 7).

const LONGEST: usize = 32_000;
const LONGEST_PART: usize = 255;

pub fn is_accepted(path: &str) -> bool {
    if path.encode_utf16().count() > LONGEST {
        return false;
    }
    if let Some(rest) = path.strip_prefix(r"\\") {
        let mut parts = rest.split('\\');
        let (Some(server), Some(share)) = (parts.next(), parts.next()) else { return false };
        return is_part(server)
            && !server.contains('@')
            && is_part(share)
            && !["pipe", "mailslot", "ipc$"].contains(&share.to_ascii_lowercase().as_str())
            && parts.all(is_part);
    }
    let bytes = path.as_bytes();
    if !(bytes.first().is_some_and(u8::is_ascii_alphabetic) && path[1..].starts_with(r":\")) {
        return false;
    }
    let rest = &path[3..];
    rest.is_empty() || rest.split('\\').all(is_part)
}

fn is_part(part: &str) -> bool {
    !part.is_empty()
        && part.encode_utf16().count() <= LONGEST_PART
        && !part.ends_with(['.', ' '])
        && !part.contains(|c: char| c < ' ' || r#"<>:"/|?*"#.contains(c))
        && !is_device(part)
}

fn is_device(part: &str) -> bool {
    let name = part.split('.').next().unwrap_or(part).trim_end_matches(' ').to_ascii_uppercase();
    if ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"].contains(&name.as_str()) {
        return true;
    }
    let Some(number) = name.strip_prefix("COM").or_else(|| name.strip_prefix("LPT")) else { return false };
    let mut signs = number.chars();
    matches!((signs.next(), signs.next()), (Some('0'..='9' | '¹' | '²' | '³'), None))
}

/// What Windows says of a file when asked through an open handle of it.
#[cfg(any(windows, test))]
#[derive(Clone, Debug, Default)]
pub(crate) struct Seen {
    /// The serial number of the volume and the id of the file.
    pub identity: Option<(u64, [u8; 16])>,
    /// The normalized path with a drive letter, in UTF-16.
    pub final_path: Option<Vec<u16>>,
}

/// Two known identities decide alone. All zeros and all `f` mean "not known" (section 5); some file systems give none.
/// Then both final paths must be told and be equal, where only the case of A to Z does not count. This avoids mistakes
/// and is no protection.
#[cfg(any(windows, test))]
pub(crate) fn is_same_file(a: &Seen, b: &Seen) -> bool {
    let known = |seen: &Seen| {
        seen.identity.filter(|&(volume, id)| volume != 0 && volume != u64::MAX && id != [0; 16] && id != [u8::MAX; 16])
    };
    if let (Some(a), Some(b)) = (known(a), known(b)) {
        return a == b;
    }
    let lower = |unit: &u16| match u8::try_from(*unit) {
        Ok(byte) => u16::from(byte.to_ascii_lowercase()),
        Err(_) => *unit,
    };
    matches!((&a.final_path, &b.final_path), (Some(a), Some(b)) if a.iter().map(lower).eq(b.iter().map(lower)))
}

#[cfg(test)]
mod tests {
    use super::{is_same_file, Seen};

    #[test]
    fn known_identities_decide_and_else_the_final_paths() {
        let seen = |identity: Option<(u64, u8)>, path: Option<&str>| Seen {
            identity: identity.map(|(volume, id)| (volume, [id; 16])),
            final_path: path.map(|p| p.encode_utf16().collect()),
        };
        let one = Some((1, 2));
        assert!(is_same_file(&seen(one, Some(r"C:\a")), &seen(one, Some(r"D:\b"))));
        assert!(is_same_file(&seen(one, None), &seen(one, None)));
        for other in [Some((3, 2)), Some((1, 3))] {
            assert!(!is_same_file(&seen(one, Some(r"C:\a")), &seen(other, Some(r"C:\a"))));
        }
        for unknown in [None, Some((0, 2)), Some((u64::MAX, 2)), Some((1, 0)), Some((1, u8::MAX))] {
            let at = |path| seen(unknown, path);
            assert!(
                is_same_file(&at(Some(r"\\?\E:\Tools\報告.exe")), &at(Some(r"\\?\e:\TOOLS\報告.EXE"))),
                "{unknown:?}"
            );
            assert!(is_same_file(&seen(one, Some(r"C:\a")), &at(Some(r"C:\a"))), "{unknown:?}");
            assert!(is_same_file(&at(Some(r"C:\a")), &seen(one, Some(r"C:\a"))), "{unknown:?}");
            assert!(!is_same_file(&at(Some(r"C:\a")), &at(Some(r"C:\b"))), "{unknown:?}");
            assert!(!is_same_file(&at(Some(r"C:\é")), &at(Some(r"C:\É"))), "{unknown:?}");
            assert!(!is_same_file(&at(Some(r"C:\a")), &at(None)), "{unknown:?}");
            assert!(!is_same_file(&at(None), &at(None)), "{unknown:?}");
        }
    }
}
