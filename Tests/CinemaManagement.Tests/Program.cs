using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using CinemaManagement.Areas.Admin.Controllers;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CinemaManagement.Tests;

internal static class Program
{
    private static int _passed = 0;
    private static int _failed = 0;

    private static int Main()
    {
        Console.WriteLine("=== CinemaHub Offline Test Suite ===");

        RunSeatValidationTests();
        RunPricingEngineTests();
        RunQrAndVnPaySyncTests();
        RunEmailMimeTests();
        RunPhase2FeatureTests();
        Test("Storage_01_LocalAndCloudinary", () => CheckMovieStorage().GetAwaiter().GetResult());

        Console.WriteLine();
        Console.WriteLine($"Summary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Test(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name} -> {ex.Message}");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task CheckMovieStorage()
    {
        var temp = Directory.CreateTempSubdirectory("cinemahub-test-");
        try
        {
            var env = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = temp.FullName }).Environment;
            var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
            using var http = new CloudinaryStub();
            var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            IFormFile FileFor(byte[] bytes) => new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "poster.png");
            FileStorageService Storage() => new(env, http, NullLogger<FileStorageService>.Instance, config);
            var path = await Storage().SaveFileAsync(FileFor(image));
            AssertTrue(path?.StartsWith("/uploads/movies/") == true, "Missing local URL");
            var saved = Path.Combine(temp.FullName, "wwwroot", path!.TrimStart('/'));
            AssertTrue(File.ReadAllBytes(saved).SequenceEqual(image), "Local file content changed");

