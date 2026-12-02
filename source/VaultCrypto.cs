using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PocketNotes
{
    internal static class VaultCrypto
    {
        internal const int KeySize = 64;
        private const int IvSize = 16, TagSize = 32;
        internal const int OverheadLimit = IvSize + TagSize + 16;
        private const int Rounds = 600000;

        internal static byte[] Random(int size)
        {
            var value = new byte[size];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(value);
            return value;
        }

        internal static void Wipe(byte[] value)
        {
            if (value != null) Array.Clear(value, 0, value.Length);
        }

        internal static byte[] Derive(string secret, byte[] salt)
        {
            byte[] input = Encoding.UTF8.GetBytes(secret), seed = null;
            try
            {
                using (var derive = new Rfc2898DeriveBytes(input, salt, Rounds, HashAlgorithmName.SHA256))
                    seed = derive.GetBytes(32);
                using (var expand = new HMACSHA512(seed))
                    return expand.ComputeHash(Encoding.ASCII.GetBytes("PocketNotes private vault key v1"));
            }
            finally { Wipe(input); Wipe(seed); }
        }

        private static byte[] KeyHalf(byte[] key, int offset)
        {
            var part = new byte[32];
            Buffer.BlockCopy(key, offset, part, 0, part.Length);
            return part;
        }

        private static byte[] Tag(byte[] key, string purpose, byte[] bytes, int count)
        {
            var authKey = KeyHalf(key, 32);
            try
            {
                using (var mac = new HMACSHA256(authKey))
                {
                    var context = Encoding.UTF8.GetBytes("PocketNotes vault v1\0" + purpose + "\0");
                    mac.TransformBlock(context, 0, context.Length, null, 0);
                    mac.TransformBlock(bytes, 0, count, null, 0);
                    mac.TransformFinalBlock(new byte[0], 0, 0);
                    return mac.Hash;
                }
            }
            finally { Wipe(authKey); }
        }

        internal static byte[] Seal(byte[] key, string purpose, byte[] data)
        {
            var cipherKey = KeyHalf(key, 0);
            try
            {
                using (var aes = Aes.Create())
                {
                    aes.Key = cipherKey;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.GenerateIV();
                    var iv = aes.IV;
                    using (var encrypt = aes.CreateEncryptor())
                    {
                        var ciphertext = encrypt.TransformFinalBlock(data, 0, data.Length);
                        var result = new byte[IvSize + ciphertext.Length + TagSize];
                        Buffer.BlockCopy(iv, 0, result, 0, IvSize);
                        Buffer.BlockCopy(ciphertext, 0, result, IvSize, ciphertext.Length);
                        Buffer.BlockCopy(Tag(key, purpose, result, IvSize + ciphertext.Length), 0, result, IvSize + ciphertext.Length, TagSize);
                        return result;
                    }
                }
            }
            finally { Wipe(cipherKey); }
        }

        internal static byte[] Open(byte[] key, string purpose, byte[] bytes)
        {
            int length = bytes.Length - IvSize - TagSize;
            if (length <= 0 || length % 16 != 0) throw new CryptographicException();
            byte[] expected = Tag(key, purpose, bytes, IvSize + length);
            int different = 0;
            for (int i = 0; i < TagSize; i++) different |= expected[i] ^ bytes[IvSize + length + i];
            if (different != 0) throw new CryptographicException();

            var cipherKey = KeyHalf(key, 0);
            try
            {
                using (var aes = Aes.Create())
                {
                    aes.Key = cipherKey;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    var iv = new byte[IvSize];
                    Buffer.BlockCopy(bytes, 0, iv, 0, iv.Length);
                    aes.IV = iv;
                    using (var decrypt = aes.CreateDecryptor()) return decrypt.TransformFinalBlock(bytes, IvSize, length);
                }
            }
            finally { Wipe(cipherKey); }
        }
    }

    internal sealed class VaultKeyFile
    {
        private const string Format = "PocketNotes-private-1";
        private const int SaltSize = 16;
        private const int WrappedSize = VaultCrypto.KeySize + VaultCrypto.OverheadLimit;

        private byte[] passwordSalt, recoverySalt, passwordKey, recoveryKey;

        internal static string NewRecoveryCode()
        {
            byte[] random = VaultCrypto.Random(16);
            try
            {
                string hex = BitConverter.ToString(random).Replace("-", "");
                return hex.Substring(0, 8) + "-" + hex.Substring(8, 8) + "-" + hex.Substring(16, 8) + "-" + hex.Substring(24, 8);
            }
            finally { VaultCrypto.Wipe(random); }
        }

        private static string NormalizeRecoveryCode(string value)
        {
            string compact = value.Trim().Replace("-", "").Replace(" ", "").ToUpperInvariant();
            if (compact.Length != 32) throw new CryptographicException();
            foreach (char c in compact)
                if (!(c >= '0' && c <= '9') && !(c >= 'A' && c <= 'F')) throw new CryptographicException();
            return compact;
        }

        internal static void ValidatePassword(string password)
        {
            if (password.Length < 10 || password.Length > 256 || String.IsNullOrWhiteSpace(password))
                throw new ArgumentException(Ui.Format("密码需为 10 到 256 个字符。可以用一句好记的话。",
                    "Use 10 to 256 characters. A memorable passphrase works."));
        }

        private static byte[] Wrap(byte[] master, string secret, byte[] salt, string purpose)
        {
            byte[] key = VaultCrypto.Derive(secret, salt);
            try { return VaultCrypto.Seal(key, purpose, master); }
            finally { VaultCrypto.Wipe(key); }
        }

        internal static VaultKeyFile Create(byte[] master, string password, string recovery)
        {
            var result = new VaultKeyFile { recoverySalt = VaultCrypto.Random(SaltSize) };
            result.recoveryKey = Wrap(master, NormalizeRecoveryCode(recovery), result.recoverySalt, "recovery");
            result.SetPassword(master, password);
            return result;
        }

        internal void SetPassword(byte[] master, string password)
        {
            ValidatePassword(password);
            passwordSalt = VaultCrypto.Random(SaltSize);
            passwordKey = Wrap(master, password, passwordSalt, "password");
        }

        internal byte[] Unlock(string secret, bool recovery)
        {
            if (secret.Length > 256) throw new CryptographicException();
            byte[] key = VaultCrypto.Derive(recovery ? NormalizeRecoveryCode(secret) : secret, recovery ? recoverySalt : passwordSalt);
            try { return VaultCrypto.Open(key, recovery ? "recovery" : "password", recovery ? recoveryKey : passwordKey); }
            finally { VaultCrypto.Wipe(key); }
        }

        internal static VaultKeyFile Read(string path)
        {
            using (var file = File.OpenRead(path))
            using (var reader = new BinaryReader(file))
            {
                if (file.Length > 512 || reader.ReadString() != Format) throw new InvalidDataException();
                var header = new VaultKeyFile { passwordSalt = reader.ReadBytes(SaltSize), recoverySalt = reader.ReadBytes(SaltSize),
                    passwordKey = reader.ReadBytes(WrappedSize), recoveryKey = reader.ReadBytes(WrappedSize) };
                if (header.passwordSalt.Length != SaltSize || header.recoverySalt.Length != SaltSize
                    || header.passwordKey.Length != WrappedSize || header.recoveryKey.Length != WrappedSize || file.Position != file.Length)
                    throw new InvalidDataException();
                return header;
            }
        }

        internal void Save(string path)
        {
            AtomicFile.Write(path, temp => {
                using (var file = File.Create(temp))
                using (var writer = new BinaryWriter(file))
                {
                    writer.Write(Format);
                    writer.Write(passwordSalt);
                    writer.Write(recoverySalt);
                    writer.Write(passwordKey);
                    writer.Write(recoveryKey);
                    writer.Flush();
                    file.Flush(true);
                }
            });
        }
    }
}
