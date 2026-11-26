using System;
using System.Runtime.InteropServices;
using System.Text;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Abstraction for storing and retrieving sensitive user credentials outside plain configuration files.
/// </summary>
public interface ISecretStore
{
    bool TryRead(string targetName, out string secret);
    bool Write(string targetName, string secret);
    bool Delete(string targetName);
}

/// <summary>
/// Stores API keys encrypted inside Windows Credential Manager (CurrentUser generic credentials).
/// </summary>
public sealed class WindowsCredentialStore : ISecretStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public bool TryRead(string targetName, out string secret)
    {
        secret = string.Empty;
        if (string.IsNullOrWhiteSpace(targetName) || !OperatingSystem.IsWindows())
        {
            return false;
        }

        if (!CredReadW(targetName, CredTypeGeneric, 0, out IntPtr credPtr))
        {
            return false;
        }

        try
        {
            CREDENTIAL cred = Marshal.PtrToStructure<CREDENTIAL>(credPtr);
            if (cred.CredentialBlobSize <= 0 || cred.CredentialBlob == IntPtr.Zero)
            {
                return true;
            }

            byte[] bytes = new byte[cred.CredentialBlobSize];
            try
            {
                Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                secret = Encoding.Unicode.GetString(bytes);
                return true;
            }
            finally
            {
                Array.Clear(bytes, 0, bytes.Length);
            }
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public bool Write(string targetName, string secret)
    {
        if (string.IsNullOrWhiteSpace(targetName) || !OperatingSystem.IsWindows())
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(secret))
        {
            return Delete(targetName);
        }

        byte[] bytes = Encoding.Unicode.GetBytes(secret);
        IntPtr blobPtr = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blobPtr, bytes.Length);
            var credential = new CREDENTIAL
            {
                Type = CredTypeGeneric,
                TargetName = targetName,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName
            };

            return CredWriteW(ref credential, 0);
        }
        finally
        {
            Array.Clear(bytes, 0, bytes.Length);
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    public bool Delete(string targetName)
    {
        if (string.IsNullOrWhiteSpace(targetName) || !OperatingSystem.IsWindows())
        {
            return false;
        }

        if (CredDeleteW(targetName, CredTypeGeneric, 0))
        {
            return true;
        }

        return Marshal.GetLastWin32Error() == ErrorNotFound;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string TargetName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, int reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref CREDENTIAL userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = true)]
    private static extern void CredFree(IntPtr cred);
}