            config["CLOUDINARY_URL"] = "cloudinary://123:test@demo";
            var service = Storage();
            var url = await service.SaveFileAsync(FileFor(image));
            var digest = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant();
            AssertEqual($"https://res.cloudinary.com/demo/image/upload/v1/cinemahub/movies/{digest}.png", url, "Wrong CDN URL");
            AssertEqual(1, temp.GetFiles("*.png", SearchOption.AllDirectories).Length, "Cloud upload left local files");
            AssertTrue(!service.DeleteFile(url), "Shared CDN image should be retained");
            try { await service.SaveFileAsync(FileFor(new byte[32])); throw new Exception("Invalid image accepted"); }
            catch (InvalidOperationException) { }
            http.Reject = true;
            try { await service.SaveFileAsync(FileFor(image)); throw new Exception("Cloud error ignored"); }
            catch (InvalidOperationException ex) { AssertTrue(ex.Message.Contains("503"), "Wrong error"); }
            AssertEqual(2, http.Requests, "Unexpected upload request count");
        }
        finally { temp.Delete(true); }
    }

    private sealed class CloudinaryStub : HttpMessageHandler, IHttpClientFactory
    {
        public int Requests;
        public bool Reject;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            AssertEqual(HttpMethod.Post, request.Method, "Wrong method");
            AssertEqual("https://api.cloudinary.com/v1_1/demo/image/upload", request.RequestUri?.AbsoluteUri, "Wrong endpoint");
            var fields = ((MultipartFormDataContent)request.Content!).ToDictionary(f => f.Headers.ContentDisposition!.Name!.Trim('"'));
            var id = await fields["public_id"].ReadAsStringAsync(ct);
            var timestamp = await fields["timestamp"].ReadAsStringAsync(ct);
            var signed = $"overwrite=false&public_id={id}&timestamp={timestamp}test";
            AssertEqual("false", await fields["overwrite"].ReadAsStringAsync(ct), "Unsafe overwrite");
            AssertEqual("123", await fields["api_key"].ReadAsStringAsync(ct), "Wrong API key");
            AssertEqual(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant(),
                await fields["signature"].ReadAsStringAsync(ct), "Invalid signature");
            var bytes = await fields["file"].ReadAsByteArrayAsync(ct);
            AssertTrue(id.EndsWith(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()), "Truncated image");
            if (Reject) return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { secure_url = $"https://res.cloudinary.com/demo/image/upload/v1/{id}.png" })
            };
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message} (Expected: {expected}, Actual: {actual})");
    }

    private static List<SeatGridCell> BuildRow(int count, int? aisleAfterCol = null, HashSet<int>? maintCols = null, bool couplePairEnd = false)
    {
        var cells = new List<SeatGridCell>();
        int seq = 0;
        int totalCols = aisleAfterCol.HasValue ? count + 1 : count;
        for (int c = 1; c <= totalCols; c++)
        {
            if (aisleAfterCol.HasValue && c == aisleAfterCol.Value + 1)
                continue;
            seq++;
            string type = StatusConstants.SeatType.Standard;
            string? coupleGroup = null;
            if (couplePairEnd && seq >= count - 1)
            {
                type = StatusConstants.SeatType.Couple;
                coupleGroup = $"A{count - 1}-A{count}";
            }
            string status = (maintCols != null && maintCols.Contains(c))
                ? StatusConstants.SeatStatus.Maintenance
                : StatusConstants.SeatStatus.Active;

            cells.Add(new SeatGridCell(seq, $"A{seq}", 1, c, type, coupleGroup, status));
        }
        return cells;
    }

    private static void RunSeatValidationTests()
    {
        Test("SeatRule_01_EmptySelection_Blocked", () =>
        {
            var row = BuildRow(6);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int>());
            AssertTrue(!res.IsValid, "Empty selection should fail.");
        });

        Test("SeatRule_02_LeftEdgeOrphan_Blocked", () =>
        {
            // | _ S _ _ _ | -> A1 is isolated on left wall
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 2 });
            AssertTrue(!res.IsValid, "Should block single orphan at left edge A1.");
            AssertTrue(res.OffendingSeatNumbers.Contains("A1"), "Offending seat must be A1.");
        });

        Test("SeatRule_03_RightEdgeOrphan_Blocked", () =>
        {
            // | _ _ _ S _ | -> A5 is isolated on right wall
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 4 });
            AssertTrue(!res.IsValid, "Should block single orphan at right edge A5.");
            AssertTrue(res.OffendingSeatNumbers.Contains("A5"), "Offending seat must be A5.");
        });

        Test("SeatRule_04_MiddleOrphanBetweenSelected_Blocked", () =>
        {
            // | S _ S _ _ | -> A2 is isolated in middle
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 1, 3 });
            AssertTrue(!res.IsValid, "Should block middle orphan A2 between two selected seats.");
            AssertTrue(res.OffendingSeatNumbers.Contains("A2"), "Offending seat must be A2.");
        });

        Test("SeatRule_05_MiddleOrphanBetweenOccupiedAndSelected_Blocked", () =>
        {
            // X _ S _ _ _ -> A2 is isolated between occupied A1 and selected A3 (oldRunLen = 5)
            var row = BuildRow(6);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 1 }, new HashSet<int> { 3 });
            AssertTrue(!res.IsValid, "Should block middle orphan A2.");
        });

        Test("SeatRule_06_TwoSeatGapBetweenOccupied_Allowed", () =>
        {
            // X _ _ X -> user selects A2, leaves A3 (oldRunLen = 2 -> exception applies!)
            var row = BuildRow(4);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 1, 4 }, new HashSet<int> { 2 });
            AssertTrue(res.IsValid, "Rule 3 exception must allow picking 1 seat in a pre-existing 2-seat gap.");
        });

        Test("SeatRule_07_TwoSeatGapAtLeftWall_Allowed", () =>
        {
            // | _ _ X _ _ | -> user selects A2 leaving A1 (oldRunLen = 2 -> exception applies!)
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 3 }, new HashSet<int> { 2 });
            AssertTrue(res.IsValid, "Rule 3 exception must allow picking 1 seat in a 2-seat edge gap.");
        });

        Test("SeatRule_08_TwoSeatGapAtRightWall_Allowed", () =>
        {
            // | _ _ X _ _ | -> user selects A4 leaving A5 (oldRunLen = 2 -> exception applies!)
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 3 }, new HashSet<int> { 4 });
            AssertTrue(res.IsValid, "Rule 3 exception must allow picking A4 in a 2-seat right edge gap.");
        });

        Test("SeatRule_09_ThreeSeatGapLeavingOne_Blocked", () =>
        {
            // X _ _ _ X -> user selects A2,A3 leaving A4 (oldRunLen = 3 != 2 -> blocked!)
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 1, 5 }, new HashSet<int> { 2, 3 });
            AssertTrue(!res.IsValid, "3-seat gap leaving 1 seat must be blocked.");
        });

        Test("SeatRule_10_ThreeSeatGapLeavingTwo_Allowed", () =>
        {
            // X _ _ _ X -> user selects A2, leaving A3,A4 (runLen=2, not orphan)
            var row = BuildRow(5);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 1, 5 }, new HashSet<int> { 2 });
            AssertTrue(res.IsValid, "3-seat gap leaving 2 seats is not an orphan and must be allowed.");
        });

        Test("SeatRule_11_PreExistingOrphanUntouched_Allowed", () =>
        {
            // A1 booked, A2 empty (already orphan), A3 booked, A4..A6 empty -> user selects A4,A5,A6
            var row = BuildRow(6);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int> { 1, 3 }, new HashSet<int> { 4, 5, 6 });
            AssertTrue(res.IsValid, "Pre-existing orphan A2 untouched by selection should not block booking.");
        });

        Test("SeatRule_12_AisleSplitsRowIntoSegments", () =>
        {
            // 6 seats with aisle after col 3: [1,2,3] | [4,5,6]. Selecting A2 leaves A1 (aisle-side) AND A3 (aisle-side)
            var row = BuildRow(6, aisleAfterCol: 3);
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 2 });
            AssertTrue(!res.IsValid, "Aisle creates segment wall; picking A2 leaves A1 orphan.");
        });

        Test("SeatRule_13_MaintenanceSeatActsAsWall", () =>
        {
            // Col 3 is Maintenance -> left segment is [1,2], right segment is [4,5,6].
            // Selecting A5 leaves A4 (next to maintenance wall) AND A6 (right edge) -> blocked!
            var row = BuildRow(6, maintCols: new HashSet<int> { 3 });
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 5 });
            AssertTrue(!res.IsValid, "Maintenance seat acts as wall; picking A5 leaves A4/A6 orphan.");
        });

        Test("SeatRule_14_CoupleSeatMustSelectPair", () =>
        {
            var row = BuildRow(6, couplePairEnd: true);
            var singleHalf = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 5 });
            AssertTrue(!singleHalf.IsValid, "Selecting only half of a Couple pair must be blocked.");

            var fullPair = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 5, 6 });
            AssertTrue(fullPair.IsValid, "Selecting both seats of a Couple pair must succeed.");
        });

        Test("SeatRule_15_Max8SeatsEnforcedForOnline", () =>
        {
            var row = BuildRow(10);
            var nine = new HashSet<int>(Enumerable.Range(1, 9));
            var res = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), nine, bypassOrphanRule: false, maxSeats: 8);
            AssertTrue(!res.IsValid, "Online booking of > 8 seats must be blocked.");
        });

        Test("SeatRule_16_PosBypassAllowsOrphansAndMoreThan8Seats", () =>
        {
            var row = BuildRow(10);
            // Orphan A2 on empty row + 9 seats -> POS bypasses both
            var orphanRes = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int> { 2 }, bypassOrphanRule: true);
            AssertTrue(orphanRes.IsValid, "POS Staff/Admin must be allowed to book single orphan seats.");

            var nineRes = SeatSelectionRuleValidator.Validate(row, new HashSet<int>(), new HashSet<int>(Enumerable.Range(1, 9)), bypassOrphanRule: true, maxSeats: 8);
            AssertTrue(nineRes.IsValid, "POS Staff/Admin must be allowed to book > 8 seats.");
        });
    }

    private static void RunPricingEngineTests()
    {
        var rules = new List<PricingRule>
        {
            new() { RuleId = 1, Name = "Morning", DayType = "All", TimeSlot = "Morning", AdjustmentAmount = -10000m, IsActive = true },
            new() { RuleId = 2, Name = "Evening", DayType = "All", TimeSlot = "Evening", AdjustmentAmount = 10000m, IsActive = true },
            new() { RuleId = 3, Name = "Weekend", DayType = "Weekend", TimeSlot = "All", AdjustmentAmount = 15000m, IsActive = true },
            new() { RuleId = 4, Name = "VIP", SeatType = "VIP", DayType = "All", TimeSlot = "All", AdjustmentAmount = 15000m, IsActive = true },
            new() { RuleId = 5, Name = "VIP IMAX", RoomType = "IMAX", SeatType = "VIP", DayType = "All", TimeSlot = "All", AdjustmentAmount = 5000m, IsActive = true },
            new() { RuleId = 6, Name = "Couple", SeatType = "Couple", DayType = "All", TimeSlot = "All", AdjustmentAmount = 25000m, IsActive = true }
        };

        var flagship = new Theater { TheaterId = 1, TheaterName = "CinemaHub Nguyễn Huệ", Tier = "Flagship", BasePrice = 95000m };
        var regional = new Theater { TheaterId = 5, TheaterName = "CinemaHub Huế", Tier = "Regional", BasePrice = 70000m };

        var imaxRoom = new Room { RoomId = 1, TheaterId = 1, Theater = flagship, RoomName = "Phòng 1", RoomType = StatusConstants.RoomType.IMAX, PriceSurcharge = 65000m };
        var stdFlagshipRoom = new Room { RoomId = 2, TheaterId = 1, Theater = flagship, RoomName = "Phòng 2", RoomType = StatusConstants.RoomType.Standard2D, PriceSurcharge = 0m };
        var stdRegionalRoom = new Room { RoomId = 3, TheaterId = 5, Theater = regional, RoomName = "Phòng 1", RoomType = StatusConstants.RoomType.Standard2D, PriceSurcharge = 0m };

        Test("Pricing_01_ImaxVsStandardVsRegional", () =>
        {
            // Saturday 2026-12-12 19:30 (Weekend Evening)
            var weekendEvening = new DateTime(2026, 12, 12, 19, 30, 0, DateTimeKind.Unspecified);
            // Wednesday 2026-12-09 09:30 (Weekday Morning)
            var weekdayMorning = new DateTime(2026, 12, 9, 9, 30, 0, DateTimeKind.Unspecified);

            var qImax = PricingService.ComputeShowtimeQuote(imaxRoom, weekendEvening, rules);
            var qStdFlagship = PricingService.ComputeShowtimeQuote(stdFlagshipRoom, weekdayMorning, rules);
            var qStdRegional = PricingService.ComputeShowtimeQuote(stdRegionalRoom, weekdayMorning, rules);

            // 95k + 65k + 15k + 10k = 185,000đ
            AssertEqual(185000m, qImax.BasePrice, "IMAX weekend evening at Flagship");
            // 95k + 0 - 10k = 85,000đ
            AssertEqual(85000m, qStdFlagship.BasePrice, "Standard 2D weekday morning at Flagship");
            // 70k + 0 - 10k = 60,000đ
            AssertEqual(60000m, qStdRegional.BasePrice, "Standard 2D weekday morning at Regional");
            AssertTrue(qImax.BasePrice > qStdFlagship.BasePrice && qStdFlagship.BasePrice > qStdRegional.BasePrice,
                "IMAX must cost more than Standard Flagship, which costs more than Regional.");
        });

        Test("Pricing_02_SeatSurcharges_VipImaxAndCouple", () =>
        {
            var showtime = new Showtime { ShowtimeId = 1, StartTime = new DateTime(2026, 12, 12, 19, 30, 0), Price = 185000m };
            var seats = new[]
            {
                new Seat { SeatId = 1, SeatNumber = "A1", SeatType = StatusConstants.SeatType.Standard },
                new Seat { SeatId = 2, SeatNumber = "D1", SeatType = StatusConstants.SeatType.VIP },
                new Seat { SeatId = 3, SeatNumber = "E1", SeatType = StatusConstants.SeatType.Couple }
            };
            var prices = PricingService.ComputeSeatPrices(showtime, imaxRoom, seats, rules);
            AssertEqual(185000m, prices[1], "Standard seat price");
            AssertEqual(205000m, prices[2], "VIP IMAX seat price (+15k +5k)");
            AssertEqual(210000m, prices[3], "Couple seat price (+25k)");
        });
    }

    private static void RunQrAndVnPaySyncTests()
    {
        Test("QR_01_PureQrMatrixAndPngValid", () =>
        {
            var payload = "CH1|CH-261209-AABBCC|0123456789ABCDEF01234567";
            var matrix = PureQrCodeGenerator.GenerateMatrix(payload);
            int n = matrix.GetLength(0);
            AssertTrue(n >= 21, "QR matrix must be at least 21x21.");
            // Top-left finder corners must be dark
            AssertTrue(matrix[0, 0] && matrix[0, 6] && matrix[6, 0] && matrix[6, 6], "Finder border must be dark.");
            AssertTrue(!matrix[1, 1] && matrix[3, 3], "Finder ring and center must match ISO/IEC 18004.");

            var png = PureQrCodeGenerator.GeneratePng(payload, pixelsPerModule: 6);
            byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            AssertTrue(png.Length > 100, "PNG output must be non-trivial.");
            AssertTrue(png.Take(8).SequenceEqual(magic), "PNG signature bytes must match.");
            string ascii = Encoding.ASCII.GetString(png);
            AssertTrue(ascii.Contains("IHDR") && ascii.Contains("IDAT") && ascii.Contains("IEND"),
                "PNG must contain IHDR, IDAT, and IEND chunks.");
        });

        Test("QR_03_FormatInfoMatchesIso18004BothCopies", () =>
        {
            var matrix = PureQrCodeGenerator.GenerateMatrix("CH1|CH-261209-AABBCC|0123456789ABCDEF01234567");
            int size = matrix.GetLength(0);

            int ReadBit(int y, int x) => matrix[y, x] ? 1 : 0;

            // Read copy 1 (bit 14 at [8,0] .. bit 0 at [0,8])
            int copy1 = 0;
            for (int i = 0; i <= 5; i++) copy1 = (copy1 << 1) | ReadBit(8, i);
            copy1 = (copy1 << 1) | ReadBit(8, 7);
            copy1 = (copy1 << 1) | ReadBit(8, 8);
            copy1 = (copy1 << 1) | ReadBit(7, 8);
            for (int i = 5; i >= 0; i--) copy1 = (copy1 << 1) | ReadBit(i, 8);

            // Read copy 2 (bits 14..8 at [size-1..size-7, 8]; bits 7..0 at [8, size-8..size-1])
            int copy2 = 0;
            for (int i = 0; i < 7; i++) copy2 = (copy2 << 1) | ReadBit(size - 1 - i, 8);
            for (int i = 0; i < 8; i++) copy2 = (copy2 << 1) | ReadBit(8, size - 8 + i);

            AssertEqual(copy1, copy2, "Both ISO/IEC 18004 format information copies must match.");

            int unmasked = copy1 ^ 0x5412;
            int eccLevel = (unmasked >> 13) & 0b11;
            AssertEqual(0b00, eccLevel, "ECC level bits must be 0b00 (Level M).");

            // Verify BCH(15,5) remainder modulo 0x537 is 0
            int rem = unmasked;
            for (int bit = 14; bit >= 10; bit--)
            {
                if (((rem >> bit) & 1) != 0)
                    rem ^= 0x537 << (bit - 10);
            }
            AssertEqual(0, rem, "BCH(15,5) format check remainder must be 0.");
        });

        Test("QR_02_HmacSignAndVerify", () =>
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Security:QrSecret"] = "unit-test-secret-key" })
                .Build();
            var svc = new QrTicketService(config);

            string code = svc.GenerateBookingCode();
            string sig = svc.ComputeSignature(code);
            string payload = svc.BuildQrPayload(code, sig);

            AssertTrue(svc.VerifyQrPayload(payload, out var parsed), "Valid signed payload must verify.");
            AssertEqual(code, parsed, "Parsed booking code must match.");

            string tampered = $"CH1|{code}|FFFFFFFFFFFFFFFFFFFFFFFF";
            AssertTrue(!svc.VerifyQrPayload(tampered, out _), "Tampered QR signature must be rejected.");
        });

        Test("VnPay_01_DefaultAndExplicit5MinExpireSync", () =>
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["VnPay:TmnCode"] = "TESTONLY",
                    ["VnPay:HashSecret"] = Guid.NewGuid().ToString("N")
                })
                .Build();
            var vnPay = new VnPayService(config, Options.Create(new BookingOptions { HoldTimeoutMinutes = 5 }));
            var ctx = new DefaultHttpContext();
            ctx.Request.Scheme = "https";
            ctx.Request.Host = new HostString("localhost");

            var created = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Unspecified);
            var url = vnPay.CreatePaymentUrl(ctx, new VnPaymentRequestModel
            {
                OrderId = "101",
                Amount = 185000m,
                OrderDescription = "Test 5m TTL",
                CreatedDate = created
            });

            var uri = new Uri(url);
            AssertEqual("https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html", uri.GetLeftPart(UriPartial.Path), "Default sandbox endpoint");
            var qs = HttpUtility.ParseQueryString(uri.Query);
            AssertEqual("TESTONLY", qs["vnp_TmnCode"], "Use the configured merchant");
            AssertEqual("20261209100000", qs["vnp_CreateDate"], "vnp_CreateDate mismatch");
            AssertEqual("20261209100500", qs["vnp_ExpireDate"], "vnp_ExpireDate must be CreatedDate + 5 minutes");

            var customExpire = created.AddMinutes(5).AddSeconds(12);
            var url2 = vnPay.CreatePaymentUrl(ctx, new VnPaymentRequestModel
            {
                OrderId = "102",
                Amount = 185000m,
                CreatedDate = created,
                ExpireDate = customExpire
            });
            var qs2 = HttpUtility.ParseQueryString(new Uri(url2).Query);
            AssertEqual("20261209100512", qs2["vnp_ExpireDate"], "Explicit ExpireDate must be preserved.");
        });

        Test("VnPay_02_ReturnUrlIncludesPathBaseAndGuardsPastExpire", () =>
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["VnPay:TmnCode"] = "TESTONLY",
                    ["VnPay:HashSecret"] = Guid.NewGuid().ToString("N")
                })
                .Build();
            var vnPay = new VnPayService(config, Options.Create(new BookingOptions { HoldTimeoutMinutes = 5 }));
            var ctx = new DefaultHttpContext();
            ctx.Request.Scheme = "https";
            ctx.Request.Host = new HostString("cinemahubvn.io.vn");
            ctx.Request.PathBase = new PathString("/cinema");

            var created = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Unspecified);
            var url = vnPay.CreatePaymentUrl(ctx, new VnPaymentRequestModel
            {
                OrderId = "103",
                Amount = 200000m,
                CreatedDate = created,
                ExpireDate = created.AddMinutes(-2) // Guard: must fall back to CreatedDate + 5m
            });

            var qs = HttpUtility.ParseQueryString(new Uri(url).Query);
            AssertEqual("https://cinemahubvn.io.vn/cinema/Payment/VnpayReturn", qs["vnp_ReturnUrl"], "ReturnUrl must preserve PathBase.");
            AssertEqual("20261209100500", qs["vnp_ExpireDate"], "Past ExpireDate must guard to CreatedDate + 5 minutes.");
        });

        Test("VnPay_03_NoImplicitMerchant", () =>
        {
            foreach (var pair in new[] { ("", ""), ("TESTONLY", ""), ("", "nonempty"), ("YOUR_CODE", "YOUR_KEY") })
            {
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["VnPay:TmnCode"] = pair.Item1, ["VnPay:HashSecret"] = pair.Item2
                }).Build();
                var service = new VnPayService(config);
                bool rejected = false;
                try { service.CreatePaymentUrl(new DefaultHttpContext(), new VnPaymentRequestModel()); }
                catch (InvalidOperationException) { rejected = true; }
                AssertTrue(rejected, "Do not sign with fallback credentials");
                AssertTrue(!service.PaymentExecute(new QueryCollection()).IsValidSignature, "Unconfigured merchant must reject callbacks");
            }
        });

        Test("VnPay_04_EnvironmentOverridesAndMerchantBinding", () =>
        {
            var secret = Guid.NewGuid().ToString("N");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VNPAY_TMN_CODE"] = "TESTONLY", ["VNPAY_HASH_SECRET"] = secret,
                ["VNPAY_URL"] = "https://gateway.invalid/test",
                ["VNPAY_RETURN_URL"] = "https://cinemahubvn.io.vn/Payment/VnpayReturn"
            }).Build();
            var service = new VnPayService(config);
            var ctx = new DefaultHttpContext();
            var uri = new Uri(service.CreatePaymentUrl(ctx, new VnPaymentRequestModel { OrderId = "42", Amount = 100000 }));
            AssertEqual("gateway.invalid", uri.Host, "Use the supplied gateway");
            var qs = HttpUtility.ParseQueryString(uri.Query);
            AssertEqual(config["VNPAY_RETURN_URL"], qs["vnp_ReturnUrl"], "Use the merchant return URL");
            AssertEqual("10000000", qs["vnp_Amount"], "VNPay amount format");
            foreach (var merchant in new[] { "TESTONLY", "OTHERAPP" })
            {
                var data = $"vnp_Amount=10000000&vnp_ResponseCode=00&vnp_TmnCode={merchant}&vnp_TxnRef=42_20261231120000";
                ctx.Request.QueryString = new QueryString($"?{data}&vnp_SecureHash={VnPayLibrary.HmacSHA512(secret, data)}");
                AssertEqual(merchant == "TESTONLY", service.PaymentExecute(ctx.Request.Query).Success, "Only accept this merchant's result");
            }
        });
    }

    private static void RunEmailMimeTests()
    {
        Test("Email_01_TicketConfirmationMimeHasInlineQrCid", () =>
        {
            var png = PureQrCodeGenerator.GeneratePng("CH1|CH-261209-112233|ABCDEF012345", 4);
            var dto = new TicketEmailDto
            {
                BookingOrderId = 1,
                ToEmail = "user@gmail.com",
                CustomerName = "Nguyễn Văn A",
                BookingCode = "CH-261209-112233",
                MovieTitle = "Dune: Phần 2",
                AgeRating = "T18",
                TheaterName = "CinemaHub Nguyễn Huệ",
                RoomName = "Phòng 1",
                RoomType = "IMAX",
                StartTime = new DateTime(2026, 12, 12, 19, 30, 0),
                SeatLabels = new List<string> { "D4 (VIP)", "D5 (VIP)" },
                TotalAmount = 410000m,
                PaymentMethod = "VnPay",
                QrPngBytes = png
            };

            string mime = EmailService.BuildTicketConfirmationMime("tickets@cinemahubvn.io.vn", dto.ToEmail, "Test Ticket", dto);
            AssertTrue(mime.Contains("Content-Type: multipart/related;"), "MIME must use multipart/related.");
            AssertTrue(mime.Contains("Content-ID: <ticket-qr@cinemahub>"), "MIME must embed Content-ID for inline QR.");
            AssertTrue(mime.Contains("Content-Type: image/png; name=\"ticket-qr.png\""), "MIME must attach PNG image.");

            // Decode HTML part to verify cid reference
            string b64Qr = Convert.ToBase64String(png, Base64FormattingOptions.InsertLineBreaks);
            AssertTrue(mime.Contains(b64Qr), "MIME must contain exact base64 PNG bytes.");
        });
    }

    private static void RunPhase2FeatureTests()
    {
        Test("Email_02_TicketMimeIncludesCombos", () =>
        {
            var png = PureQrCodeGenerator.GeneratePng("CH1|CH-261209-998877|ABCDEF012345", 4);
            var dto = new TicketEmailDto
            {
                BookingOrderId = 2,
                ToEmail = "buyer@gmail.com",
                CustomerName = "Trần Thị B",
                BookingCode = "CH-261209-998877",
                MovieTitle = "Avatar 3",
                AgeRating = "T13",
                TheaterName = "CinemaHub Flagship",
                RoomName = "Phòng IMAX",
                RoomType = "IMAX",
                StartTime = new DateTime(2026, 12, 15, 20, 0, 0),
                SeatLabels = new List<string> { "D4" },
                Combos = new List<OrderComboSummaryDto>
                {
                    new() { ComboItemId = 1, Name = "Combo Couple", Quantity = 2, UnitPrice = 119000m }
                },
                TotalAmount = 423000m,
                PaymentMethod = "VnPay",
                QrPngBytes = png
            };

            string mime = EmailService.BuildTicketConfirmationMime("tickets@cinemahubvn.io.vn", dto.ToEmail, "Test Combo", dto);
            const string marker = "Content-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n";
            int start = mime.IndexOf(marker, StringComparison.Ordinal);
            AssertTrue(start >= 0, "HTML base64 part marker not found.");
            start += marker.Length;
            int end = mime.IndexOf("\r\n--=_CinemaHub_", start, StringComparison.Ordinal);
            AssertTrue(end > start, "HTML part boundary end not found.");

            string htmlB64 = mime[start..end].Replace("\r", "").Replace("\n", "");
            string decodedHtml = Encoding.UTF8.GetString(Convert.FromBase64String(htmlB64));
            AssertTrue(decodedHtml.Contains("Combo Couple x2"), "Decoded email HTML must contain selected combo summary.");
        });

        Test("Csv_01_NeutralizesFormulaInjection", () =>
        {
            AssertEqual("\"'=CMD|'/C calc'!A0\"", RevenueController.CsvSafe("=CMD|'/C calc'!A0"), "Leading '=' must be neutralized.");
            AssertEqual("\"'+SUM(A1:A2)\"", RevenueController.CsvSafe("+SUM(A1:A2)"), "Leading '+' must be neutralized.");
            AssertEqual("\"'-1+1\"", RevenueController.CsvSafe("-1+1"), "Leading '-' must be neutralized.");
            AssertEqual("\"'@evil\"", RevenueController.CsvSafe("@evil"), "Leading '@' must be neutralized.");
            AssertEqual("\"'	tab\"", RevenueController.CsvSafe("\ttab"), "Leading tab must be neutralized.");
            AssertEqual("\"Normal \"\"quoted\"\" text line2\"", RevenueController.CsvSafe("Normal \"quoted\" text\r\nline2"),
                "Quotes must be doubled and CRLF flattened.");
        });

        Test("Combo_01_OrderDtoResolvesJsonAndTotals", () =>
        {
            var dto = new CheckoutOrderDto
            {
                ShowtimeId = 10,
                Combos = new List<OrderComboInputDto>
                {
                    new() { ComboItemId = 1, Quantity = 2 },
                    new() { ComboItemId = 0, Quantity = 5 },
                    new() { ComboItemId = 2, Quantity = 0 }
                },
                CombosJson = "[{\"comboItemId\":1,\"quantity\":15},{\"comboItemId\":3,\"quantity\":3},{\"comboItemId\":-1,\"quantity\":2}]"
            };

            var resolved = dto.ResolveCombos();
            AssertEqual(2, resolved.Count, "Only valid positive combo IDs/quantities should resolve.");
            var c1 = resolved.First(x => x.ComboItemId == 1);
            var c3 = resolved.First(x => x.ComboItemId == 3);
            AssertEqual(10, c1.Quantity, "Merged combo quantity must clamp to 10.");
            AssertEqual(3, c3.Quantity, "Combo 3 quantity mismatch.");

            var summary = new OrderComboSummaryDto { ComboItemId = 3, Name = "Solo", Quantity = 3, UnitPrice = 79000m };
            AssertEqual(237000m, summary.LineTotal, "OrderComboSummaryDto.LineTotal mismatch.");
        });

        Test("Review_01_AgeAndReviewModelDefaults", () =>
        {
            AssertTrue(StatusConstants.AgeRating.RequiresConfirmation("T18"), "T18 requires age confirmation.");
            AssertTrue(!StatusConstants.AgeRating.RequiresConfirmation("P"), "P does not require age confirmation.");

            var review = new MovieReview();
            AssertEqual(5, review.Rating, "Default MovieReview rating must be 5.");
            AssertTrue(review.IsVerifiedPurchase, "Default IsVerifiedPurchase must be true.");
            AssertTrue(!review.IsHidden, "Default IsHidden must be false.");
        });

        Test("Pii_01_MasterKeyAndLegacyKeyRotation", () =>
        {
            var legacyConfig = new ConfigurationBuilder().Build();
            var legacySvc = new PiiEncryptionService(legacyConfig, NullLogger<PiiEncryptionService>.Instance);
            AssertTrue(legacySvc.IsUsingDefaultKey, "Empty config should report IsUsingDefaultKey=true.");
            var legacyCipher = legacySvc.Encrypt("khachhang@gmail.com");

            var rotatedConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:PiiMasterKey"] = "CustomRotatedMasterKey_2026_SecretValue!" // gitleaks:allow
                })
                .Build();
            var rotatedSvc = new PiiEncryptionService(rotatedConfig, NullLogger<PiiEncryptionService>.Instance);
            AssertTrue(!rotatedSvc.IsUsingDefaultKey, "Configured Security:PiiMasterKey should set IsUsingDefaultKey=false.");
            AssertEqual("khachhang@gmail.com", rotatedSvc.Decrypt(legacyCipher), "Rotated service must transparently decrypt legacy ciphertext.");

            var freshCipher = rotatedSvc.Encrypt("newuser@gmail.com");
            AssertEqual("newuser@gmail.com", rotatedSvc.Decrypt(freshCipher), "Rotated service round-trip decrypt mismatch.");
        });

        Test("Qr_04_ExplicitSecretFlag", () =>
        {
            var emptyConfig = new ConfigurationBuilder().Build();
            var defaultQr = new QrTicketService(emptyConfig);
            AssertTrue(defaultQr.IsUsingDefaultSecret, "Empty config should report IsUsingDefaultSecret=true.");

            var explicitConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:QrSecret"] = "Custom_QR_Hmac_Secret_Key_2026!" // gitleaks:allow
                })
                .Build();
            var customQr = new QrTicketService(explicitConfig);
            AssertTrue(!customQr.IsUsingDefaultSecret, "Configured Security:QrSecret should set IsUsingDefaultSecret=false.");
        });
    }
}
