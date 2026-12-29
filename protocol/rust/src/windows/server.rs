//! The receiving end of the pipe.
use std::io;
use std::ptr::null_mut;
use std::sync::Arc;
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::HANDLE;
use windows_sys::Win32::Security::Authorization::{
    ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows_sys::Win32::Security::SECURITY_ATTRIBUTES;
use windows_sys::Win32::Storage::FileSystem::{
    FILE_FLAG_FIRST_PIPE_INSTANCE, FILE_FLAG_OVERLAPPED, PIPE_ACCESS_DUPLEX,
};
use windows_sys::Win32::System::Pipes::{
    CreateNamedPipeW, DisconnectNamedPipe, GetNamedPipeClientProcessId, PIPE_READMODE_BYTE, PIPE_REJECT_REMOTE_CLIENTS,
    PIPE_TYPE_BYTE, PIPE_WAIT,
};

use super::channel::{Channel, Event, Until};
use super::identity::{integrity_of_caller, Identity, Local};
use super::{ok, owned, wide, EXCHANGE};
use crate::{Answer, Program, Request, MOST, MOST_WITH_CAPTURE};

/// Connections at a time.
const PLACES: u32 = 4;

/// What a program does with requests. Called on threads of the server, never on that of the window.
///
/// A program with a [`Server`] must be built with `panic = "abort"`: a panic in here then ends the whole program, so what
/// comes from outside must not lead to one. Without it, a panic ends only the thread, and its connection place is not
/// served again.
pub trait Receiver: Send + Sync + 'static {
    /// Whether this action is taken at the moment.
    fn offers(&self, action: &str) -> bool;
    /// Hands the action to the window and answers at once; questions to the user come afterwards. Only `capture` and
    /// `lock` are answered with code 0 once it is done: saved, or locked. With code 7 when that cannot be done or told.
    /// The whole request is given, so that one that comes again can be told from another with the same id. The answer gets its id here.
    ///
    /// `caller` is the process id of who sent it, only to compare with the window in front. It proves nothing and
    /// protects nothing. Once that process has ended the number may be given to another, so a receiver that keeps it
    /// opens a handle to the process before it answers.
    fn take(&self, request: Request, caller: u32) -> Answer;
}

/// Listens until it is dropped.
///
/// Dropping it waits, without a time limit, for every [`Receiver`] call that is under way. So it must not be dropped from
/// inside [`Receiver::take`], nor while holding a lock that `take` needs: neither would ever return.
pub struct Server {
    stop: Arc<Event>,
    threads: Vec<JoinHandle<()>>,
}

impl Server {
    /// Fails when the name is already taken, and in a program that User Account Control has given more rights.
    pub fn start(program: Program, receiver: Arc<dyn Receiver>) -> io::Result<Self> {
        let me = Identity::of_this_program()?;
        if me.raised {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        let stop = Arc::new(Event::new()?);
        // All places are made here, so that the name is ours from now until the end.
        let places: Vec<Channel> = (0..PLACES).map(|i| place(&me, program, i == 0)).collect::<io::Result<_>>()?;
        // Should a thread not start, dropping this ends the ones that have.
        let mut server = Self { stop, threads: Vec::new() };
        for channel in places {
            let (stop, receiver) = (server.stop.clone(), receiver.clone());
            let serving = move || serve(&channel, me.integrity, receiver.as_ref(), &stop);
            server.threads.push(std::thread::Builder::new().spawn(serving)?);
        }
        Ok(server)
    }
}

impl Drop for Server {
    fn drop(&mut self) {
        self.stop.set();
        for thread in self.threads.drain(..) {
            _ = thread.join();
        }
    }
}

pub(super) fn place(me: &Identity, program: Program, first: bool) -> io::Result<Channel> {
    const ROOM: u32 = 64 * 1024;
    // Owned by this user, not by the group of administrators. Nobody from the network, only this user, and nobody with
    // a lower integrity level, neither to write nor to read.
    let rules = format!("O:{0}D:P(D;;GA;;;NU)(A;;GRGW;;;{0})S:(ML;;NWNR;;;S-1-16-{1})", me.sid, me.integrity);
    let mut descriptor = null_mut();
    let rules = wide(&rules);
    // SAFETY: the text ends with a zero, and Windows fills in the pointer.
    ok(unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            rules.as_ptr(),
            SDDL_REVISION_1,
            &mut descriptor,
            null_mut(),
        )
    })?;
    let descriptor = Local(descriptor);
    let security = SECURITY_ATTRIBUTES {
        nLength: size_of::<SECURITY_ATTRIBUTES>() as u32,
        lpSecurityDescriptor: descriptor.0,
        bInheritHandle: 0,
    };
    let name = wide(&me.pipe(program));
    let access = PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | if first { FILE_FLAG_FIRST_PIPE_INSTANCE } else { 0 };
    let mode = PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS;
    // SAFETY: the name ends with a zero, and the security lives until after the call.
    Channel::new(unsafe { owned(CreateNamedPipeW(name.as_ptr(), access, mode, PLACES, ROOM, ROOM, 0, &security)) }?)
}

fn serve(channel: &Channel, integrity: u32, receiver: &dyn Receiver, stop: &Event) {
    loop {
        let connected = channel.connect(Until { deadline: None, stop: Some(stop) });
        match connected {
            Ok(()) => {
                let until = Until { deadline: Some(Instant::now() + EXCHANGE), stop: Some(stop) };
                // Whatever goes wrong here concerns this caller only.
                if converse(channel, integrity, receiver, until).is_ok() {
                    channel.wait_for_end(until);
                }
            }
            Err(e) if e.kind() == io::ErrorKind::Interrupted => return,
            // The caller was gone before it was noticed. The pause keeps a lasting error from using up a processor.
            Err(_) => std::thread::sleep(Duration::from_millis(50)),
        }
        // SAFETY: the handle is open.
        unsafe { DisconnectNamedPipe(channel.handle()) };
    }
}

pub(super) fn converse(channel: &Channel, integrity: u32, receiver: &dyn Receiver, until: Until) -> io::Result<()> {
    let offered = |action: &str| receiver.offers(action);
    let most = if offered("capture") { MOST_WITH_CAPTURE } else { MOST };
    // Windows knows the caller only after something has been read: the length is enough, so that the text of a caller
    // that gets no answer is not taken in.
    let text = channel.receive_after(most, until, || {
        if integrity_of_caller(channel.handle())? != integrity {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        Ok(())
    })?;
    let caller = process_of_caller(channel.handle())?;
    let request = match text {
        None => Err(crate::Refusal { id: String::new(), code: crate::Code::TOO_LARGE }),
        Some(text) => Request::read(&text, offered),
    };
    let answer = match request {
        Ok(request) => {
            let id = request.id.clone();
            receiver.take(request, caller).to_text(&id)
        }
        Err(refusal) => Answer::from(refusal.code).to_text(&refusal.id),
    };
    channel.send(&answer, until)
}

fn process_of_caller(pipe: HANDLE) -> io::Result<u32> {
    let mut id = 0;
    // SAFETY: the handle is open.
    ok(unsafe { GetNamedPipeClientProcessId(pipe, &mut id) })?;
    if id == 0 {
        return Err(io::ErrorKind::NotFound.into());
    }
    Ok(id)
}
