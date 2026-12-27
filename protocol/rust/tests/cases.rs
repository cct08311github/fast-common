//! The samples that every implementation must pass.
use fast_protocol::{is_path_accepted, Answer, Code, Request};
use serde_json::Value;

fn cases(file: &str) -> Vec<Value> {
    let path = format!("{}/../cases/{file}.json", env!("CARGO_MANIFEST_DIR"));
    let all: Value = serde_json::from_slice(&std::fs::read(path).unwrap()).unwrap();
    all["cases"].as_array().unwrap().clone()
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
        let answer = Answer::read(&text(&case), "q1");
        assert_eq!(answer.is_some(), case["valid"].as_bool().unwrap(), "{}", case["name"]);
        if let Some(answer) = answer {
            if let Some(shown) = case["shown"].as_str() {
                assert_eq!(answer.message, shown);
            }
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
        let path = match case["path"].as_str() {
            Some(path) => Some(path.to_owned()),
            None => {
                let units = case["units"].as_array().unwrap().iter().map(|u| u.as_u64().unwrap() as u16);
                String::from_utf16(&units.collect::<Vec<_>>()).ok()
            }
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
    let with = |value: serde_json::Value| Answer::with([("a".to_owned(), value)].into_iter().collect());
    let deep = (0..8).fold(serde_json::json!(1), |inner, _| serde_json::json!([inner]));
    for (name, value) in [
        ("null", Value::Null),
        ("a fraction", 1.5.into()),
        ("a number too large", (1u64 << 53).into()),
        ("too deep", deep),
        ("too long", "a".repeat(1024 * 1024).into()),
    ] {
        let text = with(value).to_text("q1");
        assert_eq!(Answer::read(&text, "q1"), Some(Code::BUSY.into()), "{name}");
    }
    // A long message is cut before it is sent, and never inside a character.
    let text = Answer { message: "😀".repeat(300_000), ..Code::BUSY.into() }.to_text("q1");
    let sent: Value = serde_json::from_slice(&text).unwrap();
    assert_eq!(sent["message"], "😀".repeat(1000));
}
