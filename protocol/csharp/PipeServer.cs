using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Fast.Protocol;

/// <summary>What a program does with requests. Called on threads of the pool, never on that of the window.</summary>
public interface IReceiver
{
    /// <summary>Whether this action is taken at the moment.</summary>
    bool Offers(string action);

    /// <summary>
    /// Hands the action to the window and answers at once; questions to the user come afterwards. Only `capture` and
    /// `lock` are answered with code 0 once it is done: saved, or locked. With code 7 when that cannot be done or told.
    /// The whole request is given, so that one that comes again can be told from another with the same id; compare the texts or the fields one
    /// by one, as <c>Equals</c> compares the lists in it by reference. The answer gets its id here.
    /// </summary>
    /// <param name="caller">
    /// The process id of who sent it, only to compare with the window in front. It proves nothing and protects nothing.
    /// Once that process has ended the number may be given to another, so a receiver that keeps it opens a handle to the
    /// process before it answers.
    /// </param>
    ValueTask<Answer> Take(Request request, int caller);
}

/// <summary>The receiving end of the pipe (section 7). Listens until it is disposed.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class PipeServer : IDisposable
{
    /// <summary>Connections at a time.</summary>
    private const int Places = 4;

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;

    /// <exception cref="Win32Exception">The name is already taken.</exception>
    /// <exception cref="UnauthorizedAccessException">User Account Control has given this program more rights.</exception>
    public PipeServer(FastProgram program, IReceiver receiver)
    {
        var me = Identity.OfThisProgram();
        if (me.Raised) throw new UnauthorizedAccessException();
        // All places are made here, so that the name is ours from now until the end.
        var places = new List<NamedPipeServerStream>();
        try
        {
            for (var i = 0; i < Places; i++) places.Add(MakePlace(me, program, first: i == 0));
        }
        catch
        {
            places.ForEach(p => p.Dispose());
            throw;
        }
        _serving = Task.WhenAll(places.Select(p => Task.Run(() => Serve(p, me.Integrity, receiver, _stop.Token))));
    }

    /// <summary>
    /// Cuts off the answers on their way, and the caller then sees no answer. Waits a moment for the places to close; a
    /// receiver that takes longer keeps its place until it is done. So do not call it from inside
    /// <see cref="IReceiver.Take"/>, nor while holding a lock that Take needs: the place cannot close while it waits.
    /// </summary>
    public void Dispose()
    {
        _stop.Cancel();
        _serving.Wait(TimeSpan.FromSeconds(2));
    }

    internal static unsafe NamedPipeServerStream MakePlace(Identity me, FastProgram program, bool first)
    {
        // Owned by this user, not by the group of administrators. Nobody from the network, only this user, and nobody
        // with a lower integrity level, neither to write nor to read.
        var rules = $"O:{me.Sid}D:P(D;;GA;;;NU)(A;;GRGW;;;{me.Sid})S:(ML;;NWNR;;;S-1-16-{me.Integrity})";
        const uint revision = 1;
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(rules, revision, out var descriptor, 0) == 0) throw new Win32Exception();
        try
        {
            var security = new Security { Length = sizeof(Security), Descriptor = descriptor };
            const uint bothWays = 3, overlapped = 0x40000000, firstOne = 0x00080000, rejectRemote = 8, room = 64 * 1024;
            var pipe = CreateNamedPipeW($@"\\.\pipe\{me.PipeOf(program)}", bothWays | overlapped | (first ? firstOne : 0), rejectRemote, Places, room, room, 0, &security);
            if (!pipe.IsInvalid) return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, pipe);
            var error = Marshal.GetLastPInvokeError();
            pipe.Dispose();
            throw new Win32Exception(error);
        }
        finally { _ = LocalFree(descriptor); }
    }

    internal static async Task Serve(NamedPipeServerStream pipe, uint integrity, IReceiver receiver, CancellationToken stop)
    {
        await using var end = pipe;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // Stopped while nobody is connected: there is nothing to cut off and no reason to wait.
                try { await pipe.WaitForConnectionAsync(stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
                clock.CancelAfter(PipeClient.Exchange);
                await Converse(pipe, integrity, receiver, clock.Token);
                // What was sent is lost when this end closes first.
                var rest = new byte[4096];
                while (await pipe.ReadAsync(rest, clock.Token) > 0) { }
            }
            // Whatever goes wrong here concerns this caller only.
            catch (Exception) { }
            try { pipe.Disconnect(); }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                // The caller was gone before it was noticed. .NET does not count it as connected and so does nothing, but
                // to Windows it still has the place, which would never be free again.
                _ = DisconnectNamedPipe(pipe.SafePipeHandle);
                // This keeps a lasting error from using up a processor.
                await Task.Delay(50, CancellationToken.None);
            }
        }
    }

    private static async Task Converse(NamedPipeServerStream pipe, uint integrity, IReceiver receiver, CancellationToken stop)
    {
        var most = receiver.Offers("capture") ? Format.MostWithCapture : Format.Most;
        // Windows knows the caller only after something has been read: the length is enough, so that the text of a caller
        // that gets no answer is not taken in. Throwing ends the connection without reading further.
        var text = await pipe.Receive(most, stop, () =>
        {
            if (Identity.OfCaller(pipe.SafePipeHandle) != integrity) throw new UnauthorizedAccessException();
        });
        if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var caller) == 0 || caller == 0) return;
        var (request, id, code) = text is null ? (null, "", Code.TooLarge) : Request.Read(text, receiver.Offers);
        var answer = request is null ? new Answer(code) : await receiver.Take(request, (int)caller);
        await pipe.Send(answer.ToText(id), stop);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Security
    {
        public int Length;
        public nint Descriptor;
        public int Inherit;
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial SafePipeHandle CreateNamedPipeW(string name, uint access, uint mode, uint places, uint output, uint input, uint limit, Security* security);
    [LibraryImport("kernel32")] private static partial int DisconnectNamedPipe(SafePipeHandle pipe);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);
    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out nint descriptor, nint size);
    [LibraryImport("kernel32")] private static partial nint LocalFree(nint memory);
}
