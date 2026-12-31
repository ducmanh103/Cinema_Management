using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using Microsoft.Extensions.Options;

namespace CinemaManagement.Services
{
    public class VnPayService : IVnPayService
    {
        private const string SandboxUrl = "https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html";
        private readonly string? _tmnCode;
        private readonly string? _hashSecret;
        private readonly string _baseUrl;
        private readonly IConfiguration _config;
        private readonly BookingOptions _bookingOptions;

        public VnPayService(IConfiguration config, IOptions<BookingOptions>? bookingOptions = null)
        {
            _config = config;
            _tmnCode = GetConfigValue("VnPay:TmnCode", "VNPAY_TMN_CODE");
            _hashSecret = GetConfigValue("VnPay:HashSecret", "VNPAY_HASH_SECRET");
            _baseUrl = GetConfigValue("VnPay:BaseUrl", "VNPAY_URL") ?? SandboxUrl;
            _bookingOptions = bookingOptions?.Value ?? new BookingOptions();
        }

        private string? GetConfigValue(string key, string? envName = null)
        {
            var val = _config[key];
            if (string.IsNullOrWhiteSpace(val) && !string.IsNullOrEmpty(envName))
                val = _config[envName];
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        private bool HasCredentials => _tmnCode is { Length: 8 } && _tmnCode.All(char.IsAsciiLetterOrDigit)
            && _hashSecret != null && !_hashSecret.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase);

        public void EnsureConfigured()
        {
            if (!HasCredentials || !Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Cổng thanh toán VNPay tạm thời chưa sẵn sàng. Vui lòng thử lại sau.");
        }

        public string CreatePaymentUrl(HttpContext context, VnPaymentRequestModel model)
        {
            EnsureConfigured();
            var version    = GetConfigValue("VnPay:Version")    ?? VnPayLibrary.VERSION;
            var command    = GetConfigValue("VnPay:Command")    ?? "pay";
            var currCode   = GetConfigValue("VnPay:CurrCode")   ?? "VND";
            var locale     = GetConfigValue("VnPay:Locale")     ?? "vn";
            var bankCode   = GetConfigValue("VnPay:BankCode")   ?? string.Empty;

            var returnUrl  = GetConfigValue("VnPay:ReturnUrl", "VNPAY_RETURN_URL");
            if (string.IsNullOrWhiteSpace(returnUrl))
                returnUrl = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}/Payment/VnpayReturn";

            // VNPay yêu cầu thời gian theo múi giờ GMT+7 (yyyyMMddHHmmss)
            var vnNow = VietnamTime.Now;
            var createDate = model.CreatedDate.ToVietnamTime();
            if (createDate == default) createDate = vnNow;

            var pay = new VnPayLibrary();

            pay.AddRequestData("vnp_Version",   version);
            pay.AddRequestData("vnp_Command",   command);
            pay.AddRequestData("vnp_TmnCode",   _tmnCode!);
            pay.AddRequestData("vnp_Amount",    ((long)(model.Amount * 100M)).ToString());
            pay.AddRequestData("vnp_CreateDate", createDate.ToString("yyyyMMddHHmmss"));
            pay.AddRequestData("vnp_CurrCode",  currCode);
            pay.AddRequestData("vnp_IpAddr",    VnPayLibrary.GetIpAddress(context));
            pay.AddRequestData("vnp_Locale",    locale);
            pay.AddRequestData("vnp_OrderInfo", string.IsNullOrWhiteSpace(model.OrderDescription)
                                                    ? $"Thanh toan ve CinemaHub {model.OrderId}"
                                                    : model.OrderDescription);
            pay.AddRequestData("vnp_OrderType", model.OrderType);
            pay.AddRequestData("vnp_ReturnUrl", returnUrl);

            string timestamp = vnNow.ToString("yyyyMMddHHmmss");
            pay.AddRequestData("vnp_TxnRef", $"{model.OrderId}_{timestamp}");

            int ttlMinutes = _bookingOptions.HoldTimeoutMinutes > 0 ? _bookingOptions.HoldTimeoutMinutes : 5;
            var expireDate = model.ExpireDate.HasValue
                ? model.ExpireDate.Value.ToVietnamTime()
                : createDate.AddMinutes(ttlMinutes);
            if (expireDate <= createDate)
                expireDate = createDate.AddMinutes(ttlMinutes);
            pay.AddRequestData("vnp_ExpireDate", expireDate.ToString("yyyyMMddHHmmss"));

            if (!string.IsNullOrWhiteSpace(bankCode))
                pay.AddRequestData("vnp_BankCode", bankCode);

            return pay.CreateRequestUrl(_baseUrl, _hashSecret!);
        }

        public VnPaymentResponseModel PaymentExecute(IQueryCollection collections)
        {
            if (!HasCredentials) return new VnPaymentResponseModel();

            var pay = new VnPayLibrary();
            foreach (var (key, value) in collections)
            {
                if (!string.IsNullOrEmpty(key) && key.StartsWith("vnp_"))
                    pay.AddResponseData(key, value.ToString());
            }

            var txnRef          = pay.GetResponseData("vnp_TxnRef");
            var vnpTransNo      = pay.GetResponseData("vnp_TransactionNo");
            var responseCode    = pay.GetResponseData("vnp_ResponseCode");
            var orderInfo       = pay.GetResponseData("vnp_OrderInfo");
            var amountRaw       = pay.GetResponseData("vnp_Amount");
            var vnpSecureHash   = collections.FirstOrDefault(p => p.Key == "vnp_SecureHash").Value.ToString();

            string orderId = txnRef;
            if (txnRef.Contains('_'))
                orderId = txnRef.Split('_')[0];
            else if (txnRef.Length > 6 && txnRef.All(char.IsDigit))
                orderId = txnRef.Substring(0, txnRef.Length - 6);

            decimal amount = 0;
            if (long.TryParse(amountRaw, out var raw)) amount = raw / 100M;

            bool isValid = pay.GetResponseData("vnp_TmnCode") == _tmnCode
                && !string.IsNullOrEmpty(vnpSecureHash) && pay.ValidateSignature(vnpSecureHash, _hashSecret!);
            if (!isValid)
            {
                return new VnPaymentResponseModel
                {
                    IsValidSignature  = false,
                    Success           = false,
                    OrderId           = orderId,
                    Amount            = amount,
                    VnPayResponseCode = responseCode
                };
            }

            return new VnPaymentResponseModel
            {
                IsValidSignature  = true,
                Success           = responseCode == "00",
                PaymentMethod     = "VnPay",
                OrderDescription  = orderInfo,
                OrderId           = orderId,
                TransactionId     = vnpTransNo,
                Token             = vnpSecureHash,
                VnPayResponseCode = responseCode,
                Amount            = amount
            };
        }
    }
}
