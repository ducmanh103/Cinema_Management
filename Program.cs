using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using CinemaManagement.Data;
using CinemaManagement.Hubs;
using CinemaManagement.Models;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Serilog;

// ================================
// Serilog Bootstrap Logger
// ================================
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/cinemahub-.log",
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        fileSizeLimitBytes: 25_000_000)
    .CreateLogger();

static void LoadDotEnvIfPresent(string filePath)
{
    if (!File.Exists(filePath)) return;

    var keyMapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["GEMINI_API_KEY"] = "Gemini__ApiKey",
        ["GEMINI_MODEL"] = "Gemini__Model",
        ["VNPAY_TMN_CODE"] = "VnPay__TmnCode",
        ["VNPAY_HASH_SECRET"] = "VnPay__HashSecret",
        ["GOOGLE_CLIENT_ID"] = "Authentication__Google__ClientId",
        ["GOOGLE_CLIENT_SECRET"] = "Authentication__Google__ClientSecret",
        ["SMTP_HOST"] = "Smtp__Host",
        ["SMTP_PORT"] = "Smtp__Port",
        ["SMTP_USER"] = "Smtp__Username",
        ["SMTP_PASS"] = "Smtp__Password",
        ["SMTP_FROM"] = "Smtp__FromEmail",
        ["TELEGRAM_BOT_TOKEN"] = "Telegram__BotToken",
        ["TELEGRAM_ALERT_CHAT_ID"] = "Telegram__ChatId",
        ["RECAPTCHA_SITE_KEY"] = "Recaptcha__SiteKey",
        ["RECAPTCHA_SECRET_KEY"] = "Recaptcha__SecretKey",
        ["QR_HMAC_SECRET"] = "Security__QrSecret",
        ["PII_MASTER_KEY"] = "Security__PiiMasterKey",
        ["BLIND_INDEX_KEY"] = "Security__BlindIndexKey"
    };

    foreach (var rawLine in File.ReadAllLines(filePath))
    {
        var line = rawLine.Trim();
        if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;

        int eqIdx = line.IndexOf('=');
        if (eqIdx <= 0) continue;

        var key = line[..eqIdx].Trim();
        var value = line[(eqIdx + 1)..].Trim();
        if ((value.StartsWith('"') && value.EndsWith('"') && value.Length >= 2)
            || (value.StartsWith('\'') && value.EndsWith('\'') && value.Length >= 2))
        {
            value = value[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase))
            continue;

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        if (keyMapping.TryGetValue(key, out var mappedKey)
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(mappedKey)))
        {
            Environment.SetEnvironmentVariable(mappedKey, value);
        }
    }
}

