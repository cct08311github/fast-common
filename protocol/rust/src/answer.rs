//! The answer (section 4).
use serde_json::{Map, Value};

use crate::{text, MOST};

/// What an answer says. A number that is not known is a failure like any other.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Code(pub u32);

impl Code {
    /// Taken over and handed to the window; never "done".
    pub const TAKEN: Self = Self(0);
    pub const MALFORMED: Self = Self(1);
    pub const TOO_LARGE: Self = Self(2);
    pub const VERSION: Self = Self(3);
    pub const ACTION: Self = Self(4);
    pub const PATH: Self = Self(5);
    pub const CANCELLED: Self = Self(6);
    pub const BUSY: Self = Self(7);
    pub const CHECK_FAILED: Self = Self(8);
    /// Passed on to the open program, which gave no answer: it may have been taken over.
    pub const NO_ANSWER: Self = Self(9);
}

#[derive(Clone, Debug, PartialEq)]
pub struct Answer {
    pub code: Code,
    /// Shown as plain text only. One that was read is safe to show, see [`shown`].
    pub message: String,
    pub result: Map<String, Value>,
}

impl From<Code> for Answer {
    fn from(code: Code) -> Self {
        Self { code, message: String::new(), result: Map::new() }
    }
}

impl Answer {
    pub fn with(result: Map<String, Value>) -> Self {
        Self { result, ..Code::TAKEN.into() }
    }

    /// A long message is cut. What the caller would still refuse, such as `null` or too much in `result`, is not sent:
    /// the answer then keeps its code and goes without message and result. The code says whether the request was taken
    /// over, and that stays true.
    pub fn to_text(&self, request_id: &str) -> Vec<u8> {
        let message: String = self.message.chars().take(LONGEST_MESSAGE).collect();
        let text = write(request_id, self.code, &message, &self.result);
        if text.len() <= MOST && text::read(&text).is_some() {
            text
        } else {
            write(request_id, self.code, "", &Map::new())
        }
    }

    /// None when it is not a proper answer to that request.
    pub fn read(text: &[u8], request_id: &str) -> Option<Self> {
        let mut fields = text::read(text)?;
        if fields.get("version")?.as_u64()? != 1 {
            return None;
        }
        let code = Code(u32::try_from(fields.get("code")?.as_u64()?).ok()?);
        let id = fields.get("request_id")?.as_str()?;
        if id != request_id && !(id.is_empty() && code != Code::TAKEN) {
            return None;
        }
        let message = match fields.remove("message") {
            None => String::new(),
            Some(Value::String(message)) => shown(&message),
            Some(_) => return None,
        };
        let result = match fields.remove("result") {
            None => Map::new(),
            Some(Value::Object(result)) => result,
            Some(_) => return None,
        };
        Some(Self { code, message, result })
    }

    /// The answer of a program that was started with the request. None also for NO_ANSWER: the program then says that
    /// the open one, to which it passed the request on, gave none.
    #[cfg(any(windows, test))]
    pub(crate) fn read_from_started(text: &[u8], request_id: &str) -> Option<Self> {
        Self::read(text, request_id).filter(|answer| answer.code != Code::NO_ANSWER)
    }
}

const LONGEST_MESSAGE: usize = 1000;

fn write(request_id: &str, code: Code, message: &str, result: &Map<String, Value>) -> Vec<u8> {
    let mut fields = Map::new();
    fields.insert("version".into(), 1.into());
    fields.insert("request_id".into(), request_id.into());
    fields.insert("code".into(), code.0.into());
    if !message.is_empty() {
        fields.insert("message".into(), message.into());
    }
    if !result.is_empty() {
        fields.insert("result".into(), result.clone().into());
    }
    Value::Object(fields).to_string().into_bytes()
}

/// A text of another program as it may be shown, such as the name of something found: at most 1,000 characters, and a
/// sign in place of each one that would steer the text instead of standing in it.
pub fn shown(text: &str) -> String {
    let steers = |c: char| {
        c.is_control()
            || matches!(c, '\u{61C}' | '\u{200E}' | '\u{200F}' | '\u{2028}'..='\u{202E}' | '\u{2066}'..='\u{206F}')
    };
    text.chars().take(LONGEST_MESSAGE).map(|c| if steers(c) { char::REPLACEMENT_CHARACTER } else { c }).collect()
}

#[cfg(test)]
mod tests {
    use super::{Answer, Code};

    #[test]
    fn code_9_of_a_started_program_is_no_answer() {
        let read = |code: Code| Answer::read_from_started(&Answer::from(code).to_text("q1"), "q1").map(|a| a.code);
        assert_eq!(read(Code::NO_ANSWER), None);
        for code in [Code::TAKEN, Code::BUSY, Code::CHECK_FAILED, Code(10)] {
            assert_eq!(read(code), Some(code));
        }
        assert!(Answer::read(&Answer::from(Code::NO_ANSWER).to_text("q1"), "q1").is_some());
    }
}
