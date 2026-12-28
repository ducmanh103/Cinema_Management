using System.Security.Cryptography;
using CinemaManagement.Services;
using Microsoft.EntityFrameworkCore;

namespace CinemaManagement.Data;

internal static class MovieImageMigration
{
    // Chỉ chạy bằng CLI. Giữ file gốc để có thể quay lại bản phát hành trước.
    internal static async Task RunAsync(WebApplication app)
    {
        if (string.IsNullOrWhiteSpace(app.Configuration["CLOUDINARY_URL"]))
            throw new InvalidOperationException("Chưa cấu hình Cloudinary.");

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
        using var client = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("Cloudinary");
        var originals = await db.Movies.Select(m => new { m.MovieId, m.PosterUrl, m.BannerUrl }).ToListAsync();
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var movie in originals)
        {
            await CopyImageAsync(movie.PosterUrl);
            await CopyImageAsync(movie.BannerUrl, movie.PosterUrl);
        }

        async Task CopyImageAsync(string? path, string? poster = null)
        {
            if (path == null || replacements.ContainsKey(path)) return;
            if (!path.StartsWith("/uploads/movies/", StringComparison.Ordinal) &&
                !path.StartsWith("/img/movies/", StringComparison.Ordinal)) return;
            var name = Path.GetFileName(path);
            if (name.Contains('\\') || (path != "/uploads/movies/" + name && path != "/img/movies/" + name))
                throw new InvalidDataException("Đường dẫn ảnh phim không hợp lệ.");
            var file = Path.Combine(app.Environment.WebRootPath, path.TrimStart('/'));
            // Một số phim mẫu chỉ có poster. Chỉ dùng ảnh thay thế của đúng phim đó.
            if (!File.Exists(file) && path.StartsWith("/img/movies/", StringComparison.Ordinal) &&
                poster != null && replacements.TryGetValue(poster, out var uploadedPoster))
            {
                replacements.Add(path, uploadedPoster);
                return;
            }
            await using var stream = File.OpenRead(file);
            // Ảnh đi kèm các bản phát hành cũ có thể mang đuôi .jpg dù nội dung là WebP, PNG hoặc AVIF.
            var extension = FileStorageService.DetectImageExtension(stream) ?? throw new InvalidDataException($"Ảnh không hợp lệ: {name}");
            var upload = new FormFile(stream, 0, stream.Length, "image", "movie" + extension);
            var url = await storage.SaveFileAsync(upload) ?? throw new InvalidOperationException("Không thể lưu ảnh phim.");
            // Cloudinary có thể tự nén ảnh hiển thị. Kiểm tra bản gốc, giữ URL tối ưu cho website.
            var originalUrl = url.Replace("/image/upload/", "/image/upload/fl_original/", StringComparison.Ordinal);
            await using var cdn = await client.GetStreamAsync(originalUrl);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(cdn)).ToLowerInvariant();
            if (!url.Contains($"/cinemahub/movies/{hash}.", StringComparison.Ordinal))
                throw new InvalidDataException("Nội dung trên CDN chưa khớp với ảnh gốc.");
            using var delivery = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            delivery.EnsureSuccessStatusCode();
            if (delivery.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
                throw new InvalidDataException("CDN không trả về ảnh hiển thị.");
            replacements.Add(path, url);
        }

        // Chỉ ghi sau khi kiểm chứng toàn bộ ảnh. Hủy giao dịch nếu quản trị viên vừa sửa ảnh.
        string? Replace(string? url) => url != null && replacements.TryGetValue(url, out var updated) ? updated : url;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            foreach (var movie in originals)
            {
                var poster = Replace(movie.PosterUrl);
                var banner = Replace(movie.BannerUrl);
                if (poster == movie.PosterUrl && banner == movie.BannerUrl) continue;
                var rows = await db.Movies
                    .Where(m => m.MovieId == movie.MovieId && m.PosterUrl == movie.PosterUrl && m.BannerUrl == movie.BannerUrl)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.PosterUrl, poster).SetProperty(m => m.BannerUrl, banner));
                if (rows != 1) throw new DbUpdateConcurrencyException("Ảnh phim vừa thay đổi. Hãy chạy lại.");
            }
            await tx.CommitAsync();
        });
        Console.WriteLine($"Movie image URLs migrated: {replacements.Count}");
    }
}