try
{
    var currentDir = Directory.GetCurrentDirectory();
    LoadDotEnvIfPresent(Path.Combine(currentDir, ".env"));
    LoadDotEnvIfPresent(Path.Combine(currentDir, ".env.prod"));

    Log.Information("🎬 CinemaHub starting up (PostgreSQL TIMESTAMPTZ UTC mode)...");

    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();

    var startupModel = builder.Configuration["Gemini:Model"] ?? Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? "gemma-4-31b-it";
    var startupApiKey = builder.Configuration["Gemini:ApiKey"] ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");
    bool hasGeminiKey = !string.IsNullOrWhiteSpace(startupApiKey) && !startupApiKey.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase);
    Log.Information("ChatBot AI config: Model={Model}, ApiKeyConfigured={HasKey}", startupModel.Trim(), hasGeminiKey);

    // ================================
    // 1. MVC + API + Swagger + Antiforgery
    // ================================
    builder.Services.AddControllersWithViews(options =>
    {
        // Chống CSRF tự động cho toàn bộ ứng dụng (MVC + API Controllers)
        options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());
    });
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new() { Title = "Cinema Management API", Version = "v1" });
        c.AddSecurityDefinition("cookieAuth", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
            In = Microsoft.OpenApi.Models.ParameterLocation.Cookie,
            Name = ".CinemaHub.Auth"
        });
    });

    var cookieSecurePolicy = builder.Environment.IsProduction()
        ? CookieSecurePolicy.Always
        : CookieSecurePolicy.SameAsRequest;

    // Hardening Antiforgery Cookie
    builder.Services.AddAntiforgery(options =>
    {
        options.Cookie.Name = ".CinemaHub.Antiforgery";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = cookieSecurePolicy;
        options.HeaderName = "RequestVerificationToken";
    });

    // ================================
    // 2. MemoryCache, Distributed Cache & Secure Session
    // ================================
    builder.Services.AddMemoryCache();
    builder.Services.AddDistributedMemoryCache();
    builder.Services.AddSession(options =>
    {
        options.Cookie.Name = ".CinemaHub.Session";
        options.IdleTimeout = TimeSpan.FromMinutes(20);
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = cookieSecurePolicy;
    });

    // ================================
    // 3. HttpClientFactory (tránh cạn kiệt socket trên VPS 2GB)
    // ================================
    builder.Services.AddHttpClient("GeminiApi", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(45);
    });
    builder.Services.AddHttpClient("TelegramBot", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(10);
    });
    builder.Services.AddHttpClient("GoogleRecaptcha", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(10);
    });
    builder.Services.AddHttpClient("Cloudinary", client => client.Timeout = TimeSpan.FromSeconds(60))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

    // ================================
    // 4. Rate Limiting Policy (IP-first cho Anonymous, chống lách qua cookieless bot)
    // ================================
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, token) =>
        {
            var httpContext = context.HttpContext;
            var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "ip_unknown";
            var username = httpContext.User.Identity?.Name;
            var path = httpContext.Request.Path.Value ?? "/";

            httpContext.RequestServices
                .GetService<ISecurityAlertService>()?
                .RecordRateLimitRejection(path, ip, username);

            if (httpContext.Request.Path.StartsWithSegments("/api"))
            {
                httpContext.Response.ContentType = "application/json; charset=utf-8";
                await httpContext.Response.WriteAsync(
                    "{\"error\":\"Quá nhiều yêu cầu từ thiết bị của bạn. Vui lòng thử lại sau giây lát.\"}", token);
            }
            else
            {
                httpContext.Response.ContentType = "text/html; charset=utf-8";
                await httpContext.Response.WriteAsync(
                    "<h2 style='text-align:center;margin-top:50px;font-family:sans-serif;color:#e50914;'>Hệ thống phát hiện thao tác quá nhanh. Vui lòng chờ vài giây rồi tải lại trang!</h2>", token);
            }
        };

        // Ưu tiên UserId nếu đã đăng nhập; nếu ẩn danh thì bắt buộc dùng IP thật (không dùng Session.Id để tránh bot không giữ cookie)
        static string GetClientPartitionKey(HttpContext ctx, string prefix)
        {
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "ip_unknown";
            var userId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!string.IsNullOrEmpty(userId)) return $"{prefix}_user_{userId}_{ip}";
            return $"{prefix}_ip_{ip}";
        }

        bool isDev = builder.Environment.IsDevelopment();
        int globalPermit = isDev ? 1000 : 120;
        int authPermit = isDev ? 500 : 10;
        int chatPermit = isDev ? 500 : 15;
        int bookingPermit = isDev ? 500 : 10;

        // Toàn cục (Global): 120 requests / 10s (500 trong Development/Testing)
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            var key = GetClientPartitionKey(httpContext, "global");
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: key,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = globalPermit,
                    Window = TimeSpan.FromSeconds(10),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
        });

        // Policy riêng cho Auth (Login/Register/ForgotPassword): tối đa 10 requests / phút (500 trong Development)
        options.AddPolicy("AuthLimit", httpContext =>
        {
            var key = GetClientPartitionKey(httpContext, "auth");
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: key,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = authPermit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
        });

        // Policy riêng cho Chatbot Gemini API: 15 requests / phút (500 trong Development)
        options.AddPolicy("ChatBotLimit", httpContext =>
        {
            var key = GetClientPartitionKey(httpContext, "chat");
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: key,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = chatPermit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
        });

        // Policy riêng cho Booking/Thanh toán: 10 requests / 30s (500 trong Development)
        options.AddPolicy("BookingLimit", httpContext =>
        {
            var key = GetClientPartitionKey(httpContext, "booking");
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: key,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = bookingPermit,
                    Window = TimeSpan.FromSeconds(30),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
        });
    });

    // ================================
    // 5. Database (PostgreSQL + DbContextPool tối ưu RAM + DataProtection Keys)
    // ================================
    var rawConnStr = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Chưa cấu hình DefaultConnection.");

    // Tối ưu Connection Pool cho VPS 2 vCPU / 2 GB RAM
    if (!rawConnStr.Contains("Maximum Pool Size", StringComparison.OrdinalIgnoreCase))
    {
        rawConnStr = rawConnStr.TrimEnd(';') + ";Maximum Pool Size=20;Minimum Pool Size=2;Connection Idle Lifetime=60;";
    }

    // Khởi tạo dịch vụ mã hoá PII (AES-256-GCM) bảo vệ Email và FullName trong cơ sở dữ liệu
    builder.Services.AddSingleton<IPiiEncryptionService, PiiEncryptionService>();
    var piiBootstrapLogger = LoggerFactory.Create(b => b.AddConsole()).CreateLogger<PiiEncryptionService>();
    var piiInstance = new PiiEncryptionService(builder.Configuration, piiBootstrapLogger);
    CinemaManagement.Data.EncryptedStringConverter.EncryptionService = piiInstance;

    builder.Services.AddDbContextPool<CinemaDbContext>(options =>
        options.UseNpgsql(rawConnStr), poolSize: 64);

    var keysFolder = Path.Combine(builder.Environment.ContentRootPath, "dp_keys");
    Directory.CreateDirectory(keysFolder);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keysFolder))
        .SetDefaultKeyLifetime(TimeSpan.FromDays(90))
        .SetApplicationName("CinemaHub");

    // ================================
    // 6. Authentication (Cookie + SecurityStamp Validation + Google OAuth 2.0)
    // ================================
    var authBuilder = builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.Cookie.Name = ".CinemaHub.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = cookieSecurePolicy;
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;

        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
            if (context.Request.Path.StartsWithSegments("/Admin"))
            {
                var returnUrl = context.Request.Path + context.Request.QueryString;
                context.RedirectUri = "/Admin/Account/Login?returnUrl=" + Uri.EscapeDataString(returnUrl);
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };

        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };

        // Kiểm tra lại trạng thái tài khoản & SecurityStamp định kỳ (nhờ IMemoryCache không gây tải DB)
        options.Events.OnValidatePrincipal = async context =>
        {
            var userIdStr = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdStr) || !int.TryParse(userIdStr, out int userId))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var cache = context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
            var cacheKey = $"auth_stamp_{userId}";

            if (!cache.TryGetValue(cacheKey, out (string Status, string Stamp, string RoleName) dbState))
            {
                var db = context.HttpContext.RequestServices.GetRequiredService<CinemaDbContext>();
                var userInfo = await db.Users
                    .AsNoTracking()
                    .Where(u => u.UserId == userId)
                    .Select(u => new { u.Status, u.SecurityStamp, RoleName = u.Role.RoleName })
                    .FirstOrDefaultAsync();

                if (userInfo == null)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                dbState = (userInfo.Status, userInfo.SecurityStamp ?? string.Empty, userInfo.RoleName);
                cache.Set(cacheKey, dbState, TimeSpan.FromMinutes(2));
            }

            var claimStamp = context.Principal?.FindFirst("SecurityStamp")?.Value;
            var claimRole = context.Principal?.FindFirst(ClaimTypes.Role)?.Value;

            if (dbState.Status != "Active"
                || (!string.IsNullOrEmpty(claimStamp) && !string.Equals(claimStamp, dbState.Stamp, StringComparison.Ordinal))
                || (!string.IsNullOrEmpty(claimRole) && !string.Equals(claimRole, dbState.RoleName, StringComparison.Ordinal)))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    })
    .AddCookie("ExternalTempCookie", options =>
    {
        options.Cookie.Name = ".CinemaHub.External";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = cookieSecurePolicy;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
    });

    var rawGoogleClientId = builder.Configuration["Authentication:Google:ClientId"];
    if (string.IsNullOrWhiteSpace(rawGoogleClientId))
        rawGoogleClientId = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID");
    var googleClientId = string.IsNullOrWhiteSpace(rawGoogleClientId)
        ? "unconfigured-google-client-id"
        : rawGoogleClientId.Trim();

    var rawGoogleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];
    if (string.IsNullOrWhiteSpace(rawGoogleClientSecret))
        rawGoogleClientSecret = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET");
    var googleClientSecret = string.IsNullOrWhiteSpace(rawGoogleClientSecret)
        ? "unconfigured-google-client-secret"
        : rawGoogleClientSecret.Trim();

    authBuilder.AddGoogle(GoogleDefaults.AuthenticationScheme, options =>
    {
        options.SignInScheme = "ExternalTempCookie";
        options.ClientId = googleClientId;
        options.ClientSecret = googleClientSecret;
        options.CallbackPath = "/signin-google";
    });

    builder.Services.AddAuthorization();

    // ================================
    // 7. Services (Dependency Injection) & SignalR & BookingOptions
    // ================================
    builder.Services.Configure<BookingOptions>(builder.Configuration.GetSection("Booking"));
    builder.Services.AddSignalR();

    builder.Services.AddSingleton<ILoginAttemptService, LoginAttemptService>();
    builder.Services.AddSingleton<IRecaptchaService, RecaptchaService>();
    builder.Services.AddSingleton<TelegramSecurityAlertService>();
    builder.Services.AddSingleton<ISecurityAlertService>(sp => sp.GetRequiredService<TelegramSecurityAlertService>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramSecurityAlertService>());

    builder.Services.AddSingleton<IQrTicketService, QrTicketService>();
    builder.Services.AddSingleton<ISeatRealtimeNotifier, SeatRealtimeNotifier>();
    builder.Services.AddSingleton<TicketEmailQueueService>();
    builder.Services.AddSingleton<ITicketEmailQueue>(sp => sp.GetRequiredService<TicketEmailQueueService>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TicketEmailQueueService>());

    builder.Services.AddScoped<IEmailService, EmailService>();
    builder.Services.AddScoped<IFileStorageService, FileStorageService>();
    builder.Services.AddScoped<IPricingService, PricingService>();
    builder.Services.AddScoped<IMovieService, MovieService>();
    builder.Services.AddScoped<IShowtimeService, ShowtimeService>();
    builder.Services.AddScoped<ITicketService, TicketService>();
    builder.Services.AddScoped<IVnPayService, VnPayService>();

    // Background service: tự động hủy đơn giữ ghế pending quá TTL 5 phút (quét mỗi 30 giây)
    builder.Services.AddHostedService<PendingBookingCleanupService>();

    // ================================
    // 8. Health Checks
    // ================================
    builder.Services.AddHealthChecks()
        .AddNpgSql(rawConnStr,
                   name: "postgresql",
                   tags: new[] { "db", "ready" });

    // ================================
    var app = builder.Build();
    // ================================

    if (args is ["--migrate-movie-images"])
    {
        Environment.ExitCode = 1;
        await MovieImageMigration.RunAsync(app);
        Environment.ExitCode = 0;
        return;
    }

    var qrService = app.Services.GetRequiredService<IQrTicketService>();
    if (piiInstance.IsUsingDefaultKey || qrService.IsUsingDefaultSecret)
    {
        if (builder.Configuration.GetValue<bool>("Security:RequireExplicitSecrets"))
        {
            throw new InvalidOperationException("Thiếu Security:PiiMasterKey / Security:QrSecret khi Security:RequireExplicitSecrets đang bật.");
        }
        if (app.Environment.IsProduction())
        {
            Log.Error("⚠️ CẢNH BÁO BẢO MẬT: Production đang dùng khóa mặc định (PiiDefault={PiiDefault}, QrDefault={QrDefault}). Hãy cấu hình PII_MASTER_KEY và QR_HMAC_SECRET riêng!", piiInstance.IsUsingDefaultKey, qrService.IsUsingDefaultSecret);
        }
        else
        {
            Log.Warning("ℹ️ Đang chạy môi trường {Env} với khóa fallback nội bộ (PiiDefault={PiiDefault}, QrDefault={QrDefault}).", app.Environment.EnvironmentName, piiInstance.IsUsingDefaultKey, qrService.IsUsingDefaultSecret);
        }
    }

    // Cấu hình ForwardedHeaders chỉ tin cậy loopback và dải IP nội bộ Docker/LAN RFC1918
    var forwardedOptions = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = 2
    };
    forwardedOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse("10.0.0.0"), 8));
    forwardedOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse("172.16.0.0"), 12));
    forwardedOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse("192.168.0.0"), 16));
    app.UseForwardedHeaders(forwardedOptions);

    // Đảm bảo khi truy cập qua tên miền (ví dụ cinemahubvn.io.vn đi qua CDN về cổng 80), Scheme luôn là https cho Google OAuth & Cookie
    app.Use((context, next) =>
    {
        var host = context.Request.Host.Host;
        if (!string.IsNullOrEmpty(host)
            && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && !IPAddress.TryParse(host, out _))
        {
            context.Request.Scheme = "https";
        }
        return next();
    });

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Home/Error");
        app.UseHsts();
    }
    else
    {
        app.UseSwagger();
        app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Cinema API v1"));
    }

    // ================================
    // Security Headers Middleware (Xử lý triệt để báo cáo OWASP ZAP: CSP, Anti-Clickjacking, nosniff, COOP, CORP)
    // ================================
    app.Use(async (context, next) =>
    {
        var cspNonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        context.Items["CspNonce"] = cspNonce;

        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "SAMEORIGIN";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = context.Request.Path.StartsWithSegments("/Admin/CheckIn", StringComparison.OrdinalIgnoreCase)
            ? "camera=(self), microphone=(), geolocation=()"
            : "camera=(), microphone=(), geolocation=()";
        headers["X-Permitted-Cross-Domain-Policies"] = "none";
        headers["Cross-Origin-Opener-Policy"] = "same-origin-allow-popups";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Content-Security-Policy"] =
            "default-src 'self'; " +
            "object-src 'none'; " +
            "base-uri 'self'; " +
            $"script-src 'self' 'nonce-{cspNonce}' https://cdn.jsdelivr.net https://cdn.datatables.net https://code.jquery.com https://cdnjs.cloudflare.com https://www.google.com https://www.gstatic.com; " +
            $"script-src-elem 'self' 'nonce-{cspNonce}' https://cdn.jsdelivr.net https://cdn.datatables.net https://code.jquery.com https://cdnjs.cloudflare.com https://www.google.com https://www.gstatic.com; " +
            "script-src-attr 'unsafe-inline'; " +
            "style-src 'self' https://cdn.jsdelivr.net https://cdn.datatables.net https://cdnjs.cloudflare.com https://fonts.googleapis.com 'unsafe-inline'; " +
            "font-src 'self' https://cdn.jsdelivr.net https://cdnjs.cloudflare.com https://fonts.gstatic.com data:; " +
            "img-src 'self' data: https:; " +
            "connect-src 'self' ws: wss: https://www.google.com https://cdn.jsdelivr.net; " +
            "frame-src 'self' https://www.google.com https://recaptcha.google.com https://www.youtube.com https://www.youtube-nocookie.com; " +
            "frame-ancestors 'self'; " +
            "form-action 'self' https://sandbox.vnpayment.vn https://pay.vnpay.vn https://accounts.google.com;";

        await next();
    });

    app.UseSerilogRequestLogging();

    app.UseHttpsRedirection();
    app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = ctx =>
        {
            var path = ctx.Context.Request.Path.Value ?? string.Empty;
            if (path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase))
            {
                // Cách ly tệp do người dùng tải lên bằng CSP sandbox và ép nosniff (chống Stored XSS)
                ctx.Context.Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
                ctx.Context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            }
        }
    });
    app.UseRouting();

    // Middleware Order: Session -> RateLimiter -> Auth
    app.UseSession();
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseAuthorization();

    app.MapControllerRoute(
        name: "areas",
        pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");

    app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}");

    app.MapHub<SeatHub>("/hubs/seats");

    // Health Check Endpoints
    app.MapHealthChecks("/health", new HealthCheckOptions
    {
        Predicate = _ => false
    });
    app.MapHealthChecks("/ready", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready")
    });

    // Khởi tạo / tự động nâng cấp schema PostgreSQL (TIMESTAMPTZ, Auth, DataProtection)
    DbInitializer.Seed(app);

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "❌ CinemaHub terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
