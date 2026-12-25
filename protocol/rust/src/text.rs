//! Strict reading of JSON (section 2). `serde_json` already refuses invalid UTF-8, half surrogates and trailing
//! text; names given twice, fractions, `null` and depth are refused here.
use std::fmt;

use serde::de::{DeserializeSeed, Deserializer, Error, MapAccess, SeqAccess, Visitor};
use serde_json::{Map, Value};

const DEEPEST: usize = 8;
const LARGEST: u64 = (1 << 53) - 1;

/// The object in the text, or None when any rule is broken.
pub fn read(text: &[u8]) -> Option<Map<String, Value>> {
    let mut reader = serde_json::Deserializer::from_slice(text);
    let value = Strict { depth: 0 }.deserialize(&mut reader).ok()?;
    reader.end().ok()?;
    match value {
        Value::Object(fields) => Some(fields),
        _ => None,
    }
}

#[derive(Clone, Copy)]
struct Strict {
    /// How many objects and lists are around this value.
    depth: usize,
}

impl Strict {
    fn inside<E: Error>(self) -> Result<Self, E> {
        if self.depth == DEEPEST {
            Err(E::custom("too deep"))
        } else {
            Ok(Self { depth: self.depth + 1 })
        }
    }
}

impl<'a> DeserializeSeed<'a> for Strict {
    type Value = Value;
    fn deserialize<D: Deserializer<'a>>(self, reader: D) -> Result<Value, D::Error> {
        reader.deserialize_any(self)
    }
}

impl<'a> Visitor<'a> for Strict {
    type Value = Value;

    fn expecting(&self, f: &mut fmt::Formatter) -> fmt::Result {
        f.write_str("a value without null or fractions")
    }

    fn visit_bool<E: Error>(self, value: bool) -> Result<Value, E> {
        Ok(value.into())
    }

    fn visit_u64<E: Error>(self, value: u64) -> Result<Value, E> {
        if value > LARGEST {
            Err(E::custom("too large"))
        } else {
            Ok(value.into())
        }
    }

    fn visit_i64<E: Error>(self, value: i64) -> Result<Value, E> {
        if value.unsigned_abs() > LARGEST {
            Err(E::custom("too large"))
        } else {
            Ok(value.into())
        }
    }

    fn visit_str<E: Error>(self, value: &str) -> Result<Value, E> {
        Ok(value.into())
    }

    fn visit_string<E: Error>(self, value: String) -> Result<Value, E> {
        Ok(value.into())
    }

    fn visit_seq<A: SeqAccess<'a>>(self, mut list: A) -> Result<Value, A::Error> {
        let seed = self.inside()?;
        let mut values = Vec::new();
        while let Some(value) = list.next_element_seed(seed)? {
            values.push(value);
        }
        Ok(values.into())
    }

    fn visit_map<A: MapAccess<'a>>(self, mut object: A) -> Result<Value, A::Error> {
        let seed = self.inside()?;
        let mut fields = Map::new();
        while let Some(name) = object.next_key::<String>()? {
            let value = object.next_value_seed(seed)?;
            if fields.insert(name, value).is_some() {
                return Err(A::Error::custom("given twice"));
            }
        }
        Ok(fields.into())
    }
}
