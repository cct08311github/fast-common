using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Fast.Protocol;

/// <summary>Who a program runs as.</summary>
/// <param name="Integrity">The last number of the integrity level.</param>
/// <param name="Raised">Given more rights by User Account Control. Such a program does not talk to others.</param>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial record Identity(string Sid, uint Session, uint Integrity, bool Raised)
{
    private const int TokenSessionId = 12, TokenElevationType = 18, TokenIntegrityLevel = 25;

    public static Identity OfThisProgram()
    {
        using var me = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        // When Windows does not say, the program counts as raised.
        const uint full = 2;
        var raised = Number(me.AccessToken, TokenElevationType) is not { } type || type == full;
        return new(me.User!.Value, Number(me.AccessToken, TokenSessionId) ?? throw new Win32Exception(), IntegrityOf(me.AccessToken), raised);
    }

    public string PipeOf(FastProgram program) => $"Fast.1.{program}.{Sid}.{Session}.{Integrity}";

    /// <summary>The integrity level of whoever is at the other end of a pipe that has been read from.</summary>
    public static uint OfCaller(SafePipeHandle pipe)
    {
        // The caller allows to be identified, not to be acted for.
        if (ImpersonateNamedPipeClient(pipe) == 0) throw new Win32Exception();
        SafeAccessTokenHandle token;
        int opened, error;
        try
        {
            const uint query = 8;
            opened = OpenThreadToken(-2, query, 1, out token);
            error = Marshal.GetLastPInvokeError();
        }
        finally
        {
            // Otherwise this thread would go on as somebody else.
            if (RevertToSelf() == 0) Environment.FailFast("RevertToSelf");
        }
        using (token) return opened != 0 ? IntegrityOf(token) : throw new Win32Exception(error);
    }

    /// <summary>The owner of a pipe and its integrity level.</summary>
    public static (string Owner, uint Integrity) OwnerOf(SafePipeHandle pipe)
    {
        const int kernelObject = 6;
        const uint ownerAndLabel = 0x1 | 0x10;
        var error = GetSecurityInfo(pipe, kernelObject, ownerAndLabel, 0, 0, 0, 0, out var place);
        if (error != 0) throw new Win32Exception(error);
        try
        {
            var bytes = new Span<byte>((void*)place, GetSecurityDescriptorLength(place)).ToArray();
            var descriptor = new RawSecurityDescriptor(bytes, 0);
            const uint medium = 0x2000;
            var integrity = medium;
            if (descriptor.SystemAcl is { Count: > 0 } labels)
            {
                // .NET does not know this kind of entry: the mask, and then the SID, whose last number is the level.
                if (labels[0] is not CustomAce entry || entry.GetOpaque() is not { Length: > 4 } label) throw new UnauthorizedAccessException();
                integrity = BitConverter.ToUInt32(label.AsSpan()[^4..]);
            }
            return (descriptor.Owner?.Value ?? throw new UnauthorizedAccessException(), integrity);
        }
        finally { _ = LocalFree(place); }
    }

    private static uint? Number(SafeAccessTokenHandle token, int kind)
    {
        uint value;
        return GetTokenInformation(token, kind, &value, sizeof(uint), out _) != 0 ? value : null;
    }

    private static uint IntegrityOf(SafeAccessTokenHandle token)
    {
        // A structure that begins with a pointer to the SID, and the SID itself.
        var room = stackalloc nint[16];
        if (GetTokenInformation(token, TokenIntegrityLevel, room, (uint)(16 * sizeof(nint)), out _) == 0) throw new Win32Exception();
        var sid = new SecurityIdentifier(room[0]);
        return uint.Parse(sid.Value.AsSpan(sid.Value.LastIndexOf('-') + 1));
    }

    [LibraryImport("advapi32", SetLastError = true)]
    private static partial int GetTokenInformation(SafeAccessTokenHandle token, int kind, void* place, uint size, out uint length);
    [LibraryImport("advapi32", SetLastError = true)] private static partial int ImpersonateNamedPipeClient(SafePipeHandle pipe);
    [LibraryImport("advapi32", SetLastError = true)] private static partial int OpenThreadToken(nint thread, uint access, int asProcess, out SafeAccessTokenHandle token);
    [LibraryImport("advapi32")] private static partial int RevertToSelf();
    [LibraryImport("advapi32")]
    private static partial int GetSecurityInfo(SafePipeHandle handle, int kind, uint what, nint owner, nint group, nint access, nint label, out nint descriptor);
    [LibraryImport("advapi32")] private static partial int GetSecurityDescriptorLength(nint descriptor);
    [LibraryImport("kernel32")] private static partial nint LocalFree(nint memory);
}
