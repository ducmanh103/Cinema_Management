namespace CinemaManagement.Helpers
{
    /// <summary>
    /// Presentation helpers for public movie pages.
    /// </summary>
    public static class MovieDisplayHelper
    {
        // The original seed used No Way Home artwork for Across the Spider-Verse.
        // Match only the known files (including Cloudinary copies), never a later admin upload.
        public static string? Artwork(string? url, bool banner = false)
        {
            if (url is "/img/movies/spiderman.jpg" or "/img/movies/spiderman-banner.jpg"
                || url?.Contains("/cinemahub/movies/0d81428431ed4bd44bdade4b79b3860cde0fd8b8f6f706778e095835b076eef0.", StringComparison.OrdinalIgnoreCase) == true
                || url?.Contains("/cinemahub/movies/ee217e5aef572107a31c6698a041086eaa9a95c6caa298fb2e91afb38a5405ff.", StringComparison.OrdinalIgnoreCase) == true)
                return banner ? "/img/movies/across-spiderverse-banner.jpg" : "/img/movies/across-spiderverse.jpg";
            return url;
        }

        public static string GetAgeBadgeDescByRating(string? age) => age?.ToUpperInvariant() switch
        {
            "T18" => "Dành cho khán giả từ 18 tuổi",
            "T16" => "Dành cho khán giả từ 16 tuổi",
            "T13" => "Dành cho khán giả từ 13 tuổi",
            "K" => "Khán giả dưới 13 tuổi cần đi cùng cha mẹ hoặc người giám hộ",
            "P" => "Phù hợp với mọi lứa tuổi",
            _ => "Vui lòng kiểm tra phân loại tuổi tại rạp"
        };

        /// <summary>
        /// Chuẩn hóa URL YouTube bất kỳ (watch?v=, youtu.be/, embed/) thành URL embed chuẩn.
        /// </summary>
        public static string NormalizeYouTubeEmbedUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return string.Empty;

            url = url.Trim();

            // Nếu đã là link embed chuẩn
            var embedMatch = System.Text.RegularExpressions.Regex.Match(url, @"youtube\.com/embed/([a-zA-Z0-9_-]{11})");
            if (embedMatch.Success)
                return $"https://www.youtube.com/embed/{embedMatch.Groups[1].Value}";

            // Dạng rút gọn: youtu.be/VIDEO_ID
            var shortMatch = System.Text.RegularExpressions.Regex.Match(url, @"youtu\.be/([a-zA-Z0-9_-]{11})");
            if (shortMatch.Success)
                return $"https://www.youtube.com/embed/{shortMatch.Groups[1].Value}";

            // Dạng chuẩn: youtube.com/watch?v=VIDEO_ID
            var watchMatch = System.Text.RegularExpressions.Regex.Match(url, @"[?&]v=([a-zA-Z0-9_-]{11})");
            if (watchMatch.Success)
                return $"https://www.youtube.com/embed/{watchMatch.Groups[1].Value}";

            return url;
        }

    }
}
