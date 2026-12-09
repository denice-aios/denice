// Copyright (c) Denice.ai. All rights reserved.

//! Announces Chromium's graphics process to Denice. When Chromium's graphics run as their own process (Denice's setting
//! `webengine.gpuProcess: own-process`), Denice gives each graphics process it starts the switch
//! `--denice-announce=<port>:<secret>`. The helper, running as that process (`--type=gpu-process`), connects to Denice on
//! that loopback port and sends one line, `<secret> <pid>`, before CEF's process runs; Denice then waits on that process
//! with the OS's exit signal. A failed announcement leaves the graphics running and is reported on standard error.

use std::ffi::OsString;
use std::fmt;
use std::io::Write;
use std::net::{Ipv4Addr, TcpStream};

/// The switch Denice gives each graphics process, up to its value.
pub const SWITCH: &str = "--denice-announce=";

/// The switch CEF starts its graphics process with.
const GPU_PROCESS: &str = "--type=gpu-process";

/// Where Denice listens for the announcement, as the switch gives it.
#[derive(Debug, PartialEq, Eq)]
pub struct Announcement {
    port: u16,
    secret: String,
}

/// Why an announcement could not be made.
#[derive(Debug)]
pub enum AnnounceError {
    /// The switch's value is not `<port>:<secret>`.
    Malformed(String),
    /// Denice could not be reached, or the line could not be sent.
    Send(std::io::Error),
}

impl fmt::Display for AnnounceError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Malformed(value) => write!(f, "the announcement switch's value is not <port>:<secret>: {value}"),
            Self::Send(e) => write!(f, "cannot announce Chromium's graphics process to Denice: {e}"),
        }
    }
}

impl std::error::Error for AnnounceError {}

/// The announcement the command line asks for: none unless this is Chromium's graphics process and Denice gave it the
/// announcement switch.
///
/// # Errors
/// Returns why the switch's value cannot be read.
pub fn requested(args: &[OsString]) -> Result<Option<Announcement>, AnnounceError> {
    if !args.iter().any(|arg| arg == GPU_PROCESS) {
        return Ok(None);
    }

    let Some(value) = args.iter().find_map(|arg| arg.to_str().and_then(|text| text.strip_prefix(SWITCH))) else {
        return Ok(None);
    };
    let malformed = || AnnounceError::Malformed(value.to_owned());
    let (port, secret) = value.split_once(':').ok_or_else(malformed)?;
    let port = port.parse::<u16>().map_err(|_| malformed())?;
    if port == 0 || secret.is_empty() || !secret.chars().all(|c| c.is_ascii_alphanumeric()) {
        return Err(malformed());
    }

    Ok(Some(Announcement { port, secret: secret.to_owned() }))
}

/// Sends the announcement for the process `process_id` to Denice on the loopback port.
///
/// # Errors
/// Returns why Denice could not be reached or the line not sent.
pub fn send(announcement: &Announcement, process_id: u32) -> Result<(), AnnounceError> {
    let mut stream = TcpStream::connect((Ipv4Addr::LOCALHOST, announcement.port)).map_err(AnnounceError::Send)?;
    stream.write_all(format!("{} {process_id}\n", announcement.secret).as_bytes()).map_err(AnnounceError::Send)
}

#[cfg(test)]
#[path = "announce_tests.rs"]
mod tests;
