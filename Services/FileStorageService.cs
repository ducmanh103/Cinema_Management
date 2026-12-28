using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CinemaManagement.Services
{
    public class FileStorageService : IFileStorageService
    {
        // Loại bỏ hoàn toàn .svg (nguy cơ Stored XSS) và .jfif
        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif"
        };

        private static readonly HashSet<string> BlockedHostnames = new(StringComparer.OrdinalIgnoreCase)
        {
            "localhost", "127.0.0.1", "::1", "postgres_db", "cinemahub_postgres",
            "web_app", "cinemahub_web", "nginx", "cinemahub_nginx"
        };

        private const long MaxFileSizeBytes = 15 * 1024 * 1024; // 15 MB

        private readonly IWebHostEnvironment _env;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<FileStorageService> _logger;
        private readonly string? _cloudinaryUrl;

        public FileStorageService(
            IWebHostEnvironment env,
            IHttpClientFactory httpClientFactory,
            ILogger<FileStorageService> logger,
            IConfiguration config)
        {
            _env = env;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _cloudinaryUrl = config["CLOUDINARY_URL"]?.Trim();
        }

        public async Task<string?> SaveFileAsync(IFormFile? file, string subFolder = "movies")
        {
            if (file == null || file.Length == 0) return null;

            if (file.Length > MaxFileSizeBytes)
            {
                throw new InvalidOperationException($"Kích thước tệp vượt quá giới hạn cho phép ({MaxFileSizeBytes / (1024 * 1024)}MB).");
            }

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension) || !AllowedExtensions.Contains(extension))
            {
                throw new InvalidOperationException($"Định dạng tệp không được hỗ trợ ({extension}). Chỉ chấp nhận: {string.Join(", ", AllowedExtensions)}.");
            }

            await using var input = file.OpenReadStream();
            return await StoreImageAsync(input, extension, subFolder);
        }

        private async Task<string> StoreImageAsync(Stream input, string extension, string subFolder)
        {
            if (!Regex.IsMatch(subFolder, @"\A[a-zA-Z0-9_-]+\z") || input.Length > MaxFileSizeBytes ||
                DetectImageExtension(input) != (extension == ".jpeg" ? ".jpg" : extension))
                throw new InvalidOperationException("Nội dung ảnh hoặc thư mục lưu trữ không hợp lệ.");

            if (subFolder == "movies" && !string.IsNullOrEmpty(_cloudinaryUrl))
                return await UploadMovieImageAsync(input, extension);

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var directory = Directory.CreateDirectory(Path.Combine(webRoot, "uploads", subFolder));
            var name = $"{Guid.NewGuid():N}{extension}";
            await using var output = new FileStream(Path.Combine(directory.FullName, name), FileMode.CreateNew, FileAccess.Write);
            await input.CopyToAsync(output);
            return $"/uploads/{subFolder}/{name}";
        }

        private async Task<string> UploadMovieImageAsync(Stream input, string extension)
        {
            if (!Uri.TryCreate(_cloudinaryUrl, UriKind.Absolute, out var config) || config.Scheme != "cloudinary" ||
                !Regex.IsMatch(config.Host, @"\A[a-z0-9_-]+\z") ||
                config.UserInfo.Split(':', 2) is not [ { Length: > 0 } apiKey, { Length: > 0 } secret ])
                throw new InvalidOperationException("Cấu hình Cloudinary không hợp lệ.");

            // Cùng nội dung dùng lại một ảnh, kể cả khi chạy lại lệnh chuyển dữ liệu.
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(input)).ToLowerInvariant();
            input.Position = 0;
            var publicId = $"cinemahub/movies/{hash}";
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var signed = $"overwrite=false&public_id={publicId}&timestamp={timestamp}{Uri.UnescapeDataString(secret)}";
            var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
            using var form = new MultipartFormDataContent
            {
                { new StringContent(apiKey), "api_key" },
                { new StringContent(timestamp), "timestamp" },
                { new StringContent(publicId), "public_id" },
                { new StringContent("false"), "overwrite" },
                { new StringContent(signature), "signature" },
                { new StreamContent(input), "file", $"movie{extension}" }
            };
            using var client = _httpClientFactory.CreateClient("Cloudinary");
            using var response = await client.PostAsync($"https://api.cloudinary.com/v1_1/{config.Host}/image/upload", form);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Không thể tải ảnh lên Cloudinary (HTTP {(int)response.StatusCode}).");

            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            var url = json.RootElement.GetProperty("secure_url").GetString();
            if (url == null || !Regex.IsMatch(url,
                $@"\Ahttps://res\.cloudinary\.com/{config.Host}/image/upload/v[0-9]+/{publicId}\.(jpg|jpeg|png|webp|gif|avif)\z"))
                throw new InvalidOperationException("Cloudinary trả về URL ảnh không hợp lệ.");
            return url;
        }

        public async Task<string?> DownloadAndSaveRemoteImageAsync(string imageUrl, string subFolder = "movies")
        {
            if (string.IsNullOrWhiteSpace(imageUrl)) return null;

            if (!Uri.TryCreate(imageUrl.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                _logger.LogWarning("URL hình ảnh không hợp lệ: {Url}", imageUrl);
                return null;
            }

            // 1. Chống SSRF: Chỉ cho phép cổng chuẩn 80 hoặc 443
            if (uri.Port != 80 && uri.Port != 443)
            {
                _logger.LogWarning("SSRF Blocked: URL sử dụng cổng không chuẩn ({Port}): {Url}", uri.Port, imageUrl);
                return null;
            }

            // 2. Chống SSRF: Chặn các hostname nội bộ và resolve DNS kiểm tra IP riêng tư
            if (BlockedHostnames.Contains(uri.DnsSafeHost))
            {
                _logger.LogWarning("SSRF Blocked: Hostname nội bộ bị chặn: {Host}", uri.DnsSafeHost);
                return null;
            }

            try
            {
                var hostAddresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost);
                if (hostAddresses.Length == 0)
                {
                    _logger.LogWarning("Không thể phân giải tên miền: {Host}", uri.DnsSafeHost);
                    return null;
                }

                foreach (var ip in hostAddresses)
                {
                    if (IsPrivateOrLocalIp(ip))
                    {
                        _logger.LogWarning("SSRF Blocked: Tên miền {Host} phân giải về địa chỉ IP nội bộ {Ip}", uri.DnsSafeHost, ip);
                        return null;
                    }
                }
            }
            catch (Exception dnsEx)
            {
                _logger.LogWarning(dnsEx, "Lỗi phân giải DNS cho URL: {Url}", imageUrl);
                return null;
            }

            try
            {
                // Sử dụng HttpClientHandler riêng với AllowAutoRedirect = false để chặn SSRF qua Redirect 302 về nội bộ
                using var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    ConnectTimeout = TimeSpan.FromSeconds(10)
                };
                using var client = new HttpClient(handler)
                {
                    Timeout = TimeSpan.FromSeconds(20)
                };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("CinemaHub-MediaDownloader/1.0 (Windows NT 10.0; Win64; x64)");

                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Không thể tải ảnh từ URL {Url}. HTTP StatusCode: {Code}", imageUrl, response.StatusCode);
                    return null;
                }

                var contentType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
                var extension = GetExtensionFromContentTypeOrUrl(contentType, uri.AbsolutePath);

                if (!AllowedExtensions.Contains(extension))
                {
                    _logger.LogWarning("Nội dung tải về không phải định dạng ảnh hợp lệ ({ContentType}) từ URL {Url}", contentType, imageUrl);
                    return null;
                }

                // Kiểm tra ảnh ngoài thư mục công khai, kể cả khi máy chủ không trả Content-Length.
                await using var fileStream = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
                await using var remoteStream = await response.Content.ReadAsStreamAsync();
                var buffer = new byte[81920];
                int read;
                while ((read = await remoteStream.ReadAsync(buffer)) > 0)
                {
                    if (fileStream.Position + read > MaxFileSizeBytes)
                        throw new InvalidOperationException("Ảnh từ xa vượt quá 15 MB.");
                    await fileStream.WriteAsync(buffer.AsMemory(0, read));
                }
                fileStream.Position = 0;
                return await StoreImageAsync(fileStream, extension, subFolder);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi tải ảnh từ xa từ URL: {Url}", imageUrl);
                return null;
            }
        }

        public bool DeleteFile(string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;

            // Chỉ cho phép xoá trong thư mục uploads để tránh xoá nhầm asset gốc của hệ thống (Path Traversal defense)
            if (!relativePath.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                var cleanPath = relativePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
                var fullPath = Path.Combine(webRoot, cleanPath);

                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                    _logger.LogInformation("Đã xóa tệp: {Path}", fullPath);
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể xóa tệp: {Path}", relativePath);
            }

            return false;
        }

        public bool IsValidImageUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (url.StartsWith("/") || url.StartsWith("~/")) return true; // Local path
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private static bool IsPrivateOrLocalIp(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return true;

            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();

            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                return ip.Equals(IPAddress.IPv6Loopback)
                       || ip.IsIPv6LinkLocal
                       || ip.IsIPv6SiteLocal
                       || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC; // ULA fc00::/7
            }

            var bytes = ip.GetAddressBytes();
            if (bytes[0] == 10) return true;                                // 10.0.0.0/8
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true; // 172.16.0.0/12
            if (bytes[0] == 192 && bytes[1] == 168) return true;             // 192.168.0.0/16
            if (bytes[0] == 127) return true;                               // 127.0.0.0/8
            if (bytes[0] == 169 && bytes[1] == 254) return true;             // 169.254.0.0/16 Link-Local
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true; // 100.64.0.0/10 CGNAT
            if (bytes[0] == 0) return true;                                 // 0.0.0.0/8

            return false;
        }

        internal static string? DetectImageExtension(Stream stream)
        {
            if (!stream.CanRead || !stream.CanSeek || stream.Length < 12) return null;
            var currentPosition = stream.Position;
            try
            {
                stream.Position = 0;
                Span<byte> header = stackalloc byte[12];
                stream.ReadExactly(header);
                if (header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return ".jpg";
                if (header.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return ".png";
                if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return ".gif";
                if (header.StartsWith("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8)) return ".webp";
                if (header[4..].SequenceEqual("ftypavif"u8)) return ".avif";
                return null;
            }
            finally
            {
                stream.Position = currentPosition;
            }
        }

        private static string GetExtensionFromContentTypeOrUrl(string contentType, string absolutePath)
        {
            if (!string.IsNullOrEmpty(contentType))
            {
                if (contentType.Contains("jpeg") || contentType.Contains("jpg")) return ".jpg";
                if (contentType.Contains("png")) return ".png";
                if (contentType.Contains("webp")) return ".webp";
                if (contentType.Contains("gif")) return ".gif";
                if (contentType == "image/avif") return ".avif";
            }

            var ext = Path.GetExtension(absolutePath)?.ToLowerInvariant();
            if (!string.IsNullOrEmpty(ext) && AllowedExtensions.Contains(ext))
            {
                return ext;
            }

            return ".jpg";
        }
    }
}
