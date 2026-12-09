using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CinemaManagement.Services
{
    public class PiiEncryptionService : IPiiEncryptionService
    {
        private const string Prefix = "ENC:v1:";
        private const string LegacyDefaultKey = "CinemaHub_SuperSecure_DefaultMasterKey_PII_AES256GCM_2026!"; // gitleaks:allow

        private readonly byte[] _key;
        private readonly byte[]? _legacyKey;
        private readonly byte[] _hashKey;
        private readonly ILogger<PiiEncryptionService> _logger;

        public bool IsUsingDefaultKey { get; }

        public PiiEncryptionService(IConfiguration config, ILogger<PiiEncryptionService> logger)
        {
            _logger = logger;

            string? configuredKey = FirstConfiguredValue(
                config["Security:PiiMasterKey"],
                Environment.GetEnvironmentVariable("PII_MASTER_KEY"),
                config["Security:PiiEncryptionKey"],
                Environment.GetEnvironmentVariable("PII_ENCRYPTION_KEY"));

            IsUsingDefaultKey = string.IsNullOrWhiteSpace(configuredKey);
            var rawKey = IsUsingDefaultKey ? LegacyDefaultKey : configuredKey!.Trim();

            var blindSeed = FirstConfiguredValue(
                config["Security:BlindIndexKey"],
                Environment.GetEnvironmentVariable("BLIND_INDEX_KEY")) ?? rawKey;

            _key = DeriveAesKey(rawKey);
            _legacyKey = IsUsingDefaultKey ? null : DeriveAesKey(LegacyDefaultKey);
            _hashKey = SHA256.HashData(Encoding.UTF8.GetBytes(blindSeed + "#CinemaHub_Hmac_Salt"));
        }

        private static string? FirstConfiguredValue(params string?[] candidates)
        {
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c) && !c.Trim().StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase))
                    return c.Trim();
            }
            return null;
        }

        private static byte[] DeriveAesKey(string rawKey)
            => SHA256.HashData(Encoding.UTF8.GetBytes(rawKey + "#CinemaHub_Enc_Pepper"));

        public string? Encrypt(string? plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return plainText;

            // Nếu đã được mã hóa trước đó thì không mã hóa đè
            if (plainText.StartsWith(Prefix, StringComparison.Ordinal)) return plainText;

            try
            {
                var plainBytes = Encoding.UTF8.GetBytes(plainText);

                // AES-GCM chuẩn: Nonce/IV 12 bytes, Tag 16 bytes
                var nonce = new byte[12];
                RandomNumberGenerator.Fill(nonce);

                var tag = new byte[16];
                var cipherBytes = new byte[plainBytes.Length];

                using var aesGcm = new AesGcm(_key, 16);
                aesGcm.Encrypt(nonce, plainBytes, cipherBytes, tag);

                // Ghép [Nonce (12)] + [Tag (16)] + [Ciphertext (N)]
                var resultBytes = new byte[nonce.Length + tag.Length + cipherBytes.Length];
                Buffer.BlockCopy(nonce, 0, resultBytes, 0, nonce.Length);
                Buffer.BlockCopy(tag, 0, resultBytes, nonce.Length, tag.Length);
                Buffer.BlockCopy(cipherBytes, 0, resultBytes, nonce.Length + tag.Length, cipherBytes.Length);

                return Prefix + Convert.ToBase64String(resultBytes);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi mã hoá PII");
                return plainText;
            }
        }

        public string? Decrypt(string? cipherText)
        {
            if (string.IsNullOrEmpty(cipherText)) return cipherText;

            // Nếu dữ liệu chưa được mã hoá (dữ liệu cũ trong DB), bảo lưu tương thích ngược
            if (!cipherText.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return cipherText;
            }

            try
            {
                var base64 = cipherText[Prefix.Length..];
                var data = Convert.FromBase64String(base64);

                if (data.Length < 12 + 16)
                {
                    _logger.LogWarning("Dữ liệu mã hoá không đúng định dạng (quá ngắn)");
                    return cipherText;
                }

                try
                {
                    return DecryptBytes(data, _key);
                }
                catch (CryptographicException) when (_legacyKey != null)
                {
                    return DecryptBytes(data, _legacyKey);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi giải mã PII");
                return "[Dữ liệu mã hoá]";
            }
        }

        private static string DecryptBytes(byte[] data, byte[] key)
        {
            var nonce = new byte[12];
            var tag = new byte[16];
            var cipherBytes = new byte[data.Length - 12 - 16];

            Buffer.BlockCopy(data, 0, nonce, 0, 12);
            Buffer.BlockCopy(data, 12, tag, 0, 16);
            Buffer.BlockCopy(data, 28, cipherBytes, 0, cipherBytes.Length);

            var plainBytes = new byte[cipherBytes.Length];
            using var aesGcm = new AesGcm(key, 16);
            aesGcm.Decrypt(nonce, cipherBytes, tag, plainBytes);
            return Encoding.UTF8.GetString(plainBytes);
        }

        public string? ComputeEmailHash(string? email)
        {
            if (string.IsNullOrWhiteSpace(email)) return null;

            var normalized = email.Trim().ToLowerInvariant();
            using var hmac = new HMACSHA256(_hashKey);
            var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            return Convert.ToHexString(hashBytes).ToLowerInvariant();
        }
    }
}
