//! The samples that every implementation must pass.
use fast_protocol::{is_path_accepted, Action, Answer, Code, Find, Replace, Request, Reveal};
use serde_json::Value;

fn cases(file: &str) -> Vec<Value> {
    let path = format!("{}/../cases/{file}.json", env!("CARGO_MANIFEST_DIR"));
    let all: Value = serde_json::from_slice(&std::fs::read(path).unwrap()).unwrap();
    let cases = all["cases"].as_array().unwrap().clone();
    // A file that has lost its samples must not pass for one that is kept to.
    assert!(!cases.is_empty(), "{file}");
    cases
}

/// Fields of the samples that no action has; they are ignored.
const UNKNOWN: [&str; 3] = ["x", "Action", "reason"];

/// What was read has the values of the text: each field that is written again is the one of the text, or false, which is
/// what a field that was left out means. And each field of the text that is known is written again.
fn assert_from(again: &Value, original: &Value, name: &Value) {
    match (again, original) {
        (Value::Object(again), Value::Object(original)) => {
            for field in original.keys() {
                assert!(again.contains_key(field) || UNKNOWN.contains(&field.as_str()), "{name}: {field} is lost");
            }
            for (field, value) in again {
                match original.get(field) {
                    Some(original) => assert_from(value, original, name),
                    None => assert_eq!(value, &Value::Bool(false), "{name}: {field}"),
                }
            }
        }
        (Value::Array(again), Value::Array(original)) => {
            assert_eq!(again.len(), original.len(), "{name}");
            again.iter().zip(original).for_each(|(a, o)| assert_from(a, o, name));
        }
        _ => assert_eq!(again, original, "{name}"),
    }
}

fn text(case: &Value) -> Vec<u8> {
    if let Some(text) = case["text"].as_str() {
        return text.into();
    }
    if let Some(hex) = case["hex"].as_str() {
        return (0..hex.len()).step_by(2).map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap()).collect();
    }
    let part = |name: &str| case["repeat"][name].as_str().unwrap();
    let count = case["repeat"]["count"].as_u64().unwrap() as usize;
    [part("before"), &part("part").repeat(count), part("after")].concat().into()
}

#[test]
fn requests() {
    let mut wrong = Vec::new();
    for case in cases("requests") {
        let text = text(&case);
        let code = match Request::read(&text, |_| true) {
            Ok(request) => {
                // What was read can be sent again and means the same.
                let again = request.to_text().unwrap_or_else(|c| panic!("{}: {c:?}", case["name"]));
                assert_eq!(Request::read(&again, |_| true).unwrap(), request);
                let json = |text: &[u8]| serde_json::from_slice::<Value>(text).unwrap();
                assert_from(&json(&again), &json(&text), &case["name"]);
                Code::TAKEN
            }
            Err(refusal) => refusal.code,
        };
        if case["code"].as_u64() != Some(code.0.into()) {
            wrong.push(format!("{}: {code:?}", case["name"]));
        }
    }
    assert!(wrong.is_empty(), "{wrong:#?}");
}

#[test]
fn answers() {
    for case in cases("answers") {
        let text = text(&case);
        let answer = Answer::read(&text, "q1");
        assert_eq!(answer.is_some(), case["valid"].as_bool().unwrap(), "{}", case["name"]);
        if let Some(answer) = answer {
            let original: Value = serde_json::from_slice(&text).unwrap();
            let message = case["shown"].as_str().or(original["message"].as_str()).unwrap_or_default();
            assert_eq!(answer.message, message, "{}", case["name"]);
            assert_eq!(original["code"].as_u64(), Some(answer.code.0.into()), "{}", case["name"]);
            let result = original["result"].as_object().cloned().unwrap_or_default();
            assert_eq!(answer.result, result, "{}", case["name"]);
            assert_eq!(Answer::read(&answer.to_text("q1"), "q1"), Some(answer));
        }
    }
}

#[test]
fn long_messages_are_cut() {
    let answer = Answer { message: "😀".repeat(1001), ..Code::BUSY.into() };
    assert_eq!(Answer::read(&answer.to_text("q1"), "q1").unwrap().message, "😀".repeat(1000));
}

#[test]
fn paths() {
    for case in cases("paths") {
        let path = match (case["path"].as_str(), case["units"].as_array()) {
            (Some(path), _) => Some(path.to_owned()),
            (None, Some(units)) => {
                let units = units.iter().map(|u| u.as_u64().unwrap() as u16);
                String::from_utf16(&units.collect::<Vec<_>>()).ok()
            }
            (None, None) => Some(String::from_utf8(text(&case)).unwrap()),
        };
        assert_eq!(path.is_some_and(|p| is_path_accepted(&p)), case["accepted"].as_bool().unwrap(), "{case}");
    }
}

#[test]
fn what_is_not_offered_is_refused() {
    let search = br#"{"version":1,"request_id":"q1","action":"search","text":"a","limit":1}"#;
    assert_eq!(Request::read(search, |name| name != "search").unwrap_err().code, Code::ACTION);
    // Without capture, more than 1 MiB is refused before it is read.
    assert_eq!(
        Request::read(&vec![b' '; 1024 * 1024 + 1], |name| name != "capture").unwrap_err().code,
        Code::TOO_LARGE
    );
}

#[test]
fn unknown_identity_is_never_compared() {
    let file = |volume: &str, id: &str| fast_protocol::FileRef {
        path: r"C:\a".into(),
        volume: Some(volume.into()),
        file_id: Some(id.into()),
    };
    assert!(file(&"1".repeat(16), &"2".repeat(32)).identity().is_some());
    assert!(file(&"0".repeat(16), &"2".repeat(32)).identity().is_none());
    assert!(file(&"1".repeat(16), &"f".repeat(32)).identity().is_none());
}

#[test]
fn what_the_caller_would_refuse_is_not_sent() {
    let with = |code: Code, value: Value| Answer {
        code,
        message: "no".into(),
        result: [("a".to_owned(), value)].into_iter().collect(),
    };
    let deep = (0..8).fold(serde_json::json!(1), |inner, _| serde_json::json!([inner]));
    for (name, value) in [
        ("null", Value::Null),
        ("a fraction", 1.5.into()),
        ("a number too large", (1u64 << 53).into()),
        ("too deep", deep),
        ("too long", "a".repeat(1024 * 1024).into()),
    ] {
        // The code stays, as it says whether the request was taken over.
        for code in [Code::TAKEN, Code::CHECK_FAILED] {
            let text = with(code, value.clone()).to_text("q1");
            assert_eq!(Answer::read(&text, "q1"), Some(code.into()), "{name}");
        }
    }
    // A long message is cut before it is sent, and never inside a character.
    let text = Answer { message: "😀".repeat(300_000), ..Code::BUSY.into() }.to_text("q1");
    let sent: Value = serde_json::from_slice(&text).unwrap();
    assert_eq!(sent["message"], "😀".repeat(1000));
}

/// As the implementation in C# does it: too much is told before a wrong field or path, as in what is read.
#[test]
fn too_much_is_told_before_what_else_is_wrong() {
    let much = "a".repeat(1 << 20);
    for action in [
        Action::Reveal(Reveal { path: format!(r"C:\a{much}.") }),
        Action::Find(Find { text: Some(much.clone()), folder: None }),
        Action::Replace(Replace {
            files: Vec::new(),
            search: much.clone(),
            replacement: String::new(),
            regex: false,
            match_case: false,
            whole_word: false,
        }),
    ] {
        assert_eq!(Request { id: "q1".into(), action }.to_text(), Err(Code::TOO_LARGE));
    }
}
