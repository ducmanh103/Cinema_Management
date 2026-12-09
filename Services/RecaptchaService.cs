using System.Text.Json;

namespace CinemaManagement.Services
{
    public interface IRecaptchaService
    {
        string? GetSiteKey();
        Task<(bool IsValid, string? ErrorMessage)> VerifyAsync(string? recaptchaResponse, string? remoteIp);
    }

    public class RecaptchaService : IRecaptchaService
    {
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpClientFactory;

        public RecaptchaService(IConfiguration config, IHttpClientFactory httpClientFactory)
        {
            _config = config;
            _httpClientFactory = httpClientFactory;
        }

        public string? GetSiteKey()
        {
            var val = _config["Recaptcha:SiteKey"];
            if (string.IsNullOrWhiteSpace(val))
                val = Environment.GetEnvironmentVariable("RECAPTCHA_SITE_KEY");
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        private string? GetSecretKey()
        {
            var val = _config["Recaptcha:SecretKey"];
            if (string.IsNullOrWhiteSpace(val))
                val = Environment.GetEnvironmentVariable("RECAPTCHA_SECRET_KEY");
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        public async Task<(bool IsValid, string? ErrorMessage)> VerifyAsync(string? recaptchaResponse, string? remoteIp)
        {
            var siteKey = GetSiteKey();
            var secretKey = GetSecretKey();

            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(secretKey))
            {
                return (false, "Hệ thống chưa cấu hình Google reCAPTCHA (thiếu RECAPTCHA_SITE_KEY / RECAPTCHA_SECRET_KEY).");
            }

            if (string.IsNullOrWhiteSpace(recaptchaResponse))
            {
                return (false, "Vui lòng tích chọn xác nhận 'Tôi không phải là người máy' (Google reCAPTCHA).");
            }

            try
            {
                var client = _httpClientFactory.CreateClient("GoogleRecaptcha");
                var formContent = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["secret"] = secretKey,
                    ["response"] = recaptchaResponse,
                    ["remoteip"] = remoteIp ?? string.Empty
                });

                var response = await client.PostAsync("https://www.google.com/recaptcha/api/siteverify", formContent);
                if (!response.IsSuccessStatusCode)
                {
                    return (false, "Không thể kết nối tới dịch vụ xác thực Google reCAPTCHA. Vui lòng thử lại.");
                }

                await using var stream = await response.Content.ReadAsStreamAsync();
                using var doc = await JsonDocument.ParseAsync(stream);
                if (doc.RootElement.TryGetProperty("success", out var successProp) && successProp.GetBoolean())
                {
                    return (true, null);
                }

                return (false, "Xác thực Google reCAPTCHA không hợp lệ hoặc đã hết hạn. Vui lòng tích chọn lại.");
            }
            catch
            {
                return (false, "Lỗi xác thực Google reCAPTCHA. Vui lòng thử lại.");
            }
        }
    }
}
