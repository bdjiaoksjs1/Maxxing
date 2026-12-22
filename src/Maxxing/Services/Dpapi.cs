using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Maxxing.Services;

/// <summary>Windows DPAPI（CurrentUser 作用域）加解密：只允许当前 Windows 用户解开本机保存的凭据。</summary>
internal static class Dpapi
{
    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Maxxing.AiQuota.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string? plain)
    {
        string text = plain ?? "";
        if (text.Length == 0) return "";
        byte[] input = Encoding.UTF8.GetBytes(text);
        var inBlob = new DATA_BLOB();
        var entropyBlob = new DATA_BLOB();
        var outBlob = new DATA_BLOB();
        IntPtr pIn = IntPtr.Zero, pEntropy = IntPtr.Zero;
        try
        {
            pIn = Marshal.AllocHGlobal(input.Length);
            Marshal.Copy(input, 0, pIn, input.Length);
            inBlob.cbData = input.Length;
            inBlob.pbData = pIn;

            pEntropy = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, pEntropy, Entropy.Length);
            entropyBlob.cbData = Entropy.Length;
            entropyBlob.pbData = pEntropy;

            if (!CryptProtectData(ref inBlob, "Maxxing", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                throw new CryptographicException("Windows DPAPI 加密失败，错误码 " + Marshal.GetLastWin32Error());
            byte[] encrypted = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
            return Convert.ToBase64String(encrypted);
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            if (pIn != IntPtr.Zero) Marshal.FreeHGlobal(pIn);
            if (pEntropy != IntPtr.Zero) Marshal.FreeHGlobal(pEntropy);
        }
    }

    public static string Unprotect(string? encryptedBase64)
    {
        if (string.IsNullOrWhiteSpace(encryptedBase64)) return "";
        byte[] input;
        try { input = Convert.FromBase64String(encryptedBase64.Trim()); }
        catch { return ""; }
        if (input.Length == 0) return "";
        var inBlob = new DATA_BLOB();
        var entropyBlob = new DATA_BLOB();
        var outBlob = new DATA_BLOB();
        IntPtr pIn = IntPtr.Zero, pEntropy = IntPtr.Zero;
        try
        {
            pIn = Marshal.AllocHGlobal(input.Length);
            Marshal.Copy(input, 0, pIn, input.Length);
            inBlob.cbData = input.Length;
            inBlob.pbData = pIn;

            pEntropy = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, pEntropy, Entropy.Length);
            entropyBlob.cbData = Entropy.Length;
            entropyBlob.pbData = pEntropy;

            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                return "";
            byte[] plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(plain);
        }
        catch { return ""; }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            if (pIn != IntPtr.Zero) Marshal.FreeHGlobal(pIn);
            if (pEntropy != IntPtr.Zero) Marshal.FreeHGlobal(pEntropy);
        }
    }
}