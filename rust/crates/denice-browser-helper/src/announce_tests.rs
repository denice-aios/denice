// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `announce` (kept in their own file so coverage counts only product code, as on the .NET side).

use std::io::Read;
use std::net::TcpListener;

use super::*;

fn args(items: &[&str]) -> Vec<OsString> {
    items.iter().map(OsString::from).collect()
}

#[test]
fn the_graphics_process_with_the_switch_is_asked_to_announce() {
    let asked = requested(&args(&["helper", "--type=gpu-process", "--denice-announce=4321:abc123"]))
        .unwrap_or_else(|e| unreachable!("{e}"));
    assert_eq!(asked, Some(Announcement { port: 4321, secret: "abc123".to_owned() }));
}

#[test]
fn no_other_process_announces_and_none_without_the_switch() {
    let renderer = requested(&args(&["helper", "--type=renderer", "--denice-announce=4321:abc123"]));
    let without = requested(&args(&["helper", "--type=gpu-process"]));
    assert!(matches!(renderer, Ok(None)), "{renderer:?}");
    assert!(matches!(without, Ok(None)), "{without:?}");
}

#[test]
fn a_malformed_switch_is_refused_with_its_value() {
    for value in ["4321", "0:abc", "port:abc", "4321:", "4321:a b", "70000:abc"] {
        let switch = format!("{SWITCH}{value}");
        let asked = requested(&args(&["helper", "--type=gpu-process", &switch]));
        let error = asked.err().unwrap_or_else(|| unreachable!("{value} is not <port>:<secret>"));
        assert!(error.to_string().contains(value), "{error}");
    }
}

#[test]
fn the_announcement_is_one_line_with_the_secret_and_the_process_id() {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).unwrap_or_else(|e| unreachable!("{e}"));
    let port = listener.local_addr().unwrap_or_else(|e| unreachable!("{e}")).port();
    send(&Announcement { port, secret: "abc123".to_owned() }, 777).unwrap_or_else(|e| unreachable!("{e}"));
    let (mut connection, _) = listener.accept().unwrap_or_else(|e| unreachable!("{e}"));
    let mut line = String::new();
    let _ = connection.read_to_string(&mut line).unwrap_or_else(|e| unreachable!("{e}"));
    assert_eq!(line, "abc123 777\n");
}

#[test]
fn denice_not_listening_is_reported() {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).unwrap_or_else(|e| unreachable!("{e}"));
    let port = listener.local_addr().unwrap_or_else(|e| unreachable!("{e}")).port();
    drop(listener);
    let error = send(&Announcement { port, secret: "abc123".to_owned() }, 777)
        .err()
        .unwrap_or_else(|| unreachable!("nothing listens on {port}"));
    assert!(error.to_string().contains("cannot announce"), "{error}");
}
