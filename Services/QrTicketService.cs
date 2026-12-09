using System;
using System.Security.Cryptography;
using System.Text;
using CinemaManagement.Helpers;
using Microsoft.Extensions.Configuration;

namespace CinemaManagement.Services
{
    public class QrTicketService : IQrTicketService
    {
        private const string LegacyDefaultSecret = "CinemaHub_Default_QR_HMAC_Key_Change_In_Prod_2026!"; // gitleaks:allow
        private readonly byte[] _secretKeyBytes;

        public bool IsUsingDefaultSecret { get; }

        public QrTicketService(IConfiguration configuration)
        {
            string? configuredSecret = null;
            foreach (var candidate in new[]
            {
                configuration["Security:QrSecret"],
                Environment.GetEnvironmentVariable("QR_HMAC_SECRET"),
                configuration["Security:PiiMasterKey"],
                Environment.GetEnvironmentVariable("PII_MASTER_KEY")
            })
            {
                if (!string.IsNullOrWhiteSpace(candidate) && !candidate.Trim().StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase))
                {
                    configuredSecret = candidate.Trim();
                    break;
                }
            }

            IsUsingDefaultSecret = string.IsNullOrWhiteSpace(configuredSecret);
            var rawSecret = IsUsingDefaultSecret ? LegacyDefaultSecret : configuredSecret!;
            _secretKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawSecret));
        }

        public string GenerateBookingCode()
        {
            var datePart = VietnamTime.Now.ToString("yyMMdd");
            var randBytes = RandomNumberGenerator.GetBytes(3);
            var hexPart = Convert.ToHexString(randBytes);
            return $"CH-{datePart}-{hexPart}";
        }

        public string ComputeSignature(string bookingCode)
        {
            using var hmac = new HMACSHA256(_secretKeyBytes);
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(bookingCode.Trim().ToUpperInvariant()));
            // 12 byte = 24 ký tự hex (vừa gọn cho QR Version 2-3, vừa đủ chống giả mạo)
            return Convert.ToHexString(hash.AsSpan(0, 12));
        }

        public string BuildQrPayload(string bookingCode, string signature)
        {
            return $"CH1|{bookingCode}|{signature}";
        }

        public bool VerifyQrPayload(string rawInput, out string bookingCode)
        {
            bookingCode = string.Empty;
            if (string.IsNullOrWhiteSpace(rawInput))
                return false;

            var trimmed = rawInput.Trim();
            if (trimmed.StartsWith("CH1|", StringComparison.OrdinalIgnoreCase))
            {
                var parts = trimmed.Split('|', StringSplitOptions.TrimEntries);
                if (parts.Length != 3 || string.IsNullOrWhiteSpace(parts[1]) || string.IsNullOrWhiteSpace(parts[2]))
                    return false;

                var expectedSig = ComputeSignature(parts[1]);
                var providedBytes = Encoding.UTF8.GetBytes(parts[2].ToUpperInvariant());
                var expectedBytes = Encoding.UTF8.GetBytes(expectedSig.ToUpperInvariant());
                if (providedBytes.Length != expectedBytes.Length
                    || !CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes))
                {
                    return false;
                }

                bookingCode = parts[1].ToUpperInvariant();
                return true;
            }

            // Nhập tay mã vé dạng CH-261209-XXXXXX (cho phép nhân viên tra cứu trực tiếp tại quầy)
            bookingCode = trimmed.TrimStart('#').ToUpperInvariant();
            return bookingCode.StartsWith("CH-", StringComparison.OrdinalIgnoreCase) && bookingCode.Length >= 8;
        }

        public byte[] GenerateQrPngBytes(string payload, int pixelsPerModule = 8)
        {
            return PureQrCodeGenerator.GeneratePng(payload, pixelsPerModule);
        }
    }
}
