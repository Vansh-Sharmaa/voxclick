using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace VoxClick.Windows;

public static class CredentialManager
{
    private const string TargetPrefix = "VoxClick/";

    public static string? Read(string account)
    {
        var target = TargetPrefix + account;
        var result = CredRead(target, CRED_TYPE.GENERIC, 0, out var credentialPtr);
        
        if (!result)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 1168) // ERROR_NOT_FOUND
            {
                return null;
            }
            return null;
        }

        try
        {
            var credential = Marshal.PtrToStructure<CREDENTIAL>(credentialPtr);
            if (credential.CredentialBlobSize > 0 && credential.CredentialBlob != IntPtr.Zero)
            {
                var password = Marshal.PtrToStringUni(credential.CredentialBlob, (int)credential.CredentialBlobSize / 2);
                return password;
            }
            return null;
        }
        finally
        {
            if (credentialPtr != IntPtr.Zero)
            {
                CredFree(credentialPtr);
            }
        }
    }

    public static bool Write(string account, string secret)
    {
        var target = TargetPrefix + account;
        
        var credential = new CREDENTIAL
        {
            Type = CRED_TYPE.GENERIC,
            TargetName = target,
            UserName = Environment.UserName,
            CredentialBlob = Marshal.StringToHGlobalUni(secret),
            CredentialBlobSize = (uint)(Encoding.Unicode.GetByteCount(secret)),
            Persist = CRED_PERSIST.LOCAL_MACHINE,
            AttributeCount = 0,
            Attributes = IntPtr.Zero,
            Comment = "VoxClick API key"
        };

        var result = CredWrite(ref credential, 0);
        
        Marshal.FreeHGlobal(credential.CredentialBlob);
        
        return result;
    }

    public static bool Delete(string account)
    {
        var target = TargetPrefix + account;
        return CredDelete(target, CRED_TYPE.GENERIC, 0);
    }

    public static string[] List()
    {
        var filter = TargetPrefix + "*";
        var result = CredEnumerate(filter, 0, out var count, out var credentialsPtr);
        
        if (!result)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 1168) // ERROR_NOT_FOUND
            {
                return Array.Empty<string>();
            }
            return Array.Empty<string>();
        }

        try
        {
            var list = new List<string>();
            var ptrArray = new IntPtr[count];
            Marshal.Copy(credentialsPtr, ptrArray, 0, (int)count);
            
            foreach (var ptr in ptrArray)
            {
                var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
                if (cred.TargetName.StartsWith(TargetPrefix))
                {
                    list.Add(cred.TargetName[TargetPrefix.Length..]);
                }
            }
            return list.ToArray();
        }
        finally
        {
            CredFree(credentialsPtr);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, CRED_TYPE type, int reservedFlags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite([In] ref CREDENTIAL credential, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, CRED_TYPE type, int reservedFlags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr credentials);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);

    private enum CRED_TYPE : uint
    {
        GENERIC = 1,
        DOMAIN_PASSWORD = 2,
        DOMAIN_CERTIFICATE = 3,
        DOMAIN_VISIBLE_PASSWORD = 4,
        MAXIMUM = 5
    }

    private enum CRED_PERSIST : uint
    {
        SESSION = 1,
        LOCAL_MACHINE = 2,
        ENTERPRISE = 3
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public CRED_TYPE Type;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string TargetName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public CRED_PERSIST Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string UserName;
    }
}