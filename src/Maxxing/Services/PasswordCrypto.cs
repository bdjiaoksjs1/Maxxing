using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Maxxing.Services;

/// <summary>用备份口令（PBKDF2 + AES-256-GCM）加密备份里的 AI 凭据，跨电脑迁移也能安全恢复。</summary>
internal static class PasswordCrypto
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MXENC1");
    private const int SaltLen = 16, NonceLen = 12, TagLen = 16, KeyLen = 32;
    private const int Iterations = 200_000;

    public static byte[] Encrypt(byte[] plaintext, string password)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("备份口令不能为空");
        byte[] salt = RandomNumberGenerator.GetBytes(SaltLen);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceLen);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, KeyLen);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[TagLen];
        using (var aes = new AesGcm(key, TagLen))
            aes.Encrypt(nonce, plaintext, cipher, tag);

        using var ms = new MemoryStream();
        ms.Write(Magic, 0, Magic.Length);
        ms.Write(salt, 0, SaltLen);
        ms.Write(nonce, 0, NonceLen);
        ms.Write(tag, 0, TagLen);
        ms.Write(cipher, 0, cipher.Length);
        return ms.ToArray();
    }

    public static byte[]? TryDecrypt(byte[] blob, string password)
    {
        try
        {
            if (string.IsNullOrEmpty(password) || blob.Length < Magic.Length + SaltLen + NonceLen + TagLen) return null;
            for (int i = 0; i < Magic.Length; i++) if (blob[i] != Magic[i]) return null;
            int pos = Magic.Length;
            byte[] salt = blob.AsSpan(pos, SaltLen).ToArray(); pos += SaltLen;
            byte[] nonce = blob.AsSpan(pos, NonceLen).ToArray(); pos += NonceLen;
            byte[] tag = blob.AsSpan(pos, TagLen).ToArray(); pos += TagLen;
            int cipherLen = blob.Length - pos;
            byte[] plain = new byte[cipherLen];
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, KeyLen);
            using (var aes = new AesGcm(key, TagLen))
                aes.Decrypt(nonce, blob.AsSpan(pos, cipherLen), tag, plain);
            return plain;
        }
        catch { return null; }
    }
}