//! The requests: their fields, and what makes them valid (sections 3 and 5).
use serde::de::{DeserializeOwned, Error as _};
use serde::{Deserialize, Deserializer, Serialize};
use serde_json::{Map, Value};

use crate::{path, text, Code, MOST};

#[derive(Clone, Debug, PartialEq)]
pub struct Request {
    pub id: String,
    pub action: Action,
}

/// Why a request is not taken. The id is empty when it could not be read.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Refusal {
    pub id: String,
    pub code: Code,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "action", rename_all = "snake_case")]
pub enum Action {
    Open(Open),
    Compare(Files),
    Merge(Files),
    Word(Files),
    Batch(Files),
    Find(Find),
    Results(Results),
    Replace(Replace),
    Table(Table),
    Workspace(Workspace),
    Status(Files),
    Moved(Moved),
    Reveal(Reveal),
    Collect(Files),
    Search(Search),
    ShowResults(ShowResults),
    HideResults {},
    OpenItem(OpenItem),
    Capture(Capture),
    QuickNote {},
    Lock {},
    Show {},
}

/// How far from the origin, and how wide or high, a panel may be.
const FARTHEST: u64 = 1_000_000;

/// The names of all actions, as they stand in the text.
pub const ACTIONS: [&str; 22] = [
    "open",
    "compare",
    "merge",
    "word",
    "batch",
    "find",
    "results",
    "replace",
    "table",
    "workspace",
    "status",
    "moved",
    "reveal",
    "collect",
    "search",
    "show_results",
    "hide_results",
    "open_item",
    "capture",
    "quick_note",
    "lock",
    "show",
];

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct FileRef {
    pub path: String,
    /// The serial number of the volume, 16 hexadecimal digits.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub volume: Option<String>,
    /// 32 hexadecimal digits.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub file_id: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Files {
    #[serde(deserialize_with = "objects")]
    pub files: Vec<FileRef>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Open {
    #[serde(deserialize_with = "objects")]
    pub files: Vec<Place>,
    /// Keeps the files out of recent files, history and the next restore.
    #[serde(default)]
    pub temporary: bool,
}

/// A file and where in it.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Place {
    #[serde(flatten)]
    pub file: FileRef,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub line: Option<u64>,
    /// Counted in Unicode code points.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub column: Option<u64>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub page: Option<u64>,
}

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Find {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub text: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub folder: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Results {
    pub text: String,
    #[serde(deserialize_with = "objects")]
    pub hits: Vec<Hit>,
    pub total: u64,
    pub truncated: bool,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Hit {
    pub path: String,
    pub line: u64,
    pub column: u64,
    pub text: String,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Replace {
    #[serde(deserialize_with = "objects")]
    pub files: Vec<FileRef>,
    pub search: String,
    pub replacement: String,
    #[serde(default)]
    pub regex: bool,
    #[serde(default)]
    pub match_case: bool,
    #[serde(default)]
    pub whole_word: bool,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Table {
    pub path: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub sheet: Option<String>,
    #[serde(default, deserialize_with = "maybe_objects", skip_serializing_if = "Option::is_none")]
    pub filters: Option<Vec<Filter>>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Filter {
    pub column: u64,
    pub is: Comparison,
    pub value: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Comparison {
    Equal,
    Different,
    Contains,
    Starts,
    Greater,
    Less,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Workspace {
    pub name: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub folders: Option<Vec<String>>,
    #[serde(default, deserialize_with = "maybe_objects", skip_serializing_if = "Option::is_none")]
    pub files: Option<Vec<FileRef>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub host_group: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Moved {
    #[serde(deserialize_with = "object")]
    pub from: FileRef,
    #[serde(deserialize_with = "object")]
    pub to: FileRef,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Reveal {
    pub path: String,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Search {
    pub text: String,
    pub limit: u64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct ShowResults {
    pub text: String,
    pub x: i64,
    pub y: i64,
    pub width: u64,
    pub height: u64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct OpenItem {
    pub id: String,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Capture {
    #[serde(deserialize_with = "object")]
    pub source: Source,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub text: Option<String>,
    #[serde(default, deserialize_with = "maybe_object", skip_serializing_if = "Option::is_none")]
    pub image: Option<Image>,
    #[serde(default, deserialize_with = "maybe_objects", skip_serializing_if = "Option::is_none")]
    pub files: Option<Vec<FileRef>>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Source {
    pub program: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub title: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub path: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Image {
    pub width: u64,
    pub height: u64,
    /// Base64 of three bytes for each pixel: blue, green, red.
    pub pixels: String,
}

/// A structure as serde derives it would also be read from a list of its values, which section 5 does not allow.
fn object<'de, D: Deserializer<'de>, T: DeserializeOwned>(reader: D) -> Result<T, D::Error> {
    T::deserialize(Value::Object(Map::deserialize(reader)?)).map_err(D::Error::custom)
}

fn objects<'de, D: Deserializer<'de>, T: DeserializeOwned>(reader: D) -> Result<Vec<T>, D::Error> {
    let list = Vec::<Map<String, Value>>::deserialize(reader)?;
    list.into_iter()
        .map(|fields| T::deserialize(Value::Object(fields)))
        .collect::<Result<_, _>>()
        .map_err(D::Error::custom)
}

fn maybe_object<'de, D: Deserializer<'de>, T: DeserializeOwned>(reader: D) -> Result<Option<T>, D::Error> {
    object(reader).map(Some)
}

fn maybe_objects<'de, D: Deserializer<'de>, T: DeserializeOwned>(reader: D) -> Result<Option<Vec<T>>, D::Error> {
    objects(reader).map(Some)
}

impl Request {
    /// `offered` says for each name of an action whether the receiver takes it now.
    pub fn read(text: &[u8], offered: impl Fn(&str) -> bool) -> Result<Self, Refusal> {
        let refuse = |id: &str, code| Refusal { id: id.to_owned(), code };
        if text.len() > crate::MOST_WITH_CAPTURE || (text.len() > MOST && !offered("capture")) {
            return Err(refuse("", Code::TOO_LARGE));
        }
        let fields = text::read(text).ok_or_else(|| refuse("", Code::MALFORMED))?;
        let id = match fields.get("request_id").and_then(Value::as_str) {
            Some(id) if is_id(id, 64) => id.to_owned(),
            _ => return Err(refuse("", Code::MALFORMED)),
        };
        match fields.get("version") {
            Some(Value::Number(version)) if version.as_u64() == Some(1) => {}
            Some(Value::Number(_)) => return Err(refuse(&id, Code::VERSION)),
            _ => return Err(refuse(&id, Code::MALFORMED)),
        }
        let Some(name) = fields.get("action").and_then(Value::as_str) else {
            return Err(refuse(&id, Code::MALFORMED));
        };
        if !ACTIONS.contains(&name) || !offered(name) {
            return Err(refuse(&id, Code::ACTION));
        }
        if text.len() > MOST && name != "capture" {
            return Err(refuse(&id, Code::TOO_LARGE));
        }
        match serde_json::from_value::<Action>(Value::Object(fields)) {
            Ok(action) if !action.is_well_formed() => Err(refuse(&id, Code::MALFORMED)),
            Ok(action) if !action.paths().iter().all(|p| path::is_accepted(p)) => Err(refuse(&id, Code::PATH)),
            Ok(action) => Ok(Self { id, action }),
            Err(_) => Err(refuse(&id, Code::MALFORMED)),
        }
    }

    /// The text to send, or the code the receiver would answer with. So nothing is sent that would be refused.
    pub fn to_text(&self) -> Result<Vec<u8>, Code> {
        #[derive(Serialize)]
        struct Envelope<'a> {
            version: u32,
            request_id: &'a str,
            #[serde(flatten)]
            action: &'a Action,
        }
        let envelope = Envelope { version: 1, request_id: &self.id, action: &self.action };
        let text = serde_json::to_vec(&envelope).map_err(|_| Code::MALFORMED)?;
        match Self::read(&text, |_| true) {
            Ok(_) => Ok(text),
            Err(refusal) => Err(refusal.code),
        }
    }
}

impl Action {
    /// What the types do not say already.
    fn is_well_formed(&self) -> bool {
        match self {
            Self::Open(a) => is_list(&a.files) && a.files.iter().all(Place::is_well_formed),
            Self::Compare(a) => a.files.len() == 2 && are_files(&a.files),
            Self::Merge(a) | Self::Word(a) | Self::Batch(a) | Self::Status(a) | Self::Collect(a) => are_files(&a.files),
            Self::Find(a) => a.text.as_deref().is_none_or(is_term),
            Self::Results(a) => {
                is_term(&a.text)
                    && is_list(&a.hits)
                    && a.hits.iter().all(|h| h.line > 0 && h.column > 0 && is_short(&h.text))
                    && a.total >= a.hits.len() as u64
            }
            Self::Replace(a) => are_files(&a.files) && is_term(&a.search) && is_short(&a.replacement),
            Self::Table(a) => {
                a.sheet.as_deref().is_none_or(is_term)
                    && a.filters
                        .as_ref()
                        .is_none_or(|f| is_list(f) && f.iter().all(|f| f.column > 0 && is_short(&f.value)))
            }
            Self::Workspace(a) => {
                is_term(&a.name)
                    && a.folders.as_ref().is_none_or(|f| is_list(f))
                    && a.files.as_ref().is_none_or(|f| are_files(f))
                    && a.host_group.as_deref().is_none_or(|g| is_id(g, 128))
            }
            Self::Moved(a) => a.from.is_well_formed() && a.to.is_well_formed(),
            Self::Reveal(_) | Self::HideResults {} | Self::QuickNote {} | Self::Lock {} | Self::Show {} => true,
            Self::Search(a) => is_term(&a.text) && (1..=20).contains(&a.limit),
            Self::ShowResults(a) => {
                is_term(&a.text)
                    && [a.x, a.y].iter().all(|n| n.unsigned_abs() <= FARTHEST)
                    && [a.width, a.height].iter().all(|n| (1..=FARTHEST).contains(n))
            }
            Self::OpenItem(a) => is_id(&a.id, 128),
            Self::Capture(a) => {
                (a.text.is_some() || a.image.is_some() || a.files.is_some())
                    && a.text.as_deref().is_none_or(|t| !t.is_empty() && t.chars().count() <= 1_000_000)
                    && a.image.as_ref().is_none_or(Image::is_well_formed)
                    && a.files.as_ref().is_none_or(|f| are_files(f))
                    && is_term(&a.source.program)
                    && a.source.title.as_deref().is_none_or(is_short)
            }
        }
    }

    fn paths(&self) -> Vec<&str> {
        fn of(files: &[FileRef]) -> Vec<&str> {
            files.iter().map(|f| f.path.as_str()).collect()
        }
        match self {
            Self::Open(a) => a.files.iter().map(|p| p.file.path.as_str()).collect(),
            Self::Compare(a) | Self::Merge(a) | Self::Word(a) | Self::Batch(a) | Self::Status(a) | Self::Collect(a) => {
                of(&a.files)
            }
            Self::Replace(a) => of(&a.files),
            Self::Find(a) => a.folder.as_deref().into_iter().collect(),
            Self::Results(a) => a.hits.iter().map(|h| h.path.as_str()).collect(),
            Self::Table(a) => vec![&a.path],
            Self::Workspace(a) => {
                let folders = a.folders.iter().flatten().map(String::as_str);
                folders.chain(a.files.iter().flatten().map(|f| f.path.as_str())).collect()
            }
            Self::Moved(a) => vec![&a.from.path, &a.to.path],
            Self::Reveal(a) => vec![&a.path],
            Self::Capture(a) => {
                a.source.path.as_deref().into_iter().chain(a.files.iter().flatten().map(|f| f.path.as_str())).collect()
            }
            Self::Search(_)
            | Self::ShowResults(_)
            | Self::OpenItem(_)
            | Self::HideResults {}
            | Self::QuickNote {}
            | Self::Lock {}
            | Self::Show {} => Vec::new(),
        }
    }
}

impl FileRef {
    pub fn new(path: impl Into<String>) -> Self {
        Self { path: path.into(), ..Self::default() }
    }

    /// The volume and the id, when both are known. Only then may they be compared.
    pub fn identity(&self) -> Option<(&str, &str)> {
        let known = |text: &str| !text.bytes().all(|b| b == b'0') && !text.bytes().all(|b| b == b'f');
        match (self.volume.as_deref(), self.file_id.as_deref()) {
            (Some(volume), Some(id)) if known(volume) && known(id) => Some((volume, id)),
            _ => None,
        }
    }

    fn is_well_formed(&self) -> bool {
        let is_hex = |text: &str, length: usize| {
            text.len() == length && text.bytes().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f'))
        };
        self.volume.as_deref().is_none_or(|v| is_hex(v, 16)) && self.file_id.as_deref().is_none_or(|i| is_hex(i, 32))
    }
}

impl Place {
    fn is_well_formed(&self) -> bool {
        self.file.is_well_formed() && [self.line, self.column, self.page].iter().all(|n| *n != Some(0))
    }
}

impl Image {
    /// The pixels, three bytes each. None when their number does not fit the size.
    pub fn bytes(&self) -> Option<Vec<u8>> {
        // Four letters for each pixel. Looked at first, so that nothing is reserved for what cannot fit.
        if self.pixels.len() as u64 != (self.length()? / 3).checked_mul(4)? {
            return None;
        }
        base64(&self.pixels)
    }

    fn length(&self) -> Option<u64> {
        self.width.checked_mul(self.height)?.checked_mul(3).filter(|length| *length > 0)
    }

    fn is_well_formed(&self) -> bool {
        self.bytes().is_some()
    }
}

/// Base64 of whole groups of three bytes, so there is never any padding.
fn base64(text: &str) -> Option<Vec<u8>> {
    let digit = |b: u8| match b {
        b'A'..=b'Z' => Some(b - b'A'),
        b'a'..=b'z' => Some(b - b'a' + 26),
        b'0'..=b'9' => Some(b - b'0' + 52),
        b'+' => Some(62),
        b'/' => Some(63),
        _ => None,
    };
    let (groups, []) = text.as_bytes().as_chunks::<4>() else { return None };
    let mut bytes = Vec::with_capacity(groups.len() * 3);
    for group in groups {
        let mut bits = 0;
        for b in group {
            bits = bits << 6 | u32::from(digit(*b)?);
        }
        bytes.extend_from_slice(&bits.to_be_bytes()[1..]);
    }
    Some(bytes)
}

fn is_id(id: &str, longest: usize) -> bool {
    (1..=longest).contains(&id.len()) && id.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-')
}

fn is_short(text: &str) -> bool {
    text.chars().take(1_001).count() <= 1_000
}

/// Something to look for, or a name: short and not empty.
fn is_term(text: &str) -> bool {
    !text.is_empty() && is_short(text)
}

fn is_list<T>(list: &[T]) -> bool {
    (1..=10_000).contains(&list.len())
}

fn are_files(files: &[FileRef]) -> bool {
    is_list(files) && files.iter().all(FileRef::is_well_formed)
}
