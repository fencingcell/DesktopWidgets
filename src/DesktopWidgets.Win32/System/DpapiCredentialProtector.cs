using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Providers;

namespace DesktopWidgets.Win32.System;

public sealed class DpapiCredentialProtector : ICredentialProtector
{
    private const uint CryptProtectUiForbidden = 0x1;
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("DesktopWidgets.Calendar.DPAPI.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var inBlob = default(DataBlob);
        var entropyBlob = default(DataBlob);
        var outBlob = default(DataBlob);

        try
        {
            inBlob = AllocBlob(plainBytes);
            entropyBlob = AllocBlob(AppEntropy);
            if (!CryptProtectData(
                    ref inBlob,
                    "DesktopWidgets Calendar",
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
            {
                throw new CryptographicException($"CryptProtectData failed with Win32 error {Marshal.GetLastWin32Error()}.");
            }

            var protectedBytes = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, protectedBytes, 0, outBlob.CbData);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);
            FreeLocalBlob(ref outBlob);
        }
    }

    public string? Unprotect(string protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return null;
        }

        byte[] cipherBytes;
        try
        {
            cipherBytes = Convert.FromBase64String(protectedBase64);
        }
        catch (FormatException)
        {
            return null;
        }

        if (cipherBytes.Length == 0)
        {
            return null;
        }

        var inBlob = default(DataBlob);
        var entropyBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        byte[]? plainBytes = null;

        try
        {
            inBlob = AllocBlob(cipherBytes);
            entropyBlob = AllocBlob(AppEntropy);
            if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
            {
                AppLogger.Warn($"DPAPI CryptUnprotectData failed with Win32 error {Marshal.GetLastWin32Error()}.");
                return null;
            }

            plainBytes = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, plainBytes, 0, outBlob.CbData);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"DPAPI Unprotect failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (plainBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }

            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);
            FreeLocalBlob(ref outBlob);
        }
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { CbData = bytes.Length, PbData = ptr };
    }

    private static void FreeHGlobalBlob(ref DataBlob blob)
    {
        if (blob.PbData != IntPtr.Zero)
        {
            ZeroUnmanagedBuffer(blob.PbData, blob.CbData);
            Marshal.FreeHGlobal(blob.PbData);
            blob.PbData = IntPtr.Zero;
            blob.CbData = 0;
        }
    }

    private static void FreeLocalBlob(ref DataBlob blob)
    {
        if (blob.PbData != IntPtr.Zero)
        {
            ZeroUnmanagedBuffer(blob.PbData, blob.CbData);
            LocalFree(blob.PbData);
            blob.PbData = IntPtr.Zero;
            blob.CbData = 0;
        }
    }

    private static unsafe void ZeroUnmanagedBuffer(IntPtr ptr, int length)
    {
        if (ptr != IntPtr.Zero && length > 0)
        {
            CryptographicOperations.ZeroMemory(new Span<byte>((void*)ptr, length));
        }
    }
}
