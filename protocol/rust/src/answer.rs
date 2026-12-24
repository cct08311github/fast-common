//! The answer (section 4).
use serde_json::{Map, Value};

use crate::text;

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
}

#[derive(Clone, Debug, PartialEq)]
pub struct Answer {
    pub code: Code,
    /// Shown as plain text only.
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

    pub fn to_text(&self, request_id: &str) -> Vec<u8> {
        let mut fields = Map::new();
        fields.insert("version".into(), 1.into());
        fields.insert("request_id".into(), request_id.into());
        fields.insert("code".into(), self.code.0.into());
        if !self.message.is_empty() {
            fields.insert("message".into(), self.message.as_str().into());
        }
        if !self.result.is_empty() {
            fields.insert("result".into(), self.result.clone().into());
        }
        Value::Object(fields).to_string().into_bytes()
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
            Some(Value::String(message)) => message,
            Some(_) => return None,
        };
        let result = match fields.remove("result") {
            None => Map::new(),
            Some(Value::Object(result)) => result,
            Some(_) => return None,
        };
        Some(Self { code, message, result })
    }
}
