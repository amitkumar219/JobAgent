using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using JobAgent.Core;

namespace JobAgent.Infrastructure;

/// <summary>Keeps passwords in Windows Credential Manager, encrypted for the signed-in Windows user.</summary>
public sealed class WindowsSecretStore(string prefix) : ISecretStore
{
    private const uint Generic = 1;
    private const uint PersistLocalMachine = 2;
    private const int NotFound = 1168;

    public void Save(string site, LoginSecret secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret.Password);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = Generic,
                TargetName = prefix + site,
                UserName = secret.UserName,
                CredentialBlob = blob,
                CredentialBlobSize = (uint)bytes.Length,
                Persist = PersistLocalMachine,
            };
            if (!CredWrite(ref credential, 0)) throw LastError();
        }
        finally
        {
            Array.Clear(bytes);
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    public LoginSecret? Find(string site)
    {
        if (!CredRead(prefix + site, Generic, 0, out var pointer))
        {
            if (Marshal.GetLastWin32Error() == NotFound) return null;
            throw LastError();
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            var password = Marshal.PtrToStringUni(credential.CredentialBlob, (int)credential.CredentialBlobSize / 2);
            return new LoginSecret(credential.UserName ?? "", password ?? "");
        }
        finally { CredFree(pointer); }
    }

    public void Delete(string site) => DeleteTarget(prefix + site);

    public void DeleteAll()
    {
        if (!CredEnumerate(prefix + "*", 0, out var count, out var list))
        {
            if (Marshal.GetLastWin32Error() == NotFound) return;
            throw LastError();
        }
        var targets = new List<string>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                var credential = Marshal.PtrToStructure<Credential>(Marshal.ReadIntPtr(list, i * IntPtr.Size));
                if (credential.Type == Generic && credential.TargetName?.StartsWith(prefix, StringComparison.Ordinal) == true)
                    targets.Add(credential.TargetName);
            }
        }
        finally { CredFree(list); }
        targets.ForEach(DeleteTarget);
    }

    private static void DeleteTarget(string target)
    {
        if (!CredDelete(target, Generic, 0) && Marshal.GetLastWin32Error() != NotFound) throw LastError();
    }

    private static Win32Exception LastError() => new(Marshal.GetLastWin32Error());

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerate(string filter, uint flags, out int count, out IntPtr credentials);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
