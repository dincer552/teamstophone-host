using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TeamToPhone
{
    /// <summary>
    /// Shared TeamToPhone v1 content protection.
    /// Transport TLS protects each connection; this envelope keeps message data opaque to the Relay.
    /// </summary>
    public static class RelayCrypto
    {
        public static string Base64UrlEncode(byte[] value)
        {
            return Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static byte[] Base64UrlDecode(string value)
        {
            string s = (value ?? "").Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
                case 1: throw new FormatException("Invalid base64url value.");
            }
            return Convert.FromBase64String(s);
        }

        public static string NewSecret()
        {
            byte[] bytes = new byte[32];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
                rng.GetBytes(bytes);
            return Base64UrlEncode(bytes);
        }

        public static string CreateProof(string secret, string value)
        {
            byte[] key = Base64UrlDecode(secret);
            EnsureSecret(key);
            using (HMACSHA256 hmac = new HMACSHA256(key))
                return Base64UrlEncode(hmac.ComputeHash(Encoding.UTF8.GetBytes(value ?? "")));
        }

        public static bool VerifyProof(string secret, string value, string proof)
        {
            try
            {
                byte[] expected = Base64UrlDecode(CreateProof(secret, value));
                byte[] actual = Base64UrlDecode(proof);
                return FixedEquals(expected, actual);
            }
            catch { return false; }
        }

        public static string EncryptJson(string plaintext, string pairId, string deviceId, string secret)
        {
            byte[] secretBytes = Base64UrlDecode(secret);
            EnsureSecret(secretBytes);
            byte[] encKey, macKey;
            DeriveKeys(secretBytes, pairId, deviceId, out encKey, out macKey);
            byte[] iv = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
                rng.GetBytes(iv);

            byte[] clear = Encoding.UTF8.GetBytes(plaintext ?? "");
            byte[] cipher;
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (ICryptoTransform transform = aes.CreateEncryptor())
                    cipher = transform.TransformFinalBlock(clear, 0, clear.Length);
            }

            string ivText = Base64UrlEncode(iv);
            string dataText = Base64UrlEncode(cipher);
            string macInput = "TTP1\n" + pairId + "\n" + deviceId + "\n" + ivText + "\n" + dataText;
            byte[] mac;
            using (HMACSHA256 hmac = new HMACSHA256(macKey))
                mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(macInput));

            string result = "{\"v\":1,\"pairId\":" + HttpServer.JsonStr(pairId) +
                ",\"deviceId\":" + HttpServer.JsonStr(deviceId) +
                ",\"iv\":" + HttpServer.JsonStr(ivText) +
                ",\"data\":" + HttpServer.JsonStr(dataText) +
                ",\"mac\":" + HttpServer.JsonStr(Base64UrlEncode(mac)) + "}";

            Array.Clear(secretBytes, 0, secretBytes.Length);
            Array.Clear(encKey, 0, encKey.Length);
            Array.Clear(macKey, 0, macKey.Length);
            return result;
        }

        public static string DecryptJson(Dictionary<string, object> envelope, string pairId, string deviceId, string secret)
        {
            if (envelope == null) throw new InvalidDataException("Missing encrypted envelope.");
            if (Value(envelope, "v") != "1" ||
                Value(envelope, "pairId") != pairId ||
                Value(envelope, "deviceId") != deviceId)
                throw new CryptographicException("Envelope identity mismatch.");

            string ivText = Value(envelope, "iv");
            string dataText = Value(envelope, "data");
            string macText = Value(envelope, "mac");
            byte[] secretBytes = Base64UrlDecode(secret);
            byte[] encKey, macKey;
            DeriveKeys(secretBytes, pairId, deviceId, out encKey, out macKey);

            string macInput = "TTP1\n" + pairId + "\n" + deviceId + "\n" + ivText + "\n" + dataText;
            byte[] expected;
            using (HMACSHA256 hmac = new HMACSHA256(macKey))
                expected = hmac.ComputeHash(Encoding.UTF8.GetBytes(macInput));
            byte[] actual = Base64UrlDecode(macText);
            if (!FixedEquals(expected, actual))
                throw new CryptographicException("Envelope authentication failed.");

            byte[] iv = Base64UrlDecode(ivText);
            byte[] cipher = Base64UrlDecode(dataText);
            byte[] clear;
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (ICryptoTransform transform = aes.CreateDecryptor())
                    clear = transform.TransformFinalBlock(cipher, 0, cipher.Length);
            }

            Array.Clear(secretBytes, 0, secretBytes.Length);
            Array.Clear(encKey, 0, encKey.Length);
            Array.Clear(macKey, 0, macKey.Length);
            return Encoding.UTF8.GetString(clear);
        }

        static void EnsureSecret(byte[] secret)
        {
            if (secret == null || secret.Length != 32)
                throw new CryptographicException("Pair secret must contain exactly 32 random bytes.");
        }

        static void DeriveKeys(byte[] secret, string pairId, string deviceId, out byte[] encKey, out byte[] macKey)
        {
            byte[] salt = Encoding.UTF8.GetBytes("TeamToPhone|E2E|v1|" + pairId + "|" + deviceId);
            byte[] info = Encoding.UTF8.GetBytes("AES-256-CBC+HMAC-SHA256");
            byte[] prk;
            using (HMACSHA256 extract = new HMACSHA256(salt))
                prk = extract.ComputeHash(secret);

            byte[] block1 = new byte[info.Length + 1];
            Buffer.BlockCopy(info, 0, block1, 0, info.Length);
            block1[block1.Length - 1] = 1;
            byte[] first;
            using (HMACSHA256 expand = new HMACSHA256(prk))
                first = expand.ComputeHash(block1);

            byte[] block2 = new byte[first.Length + info.Length + 1];
            Buffer.BlockCopy(first, 0, block2, 0, first.Length);
            Buffer.BlockCopy(info, 0, block2, first.Length, info.Length);
            block2[block2.Length - 1] = 2;
            byte[] second;
            using (HMACSHA256 expand = new HMACSHA256(prk))
                second = expand.ComputeHash(block2);

            encKey = first;
            macKey = second;
            Array.Clear(prk, 0, prk.Length);
        }

        static bool FixedEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        static string Value(Dictionary<string, object> item, string key)
        {
            object value;
            if (!item.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}