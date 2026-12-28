using Microsoft.AspNetCore.Http;

namespace CinemaManagement.Services
{
    public interface IFileStorageService
    {
        /// <summary>
        /// Lưu ảnh đã kiểm tra và trả về URL Cloudinary hoặc đường dẫn /uploads/.
        /// </summary>
        Task<string?> SaveFileAsync(IFormFile? file, string subFolder = "movies");

        /// <summary>
        /// Tải ảnh từ URL và lưu theo cấu hình giống ảnh tải lên.
        /// </summary>
        Task<string?> DownloadAndSaveRemoteImageAsync(string imageUrl, string subFolder = "movies");

        /// <summary>
        /// Chỉ xóa tệp cục bộ trong uploads. Ảnh Cloudinary có thể được nhiều phim dùng chung.
        /// </summary>
        bool DeleteFile(string? relativePath);

        /// <summary>
        /// Kiểm tra nhanh URL có phải định dạng hợp lệ không.
        /// </summary>
        bool IsValidImageUrl(string? url);
    }
}

