//! Which paths mean the same file for both programs (section 6).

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
