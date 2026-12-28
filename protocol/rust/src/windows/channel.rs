//! One end of a pipe: whole texts with their length in front, and a time limit for everything.
use std::io;
use std::os::windows::io::OwnedHandle;
use std::ptr::{null, null_mut};
use std::time::Instant;

use windows_sys::Win32::Foundation::{
    ERROR_IO_PENDING, ERROR_PIPE_CONNECTED, HANDLE, WAIT_FAILED, WAIT_OBJECT_0, WAIT_TIMEOUT,
};
use windows_sys::Win32::Storage::FileSystem::{ReadFile, WriteFile};
use windows_sys::Win32::System::Pipes::ConnectNamedPipe;
use windows_sys::Win32::System::Threading::{
    CreateEventW, SetEvent, WaitForMultipleObjects, WaitForSingleObject, INFINITE,
};
use windows_sys::Win32::System::IO::{CancelIoEx, GetOverlappedResult, OVERLAPPED};

use super::{ok, owned, raw};

/// Something that is either set or not, and stays so.
pub struct Event(OwnedHandle);

impl Event {
    pub fn new() -> io::Result<Self> {
        // SAFETY: no name and no security; it is reset by hand.
        Ok(Self(unsafe { owned(CreateEventW(null(), 1, 0, null())) }?))
    }

    pub fn set(&self) {
        // SAFETY: the handle is open.
        unsafe { SetEvent(raw(&self.0)) };
    }

    fn is_set(&self) -> bool {
        // SAFETY: the handle is open; no time is waited.
        unsafe { WaitForSingleObject(raw(&self.0), 0) == WAIT_OBJECT_0 }
    }
}

/// When to give up.
#[derive(Clone, Copy)]
pub struct Until<'a> {
    pub deadline: Option<Instant>,
    pub stop: Option<&'a Event>,
}

impl Until<'_> {
    pub fn check(self) -> io::Result<()> {
        if self.stop.is_some_and(Event::is_set) {
            Err(io::ErrorKind::Interrupted.into())
        } else if self.deadline.is_some_and(|deadline| Instant::now() >= deadline) {
            Err(io::ErrorKind::TimedOut.into())
        } else {
            Ok(())
        }
    }
}

/// A pipe that was opened for overlapped use.
pub struct Channel {
    pipe: OwnedHandle,
    done: Event,
}

impl Channel {
    pub fn new(pipe: OwnedHandle) -> io::Result<Self> {
        Ok(Self { pipe, done: Event::new()? })
    }

    pub fn handle(&self) -> HANDLE {
        raw(&self.pipe)
    }

    /// Waits for a caller.
    pub fn connect(&self, until: Until) -> io::Result<()> {
        // SAFETY: the structure lives until the wait is over.
        match self.run(until, |pipe, state| unsafe { ConnectNamedPipe(pipe, state) }) {
            Err(e) if e.raw_os_error() == Some(ERROR_PIPE_CONNECTED as i32) => Ok(()),
            result => result.map(drop),
        }
    }

    pub fn send(&self, text: &[u8], until: Until) -> io::Result<()> {
        let length = u32::try_from(text.len()).map_err(io::Error::other)?;
        self.write(&length.to_le_bytes(), until)?;
        self.write(text, until)
    }

    /// None when the other end says more than `most`. Nothing has been reserved for it then.
    pub fn receive(&self, most: usize, until: Until) -> io::Result<Option<Vec<u8>>> {
        self.receive_after(most, until, || Ok(()))
    }

    /// As [`Channel::receive`], with a check after the length has been read and before any of the text is.
    pub fn receive_after(
        &self,
        most: usize,
        until: Until,
        check: impl FnOnce() -> io::Result<()>,
    ) -> io::Result<Option<Vec<u8>>> {
        const PART: usize = 64 * 1024;
        let mut length = [0; 4];
        self.read(&mut length, until)?;
        let length = u32::from_le_bytes(length) as usize;
        check()?;
        if length > most {
            return Ok(None);
        }
        let mut text = Vec::new();
        while text.len() < length {
            let old = text.len();
            text.resize(length.min(old + PART), 0);
            self.read(&mut text[old..], until)?;
        }
        Ok(Some(text))
    }

    /// Waits until the other end has closed. What was sent is lost when this end closes first.
    pub fn wait_for_end(&self, until: Until) {
        let mut rest = [0; 4096];
        let (start, length) = (rest.as_mut_ptr(), rest.len() as u32);
        // SAFETY: the place is ours until the wait is over.
        while self.run(until, |pipe, state| unsafe { ReadFile(pipe, start, length, null_mut(), state) }).is_ok() {}
    }

    fn read(&self, mut place: &mut [u8], until: Until) -> io::Result<()> {
        while !place.is_empty() {
            let (start, length) = (place.as_mut_ptr(), place.len() as u32);
            // SAFETY: the place is ours until the wait is over.
            let count = self.run(until, |pipe, state| unsafe { ReadFile(pipe, start, length, null_mut(), state) })?;
            if count == 0 {
                return Err(io::ErrorKind::UnexpectedEof.into());
            }
            place = &mut place[count..];
        }
        Ok(())
    }

    pub(super) fn write(&self, mut text: &[u8], until: Until) -> io::Result<()> {
        while !text.is_empty() {
            let (start, length) = (text.as_ptr(), text.len() as u32);
            // SAFETY: the text does not change until the wait is over.
            let count = self.run(until, |pipe, state| unsafe { WriteFile(pipe, start, length, null_mut(), state) })?;
            text = &text[count..];
        }
        Ok(())
    }

    /// Starts something and waits for it. When it takes too long it is called off, and only after Windows has let go of
    /// the memory does this return.
    fn run(&self, until: Until, start: impl FnOnce(HANDLE, *mut OVERLAPPED) -> i32) -> io::Result<usize> {
        // Also before what would complete at once: an end that never stops sending must not get round the limit.
        until.check()?;
        // SAFETY: a structure of numbers and pointers, for which zero means "not set".
        let mut state: OVERLAPPED = unsafe { std::mem::zeroed() };
        state.hEvent = raw(&self.done.0);
        let started = ok(start(self.handle(), &mut state));
        let mut outcome = Ok(());
        if let Err(e) = started {
            if e.raw_os_error() != Some(ERROR_IO_PENDING as i32) {
                return Err(e);
            }
            outcome = self.wait(until);
            if outcome.is_err() {
                // SAFETY: the same structure as above.
                unsafe { CancelIoEx(self.handle(), &state) };
            }
        }
        let mut count = 0;
        // SAFETY: waits until Windows is done with `state`.
        let finished = ok(unsafe { GetOverlappedResult(self.handle(), &state, &mut count, 1) });
        outcome.and(finished).map(|()| count as usize)
    }

    fn wait(&self, until: Until) -> io::Result<()> {
        let left = match until.deadline {
            None => INFINITE,
            Some(deadline) => deadline.saturating_duration_since(Instant::now()).as_millis() as u32,
        };
        let mut handles = vec![raw(&self.done.0)];
        handles.extend(until.stop.map(|e| raw(&e.0)));
        // SAFETY: all handles are open.
        match unsafe { WaitForMultipleObjects(handles.len() as u32, handles.as_ptr(), 0, left) } {
            WAIT_OBJECT_0 => Ok(()),
            WAIT_TIMEOUT => Err(io::ErrorKind::TimedOut.into()),
            WAIT_FAILED => Err(io::Error::last_os_error()),
            _ => Err(io::ErrorKind::Interrupted.into()),
        }
    }
}
