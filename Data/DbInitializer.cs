using System;
using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CinemaManagement.Data
{
    public static class DbInitializer
    {
        public static void Seed(IApplicationBuilder app)
        {
            using var scope = app.ApplicationServices.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
            var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            var piiService = scope.ServiceProvider.GetRequiredService<CinemaManagement.Services.IPiiEncryptionService>();

            try
            {
                if (!context.Database.CanConnect())
                {
                    throw new InvalidOperationException("PostgreSQL chưa sẵn sàng.");
                }

                // Versioned, additive upgrades only. Serialize startup across replicas.
                using var transaction = context.Database.BeginTransaction();
                context.Database.ExecuteSqlRaw("""
                    SET LOCAL lock_timeout = '10s';
                    SELECT pg_advisory_xact_lock(917523001);
                    CREATE TABLE IF NOT EXISTS "CinemaSchema" (
                        "Version" int PRIMARY KEY, "AppliedAt" timestamptz NOT NULL DEFAULT now()
                    );
                    """);
                string[] statements =
                {
                    @"CREATE TABLE IF NOT EXISTS ""DataProtectionKeys"" (
                        ""Id"" SERIAL PRIMARY KEY,
                        ""FriendlyName"" TEXT NULL,
                        ""Xml"" TEXT NULL
                    );",

                    @"ALTER TABLE ""Users"" ALTER COLUMN ""PasswordHash"" DROP NOT NULL;",

                    @"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""GoogleSubjectId"" VARCHAR(100) NULL;",
                    @"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""EmailConfirmed"" BOOLEAN NOT NULL DEFAULT FALSE;",
                    @"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""SecurityStamp"" VARCHAR(64) NOT NULL DEFAULT md5(random()::text || clock_timestamp()::text);",
                    @"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""EmailHash"" VARCHAR(64) NULL;",
                    @"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" BOOLEAN NOT NULL DEFAULT FALSE;",
                    @"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""DeletedAt"" TIMESTAMPTZ NULL;",
                    @"ALTER TABLE ""Users"" ALTER COLUMN ""Email"" TYPE VARCHAR(500);",
                    @"ALTER TABLE ""Users"" ALTER COLUMN ""FullName"" TYPE VARCHAR(500);",
                    @"DO $$ DECLARE c RECORD;
                    BEGIN
                        FOR c IN (
                            SELECT nsp.nspname, con.conname
                            FROM pg_constraint con
                            JOIN pg_class rel ON rel.oid = con.conrelid
                            JOIN pg_namespace nsp ON nsp.oid = rel.relnamespace
                            WHERE nsp.nspname = current_schema()
                              AND rel.relname = 'Users'
                              AND con.contype = 'c'
                              AND pg_get_constraintdef(con.oid) ILIKE '%Status%'
                              AND pg_get_constraintdef(con.oid) NOT ILIKE '%Deleted%'
                        ) LOOP
                            EXECUTE format('ALTER TABLE %I.%I DROP CONSTRAINT IF EXISTS %I', c.nspname, 'Users', c.conname);
                        END LOOP;
                    END $$;",
                    @"DO $$ BEGIN
                        IF NOT EXISTS (
                            SELECT 1
                            FROM pg_constraint con
                            JOIN pg_class rel ON rel.oid = con.conrelid
                            JOIN pg_namespace nsp ON nsp.oid = rel.relnamespace
                            WHERE nsp.nspname = current_schema()
                              AND rel.relname = 'Users'
                              AND con.conname = 'CK_Users_Status'
                        ) THEN
                            ALTER TABLE ""Users"" ADD CONSTRAINT ""CK_Users_Status"" CHECK (""Status"" IN ('Active', 'Locked', 'Inactive', 'Deleted'));
                        END IF;
                    END $$;",
                    @"CREATE INDEX IF NOT EXISTS ""IX_User_EmailHash"" ON ""Users""(""EmailHash"");",
                    @"ALTER TABLE ""Payments"" ADD COLUMN IF NOT EXISTS ""TransactionId"" VARCHAR(100) NULL;",
                    @"ALTER TABLE ""Movies"" ADD COLUMN IF NOT EXISTS ""TrailerUrl"" VARCHAR(500) NULL;",

                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/_inKs4eeHiI' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Kung Fu Panda%' OR ""Title"" ILIKE '%Panda 4%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/Way9Dexny3w' WHERE ""TrailerUrl"" IS NULL AND ""Title"" ILIKE '%Dune%';",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/W8VekFsJKZc' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE 'Mai%' OR ""Title"" ILIKE '%phim mai%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/ag5d9Su53nA' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Quật Mộ%' OR ""Title"" ILIKE '%Exhuma%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/lV1OOlGwExM' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Godzilla%' OR ""Title"" ILIKE '%Kong%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/a8Gx8wiNbs8' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Avatar 3%' OR ""Title"" ILIKE '%Tro Tàn%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/d9MyW72ELq0' WHERE ""TrailerUrl"" IS NULL AND ""Title"" = 'Avatar';",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/73_1biulkYk' WHERE ""TrailerUrl"" IS NULL AND ""Title"" ILIKE '%Deadpool%';",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/32RAq6JzguY' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Fast%' OR ""Title"" ILIKE '%Furious%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/AbkYj4X_9g4' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Săn Ma%' OR ""Title"" ILIKE '%Ghostbusters%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/4rgYUipGJNo' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Giác Đấu%' OR ""Title"" ILIKE '%Gladiator%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/qEVUtrk8_B4' WHERE ""TrailerUrl"" IS NULL AND ""Title"" ILIKE '%John Wick%';",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/o17MF9vnabg' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Mufasa%' OR ""Title"" ILIKE '%Vua Sư Tử%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/YPY7J-flzE8' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Câm Lặng%' OR ""Title"" ILIKE '%Quiet Place%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/qSu6i2iFMO0' WHERE ""TrailerUrl"" IS NULL AND ""Title"" ILIKE '%Sonic%';",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/shW9i6k8cB0' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Nhện%' OR ""Title"" ILIKE '%Spider%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/kVrqfYjkTdQ' WHERE (""TrailerUrl"" IS NULL OR ""TrailerUrl"" LIKE '%I10q6fj4n3U%') AND ""Title"" ILIKE '%Titanic%';",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/_Z3QKkl1WyM' WHERE ""TrailerUrl"" IS NULL AND (""Title"" ILIKE '%Wakanda%' OR ""Title"" ILIKE '%Báo Đen%');",
                    @"UPDATE ""Movies"" SET ""TrailerUrl"" = 'https://www.youtube.com/embed/jWM0ct-OLsM' WHERE ""TrailerUrl"" IS NULL AND ""Title"" ILIKE '%Zootopia%';",

                    @"CREATE TABLE IF NOT EXISTS ""AuditLogs"" (
                        ""Id"" BIGSERIAL PRIMARY KEY,
                        ""TimestampUtc"" TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
                        ""ActorUsername"" VARCHAR(100) NULL,
                        ""ActorUserId"" INT NULL,
                        ""ActorRole"" VARCHAR(50) NULL,
                        ""Action"" VARCHAR(100) NOT NULL,
                        ""EntityName"" VARCHAR(100) NULL,
                        ""EntityId"" VARCHAR(50) NULL,
                        ""Details"" TEXT NULL,
                        ""IpAddress"" VARCHAR(45) NULL,
                        ""Path"" VARCHAR(200) NULL
                    );",

                    @"CREATE INDEX IF NOT EXISTS ""IX_AuditLog_TimestampUtc"" ON ""AuditLogs""(""TimestampUtc"");",
                    @"CREATE INDEX IF NOT EXISTS ""IX_AuditLog_Action"" ON ""AuditLogs""(""Action"");",
                    @"CREATE INDEX IF NOT EXISTS ""IX_AuditLog_ActorUsername"" ON ""AuditLogs""(""ActorUsername"");",

                    @"CREATE TABLE IF NOT EXISTS ""PasswordResetTokens"" (
                        ""Id"" SERIAL PRIMARY KEY,
                        ""UserId"" INT NOT NULL REFERENCES ""Users""(""UserId"") ON DELETE CASCADE,
                        ""TokenHash"" VARCHAR(64) NOT NULL,
                        ""ExpiresAt"" TIMESTAMPTZ NOT NULL,
                        ""UsedAt"" TIMESTAMPTZ NULL,
                        ""CreatedAt"" TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
                        ""RequestIp"" VARCHAR(45) NULL
                    );",

                    @"DO $$ BEGIN
                        IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Movies' AND column_name = 'ReleaseDate' AND data_type IN ('date', 'timestamp without time zone')) THEN
                            ALTER TABLE ""Movies"" ALTER COLUMN ""ReleaseDate"" TYPE TIMESTAMPTZ USING (""ReleaseDate""::timestamp AT TIME ZONE 'Asia/Ho_Chi_Minh');
                        END IF;
                    END $$;",

                    @"DO $$ BEGIN
                        IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Showtimes' AND column_name = 'StartTime' AND data_type = 'timestamp without time zone') THEN
                            ALTER TABLE ""Showtimes"" ALTER COLUMN ""StartTime"" TYPE TIMESTAMPTZ USING (""StartTime"" AT TIME ZONE 'Asia/Ho_Chi_Minh');
                        END IF;
                    END $$;",

                    @"DO $$ BEGIN
                        IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Tickets' AND column_name = 'BookingTime' AND data_type = 'timestamp without time zone') THEN
                            ALTER TABLE ""Tickets"" ALTER COLUMN ""BookingTime"" TYPE TIMESTAMPTZ USING (""BookingTime"" AT TIME ZONE 'Asia/Ho_Chi_Minh');
                        END IF;
                    END $$;",

                    @"DO $$ BEGIN
                        IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Tickets' AND column_name = 'HeldUntil' AND data_type = 'timestamp without time zone') THEN
                            ALTER TABLE ""Tickets"" ALTER COLUMN ""HeldUntil"" TYPE TIMESTAMPTZ USING (""HeldUntil"" AT TIME ZONE 'Asia/Ho_Chi_Minh');
                        END IF;
                    END $$;",

                    @"DO $$ BEGIN
                        IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Payments' AND column_name = 'PaidAt' AND data_type = 'timestamp without time zone') THEN
                            ALTER TABLE ""Payments"" ALTER COLUMN ""PaidAt"" TYPE TIMESTAMPTZ USING (""PaidAt"" AT TIME ZONE 'Asia/Ho_Chi_Minh');
                        END IF;
                    END $$;",

                    @"CREATE INDEX IF NOT EXISTS ""IX_PasswordResetToken_User_Hash"" ON ""PasswordResetTokens""(""UserId"", ""TokenHash"");",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UX_User_GoogleSubjectId"" ON ""Users""(""GoogleSubjectId"") WHERE ""GoogleSubjectId"" IS NOT NULL;",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UX_Users_Username_Lower"" ON ""Users""(LOWER(""Username""));",
                    @"CREATE INDEX IF NOT EXISTS ""IX_Payments_Status_Pending"" ON ""Payments""(""Status"") WHERE ""Status"" = 'Pending';",

                    // ========== V2 SCHEMA UPGRADE: AgeRating, Theater Tier/Pricing, RoomType/IMAX, Seat Grid, PricingRules, BookingOrders ==========
                    @"ALTER TABLE ""Movies"" ADD COLUMN IF NOT EXISTS ""AgeRating"" VARCHAR(10) NOT NULL DEFAULT 'P';",

                    @"ALTER TABLE ""Theaters"" ADD COLUMN IF NOT EXISTS ""City"" VARCHAR(100) NULL;",
                    @"ALTER TABLE ""Theaters"" ADD COLUMN IF NOT EXISTS ""Tier"" VARCHAR(30) NOT NULL DEFAULT 'Standard';",
                    @"ALTER TABLE ""Theaters"" ADD COLUMN IF NOT EXISTS ""BasePrice"" DECIMAL(18,2) NOT NULL DEFAULT 85000;",
                    @"ALTER TABLE ""Theaters"" ADD COLUMN IF NOT EXISTS ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE;",

                    @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""RoomType"" VARCHAR(30) NOT NULL DEFAULT 'Standard2D';",
                    @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""PriceSurcharge"" DECIMAL(18,2) NOT NULL DEFAULT 0;",
                    @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""RowCount"" INT NOT NULL DEFAULT 5;",
                    @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""ColCount"" INT NOT NULL DEFAULT 10;",
                    @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE;",

                    @"ALTER TABLE ""Seats"" ADD COLUMN IF NOT EXISTS ""RowLabel"" VARCHAR(5) NOT NULL DEFAULT '';",
                    @"ALTER TABLE ""Seats"" ADD COLUMN IF NOT EXISTS ""RowIndex"" INT NOT NULL DEFAULT 0;",
                    @"ALTER TABLE ""Seats"" ADD COLUMN IF NOT EXISTS ""ColIndex"" INT NOT NULL DEFAULT 0;",
                    @"ALTER TABLE ""Seats"" ADD COLUMN IF NOT EXISTS ""CoupleGroupId"" VARCHAR(20) NULL;",
                    @"ALTER TABLE ""Seats"" ADD COLUMN IF NOT EXISTS ""Status"" VARCHAR(20) NOT NULL DEFAULT 'Active';",

                    @"UPDATE ""Seats""
                      SET ""RowLabel"" = LEFT(""SeatNumber"", 1),
                          ""RowIndex"" = ASCII(UPPER(LEFT(""SeatNumber"", 1))) - ASCII('A') + 1,
                          ""ColIndex"" = COALESCE(NULLIF(regexp_replace(""SeatNumber"", '[^0-9]', '', 'g'), '')::INT, 1)
                      WHERE ""RowIndex"" = 0 OR ""ColIndex"" = 0 OR ""RowLabel"" = '';",

                    @"UPDATE ""Rooms"" r
                      SET ""RowCount"" = COALESCE((SELECT MAX(""RowIndex"") FROM ""Seats"" s WHERE s.""RoomId"" = r.""RoomId""), 5),
                          ""ColCount"" = COALESCE((SELECT MAX(""ColIndex"") FROM ""Seats"" s WHERE s.""RoomId"" = r.""RoomId""), 10);",

                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UQ_Seats_Room_SeatNumber"" ON ""Seats""(""RoomId"", ""SeatNumber"");",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UQ_Seats_Room_Coords"" ON ""Seats""(""RoomId"", ""RowIndex"", ""ColIndex"");",

                    @"CREATE TABLE IF NOT EXISTS ""PricingRules"" (
                        ""RuleId"" SERIAL PRIMARY KEY,
                        ""Name"" VARCHAR(150) NOT NULL,
                        ""TheaterId"" INT NULL REFERENCES ""Theaters""(""TheaterId"") ON DELETE CASCADE,
                        ""RoomType"" VARCHAR(30) NULL,
                        ""SeatType"" VARCHAR(20) NULL,
                        ""DayType"" VARCHAR(20) NOT NULL DEFAULT 'All',
                        ""TimeSlot"" VARCHAR(20) NOT NULL DEFAULT 'All',
                        ""AdjustmentAmount"" DECIMAL(18,2) NOT NULL DEFAULT 0,
                        ""Priority"" INT NOT NULL DEFAULT 0,
                        ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE
                    );",

                    @"CREATE TABLE IF NOT EXISTS ""BookingOrders"" (
                        ""BookingOrderId"" SERIAL PRIMARY KEY,
                        ""BookingCode"" VARCHAR(32) NOT NULL,
                        ""QrSignature"" VARCHAR(64) NOT NULL,
                        ""UserId"" INT NOT NULL REFERENCES ""Users""(""UserId"") ON DELETE RESTRICT,
                        ""SoldByStaffId"" INT NULL REFERENCES ""Users""(""UserId"") ON DELETE SET NULL,
                        ""BookingChannel"" VARCHAR(20) NOT NULL DEFAULT 'Online',
                        ""ShowtimeId"" INT NOT NULL REFERENCES ""Showtimes""(""ShowtimeId"") ON DELETE RESTRICT,
                        ""CustomerName"" VARCHAR(500) NULL,
                        ""CustomerEmail"" VARCHAR(500) NULL,
                        ""CustomerPhone"" VARCHAR(30) NULL,
                        ""TotalAmount"" DECIMAL(18,2) NOT NULL DEFAULT 0,
                        ""Status"" VARCHAR(30) NOT NULL DEFAULT 'Pending',
                        ""HeldUntil"" TIMESTAMPTZ NULL,
                        ""CreatedAt"" TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
                        ""ConfirmedAt"" TIMESTAMPTZ NULL,
                        ""TicketEmailSentAt"" TIMESTAMPTZ NULL
                    );",

                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UQ_BookingOrders_Code"" ON ""BookingOrders""(""BookingCode"");",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UQ_BookingOrders_User_Pending"" ON ""BookingOrders""(""UserId"") WHERE ""Status"" = 'Pending' AND ""BookingChannel"" = 'Online';",
                    @"CREATE INDEX IF NOT EXISTS ""IX_BookingOrders_Status_HeldUntil"" ON ""BookingOrders""(""Status"", ""HeldUntil"");",

                    @"ALTER TABLE ""Tickets"" ADD COLUMN IF NOT EXISTS ""BookingOrderId"" INT NULL REFERENCES ""BookingOrders""(""BookingOrderId"") ON DELETE RESTRICT;",
                    @"ALTER TABLE ""Tickets"" ADD COLUMN IF NOT EXISTS ""UnitPrice"" DECIMAL(18,2) NOT NULL DEFAULT 0;",
                    @"ALTER TABLE ""Tickets"" ADD COLUMN IF NOT EXISTS ""CheckedInAt"" TIMESTAMPTZ NULL;",
                    @"ALTER TABLE ""Tickets"" ADD COLUMN IF NOT EXISTS ""CheckedInByUserId"" INT NULL REFERENCES ""Users""(""UserId"") ON DELETE SET NULL;",

                    @"ALTER TABLE ""Payments"" ADD COLUMN IF NOT EXISTS ""BookingOrderId"" INT NULL REFERENCES ""BookingOrders""(""BookingOrderId"") ON DELETE CASCADE;",
                    @"ALTER TABLE ""Payments"" ALTER COLUMN ""TicketId"" DROP NOT NULL;",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UQ_Payments_BookingOrderId"" ON ""Payments""(""BookingOrderId"") WHERE ""BookingOrderId"" IS NOT NULL;",

                    // Backfill AgeRating trên các phim cũ chưa gán hạng tuổi
                    @"UPDATE ""Movies"" SET ""AgeRating"" = 'T18' WHERE ""AgeRating"" = 'P' AND (""Title"" ILIKE '%Dune%' OR ""Title"" ILIKE 'Mai%' OR ""Title"" ILIKE '%Quật Mộ%' OR ""Title"" ILIKE '%John Wick%');",
                    @"UPDATE ""Movies"" SET ""AgeRating"" = 'T16' WHERE ""AgeRating"" = 'P' AND (""Title"" ILIKE '%Deadpool%' OR ""Title"" ILIKE '%Giác Đấu%' OR ""Title"" ILIKE '%Săn Ma%');",
                    @"UPDATE ""Movies"" SET ""AgeRating"" = 'T13' WHERE ""AgeRating"" = 'P' AND (""Title"" ILIKE '%Fast%' OR ""Title"" ILIKE '%Câm Lặng%' OR ""Title"" ILIKE '%Godzilla%' OR ""Title"" ILIKE '%Avatar%' OR ""Title"" ILIKE '%Wakanda%' OR ""Title"" ILIKE '%Nhện%');",

                    // Backfill cụm rạp theo hạng giá (chỉ cập nhật khi đang ở giá mặc định)
                    @"UPDATE ""Theaters"" SET ""City"" = 'TP.HCM', ""Tier"" = 'Flagship', ""BasePrice"" = 95000 WHERE ""Name"" ILIKE '%Nguyễn Huệ%' AND ""Tier"" = 'Standard' AND ""BasePrice"" = 85000;",
                    @"UPDATE ""Theaters"" SET ""City"" = 'Hà Nội', ""Tier"" = 'Flagship', ""BasePrice"" = 90000 WHERE ""Name"" ILIKE '%Hà Đông%' AND ""Tier"" = 'Standard' AND ""BasePrice"" = 85000;",
                    @"UPDATE ""Theaters"" SET ""City"" = 'Đà Nẵng', ""Tier"" = 'Standard', ""BasePrice"" = 80000 WHERE ""Name"" ILIKE '%Đà Nẵng%' AND ""Tier"" = 'Standard' AND ""BasePrice"" = 85000;",
                    @"UPDATE ""Theaters"" SET ""City"" = 'Cần Thơ', ""Tier"" = 'Regional', ""BasePrice"" = 75000 WHERE ""Name"" ILIKE '%Cần Thơ%' AND ""Tier"" = 'Standard' AND ""BasePrice"" = 85000;",
                    @"UPDATE ""Theaters"" SET ""City"" = 'Huế', ""Tier"" = 'Regional', ""BasePrice"" = 70000 WHERE ""Name"" ILIKE '%Huế%' AND ""Tier"" = 'Standard' AND ""BasePrice"" = 85000;",

                    // Backfill phòng IMAX / Dolby Atmos / 3D ở các cụm rạp nếu tất cả phòng đang là Standard2D
                    @"DO $$ BEGIN
                        IF NOT EXISTS (SELECT 1 FROM ""Rooms"" WHERE ""RoomType"" <> 'Standard2D') THEN
                            UPDATE ""Rooms"" SET ""RoomType"" = 'IMAX', ""PriceSurcharge"" = 65000
                            WHERE ""RoomId"" IN (
                                SELECT r.""RoomId"" FROM ""Rooms"" r
                                JOIN ""Theaters"" t ON t.""TheaterId"" = r.""TheaterId""
                                WHERE r.""RoomName"" = 'Phòng 1' AND (t.""Name"" ILIKE '%Nguyễn Huệ%' OR t.""Name"" ILIKE '%Hà Đông%')
                            );
                            UPDATE ""Rooms"" SET ""RoomType"" = 'IMAX', ""PriceSurcharge"" = 60000
                            WHERE ""RoomId"" IN (
                                SELECT r.""RoomId"" FROM ""Rooms"" r
                                JOIN ""Theaters"" t ON t.""TheaterId"" = r.""TheaterId""
                                WHERE r.""RoomName"" = 'Phòng 1' AND t.""Name"" ILIKE '%Đà Nẵng%'
                            );
                            UPDATE ""Rooms"" SET ""RoomType"" = 'DolbyAtmos', ""PriceSurcharge"" = 25000
                            WHERE ""RoomId"" IN (
                                SELECT r.""RoomId"" FROM ""Rooms"" r
                                JOIN ""Theaters"" t ON t.""TheaterId"" = r.""TheaterId""
                                WHERE (r.""RoomName"" = 'Phòng 2' AND (t.""Name"" ILIKE '%Nguyễn Huệ%' OR t.""Name"" ILIKE '%Đà Nẵng%'))
                                   OR (r.""RoomName"" = 'Phòng 1' AND t.""Name"" ILIKE '%Huế%')
                            );
                            UPDATE ""Rooms"" SET ""RoomType"" = '3D', ""PriceSurcharge"" = 20000
                            WHERE ""RoomId"" IN (
                                SELECT r.""RoomId"" FROM ""Rooms"" r
                                JOIN ""Theaters"" t ON t.""TheaterId"" = r.""TheaterId""
                                WHERE (r.""RoomName"" = 'Phòng 2' AND t.""Name"" ILIKE '%Hà Đông%')
                                   OR (r.""RoomName"" = 'Phòng 1' AND t.""Name"" ILIKE '%Cần Thơ%')
                            );
                        END IF;
                    END $$;",

                    // Seed PricingRules mặc định nếu bảng trống
                    @"DO $$ BEGIN
                        IF NOT EXISTS (SELECT 1 FROM ""PricingRules"") THEN
                            INSERT INTO ""PricingRules"" (""Name"", ""TheaterId"", ""RoomType"", ""SeatType"", ""DayType"", ""TimeSlot"", ""AdjustmentAmount"", ""Priority"", ""IsActive"") VALUES
                            ('Suất sáng trước 12h (-10k)', NULL, NULL, NULL, 'All', 'Morning', -10000, 10, TRUE),
                            ('Suất tối từ 17h (+10k)', NULL, NULL, NULL, 'All', 'Evening', 10000, 10, TRUE),
                            ('Phụ thu Cuối tuần T7-CN (+15k)', NULL, NULL, NULL, 'Weekend', 'All', 15000, 20, TRUE),
                            ('Phụ thu Ghế VIP (+15k)', NULL, NULL, 'VIP', 'All', 'All', 15000, 30, TRUE),
                            ('Phụ thu thêm VIP phòng IMAX (+5k)', NULL, 'IMAX', 'VIP', 'All', 'All', 5000, 40, TRUE),
                            ('Phụ thu Ghế Đôi Couple (+25k/ghế)', NULL, NULL, 'Couple', 'All', 'All', 25000, 30, TRUE);
                        END IF;
                    END $$;",

                    // Đồng bộ giá các suất chiếu tương lai của phòng IMAX/Dolby/3D nếu vẫn còn ở mức giá đồng nhất cũ (<= 110k)
                    @"UPDATE ""Showtimes"" s
                      SET ""Price"" = GREATEST(45000,
                          t.""BasePrice"" + r.""PriceSurcharge""
                          + CASE WHEN EXTRACT(DOW FROM (s.""StartTime"" AT TIME ZONE 'Asia/Ho_Chi_Minh')) IN (0, 6) THEN 15000 ELSE 0 END
                          + CASE WHEN EXTRACT(HOUR FROM (s.""StartTime"" AT TIME ZONE 'Asia/Ho_Chi_Minh')) < 12 THEN -10000
                                 WHEN EXTRACT(HOUR FROM (s.""StartTime"" AT TIME ZONE 'Asia/Ho_Chi_Minh')) >= 17 THEN 10000
                                 ELSE 0 END)
                      FROM ""Rooms"" r
                      JOIN ""Theaters"" t ON t.""TheaterId"" = r.""TheaterId""
                      WHERE s.""RoomId"" = r.""RoomId""
                        AND s.""StartTime"" >= NOW()
                        AND (
                            (r.""RoomType"" = 'IMAX' AND s.""Price"" <= 115000)
                            OR (r.""RoomType"" IN ('DolbyAtmos', '3D', '4DX') AND s.""Price"" < (t.""BasePrice"" + r.""PriceSurcharge"" - 15000))
                        );",

                    // ========== V3 SCHEMA UPGRADE: ComboItems, BookingOrderCombos, MovieReviews ==========
                    @"CREATE TABLE IF NOT EXISTS ""ComboItems"" (
                        ""ComboItemId"" SERIAL PRIMARY KEY,
                        ""Name"" VARCHAR(150) NOT NULL,
                        ""Description"" VARCHAR(500) NULL,
                        ""Price"" DECIMAL(18,2) NOT NULL DEFAULT 0,
                        ""ImageUrl"" VARCHAR(500) NULL,
                        ""Category"" VARCHAR(30) NOT NULL DEFAULT 'Combo',
                        ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
                        ""DisplayOrder"" INT NOT NULL DEFAULT 0
                    );",

                    @"CREATE TABLE IF NOT EXISTS ""BookingOrderCombos"" (
                        ""BookingOrderComboId"" SERIAL PRIMARY KEY,
                        ""BookingOrderId"" INT NOT NULL REFERENCES ""BookingOrders""(""BookingOrderId"") ON DELETE CASCADE,
                        ""ComboItemId"" INT NOT NULL REFERENCES ""ComboItems""(""ComboItemId"") ON DELETE RESTRICT,
                        ""Quantity"" INT NOT NULL DEFAULT 1,
                        ""UnitPrice"" DECIMAL(18,2) NOT NULL DEFAULT 0
                    );",
                    @"CREATE INDEX IF NOT EXISTS ""IX_BookingOrderCombos_OrderId"" ON ""BookingOrderCombos""(""BookingOrderId"");",

                    @"DO $$ BEGIN
                        IF NOT EXISTS (SELECT 1 FROM ""ComboItems"") THEN
                            INSERT INTO ""ComboItems"" (""Name"", ""Description"", ""Price"", ""Category"", ""IsActive"", ""DisplayOrder"") VALUES
                            ('Combo Solo (1 Bắp + 1 Nước)', '1 Bắp rang bơ vị truyền thống/caramel + 1 Nước ngọt lớn 32oz', 79000, 'Combo', TRUE, 1),
                            ('Combo Couple (1 Bắp Lớn + 2 Nước)', '1 Bắp rang bơ lớn + 2 Nước ngọt lớn 32oz dành cho 2 người', 119000, 'Combo', TRUE, 2),
                            ('Combo IMAX Family (2 Bắp Lớn + 4 Nước)', '2 Bắp rang bơ lớn + 4 Nước ngọt lớn cho gia đình/nhóm bạn', 199000, 'Combo', TRUE, 3),
                            ('Bắp Rang Bơ Caramel (Lớn)', 'Bắp Mỹ rang bơ phủ caramel giòn thơm cỡ lớn', 55000, 'Popcorn', TRUE, 4),
                            ('Nước Ngọt Tươi (Pepsi/Coca Lớn)', 'Nước ngọt tươi mát lạnh ly lớn 32oz', 35000, 'Drink', TRUE, 5);
                        END IF;
                    END $$;",

                    @"CREATE TABLE IF NOT EXISTS ""MovieReviews"" (
                        ""ReviewId"" SERIAL PRIMARY KEY,
                        ""MovieId"" INT NOT NULL REFERENCES ""Movies""(""MovieId"") ON DELETE CASCADE,
                        ""UserId"" INT NOT NULL REFERENCES ""Users""(""UserId"") ON DELETE CASCADE,
                        ""BookingOrderId"" INT NULL REFERENCES ""BookingOrders""(""BookingOrderId"") ON DELETE SET NULL,
                        ""Rating"" INT NOT NULL DEFAULT 5,
                        ""Comment"" VARCHAR(1000) NULL,
                        ""IsVerifiedPurchase"" BOOLEAN NOT NULL DEFAULT TRUE,
                        ""CreatedAt"" TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
                        ""UpdatedAt"" TIMESTAMPTZ NULL,
                        ""IsHidden"" BOOLEAN NOT NULL DEFAULT FALSE,
                        CONSTRAINT ""CK_MovieReviews_Rating"" CHECK (""Rating"" >= 1 AND ""Rating"" <= 5)
                    );",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ""UQ_MovieReviews_Movie_User"" ON ""MovieReviews""(""MovieId"", ""UserId"");"
                };

                if (!context.Database.SqlQueryRaw<int>("""SELECT "Version" AS "Value" FROM "CinemaSchema" """).Contains(1))
                {
                    // Install the old baseline only on a database that predates it.
                    if (!context.Database.SqlQueryRaw<bool>("""
                        SELECT to_regclass('"AuditLogs"') IS NOT NULL AND EXISTS (
                            SELECT FROM information_schema.columns WHERE table_schema = current_schema()
                            AND table_name = 'Users' AND column_name = 'EmailHash') AS "Value"
                        """).Single())
                    {
                        foreach (var sql in statements) context.Database.ExecuteSqlRaw(sql);
                    }
                    context.Database.ExecuteSqlRaw(SchemaHealthCheck.VersionOne);
                }
                if (!context.Database.SqlQueryRaw<bool>(SchemaHealthCheck.Query).Single())
                    throw new InvalidOperationException("CinemaHub schema is incomplete.");

                var adminInitPassword = config["Admin:InitialPassword"] ?? Environment.GetEnvironmentVariable("ADMIN_INITIAL_PASSWORD");
                var adminRole = context.Roles.FirstOrDefault(r => r.RoleName == "Admin");
                if (adminRole == null)
                {
                    adminRole = new CinemaManagement.Models.Role { RoleName = "Admin" };
                    context.Roles.Add(adminRole);
                    context.SaveChanges();
                }

                var adminUser = context.Users.FirstOrDefault(u => u.Username.ToLower() == "admin");
                if (string.IsNullOrEmpty(adminUser?.PasswordHash) &&
                    (string.IsNullOrWhiteSpace(adminInitPassword) || adminInitPassword.Length < 8 ||
                     adminInitPassword.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Cần ADMIN_INITIAL_PASSWORD để khởi tạo Admin.");

                if (adminUser == null)
                {
                    adminUser = new CinemaManagement.Models.User
                    {
                        Username = "admin",
                        FullName = "Quản Trị Viên CinemaHub",
                        Email = "admin@cinemahub.vn",
                        EmailHash = piiService.ComputeEmailHash("admin@cinemahub.vn"),
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminInitPassword!),
                        RoleId = adminRole.RoleId,
                        Status = "Active",
                        EmailConfirmed = true,
                        SecurityStamp = Guid.NewGuid().ToString("N")
                    };
                    context.Users.Add(adminUser);
                    context.SaveChanges();
                    Log.Information("🔐 Đã khởi tạo tài khoản admin ban đầu (Username: admin).");
                }
                else if (string.IsNullOrEmpty(adminUser.PasswordHash))
                {
                    // Chỉ gán mật khẩu nếu tài khoản admin chưa từng có PasswordHash
                    adminUser.PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminInitPassword!);
                    if (string.IsNullOrEmpty(adminUser.EmailHash)) adminUser.EmailHash = piiService.ComputeEmailHash(adminUser.Email);
                    adminUser.SecurityStamp = Guid.NewGuid().ToString("N");
                    context.SaveChanges();
                    Log.Information("🔐 Đã gán mật khẩu khởi tạo cho tài khoản admin vì chưa có mật khẩu.");
                }
                else
                {
                    Log.Information("ℹ️ Tài khoản admin đã tồn tại. Bảo lưu toàn vẹn mật khẩu và trạng thái quản trị viên.");
                }

                // Tự động đồng bộ EmailHash & migrate PII khi xoay khóa PII_MASTER_KEY
                var allUsersWithEmail = context.Users.Where(u => u.Email != null).ToList();
                int rotatedCount = 0;
                foreach (var u in allUsersWithEmail)
                {
                    var expectedHash = piiService.ComputeEmailHash(u.Email);
                    if (!string.Equals(u.EmailHash, expectedHash, StringComparison.Ordinal))
                    {
                        u.EmailHash = expectedHash;
                        context.Entry(u).Property(x => x.Email).IsModified = true;
                        if (u.FullName != null)
                        {
                            context.Entry(u).Property(x => x.FullName).IsModified = true;
                        }
                        rotatedCount++;
                    }
                }
                if (rotatedCount > 0)
                {
                    context.SaveChanges();
                    Log.Information("🔐 Đã đồng bộ EmailHash & mã hóa lại PII cho {Count} tài khoản người dùng.", rotatedCount);
                }

                transaction.Commit();
                Log.Information("✅ PostgreSQL schema (TIMESTAMPTZ + Auth + DataProtection) đã sẵn sàng.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, ">>> Lỗi khi khởi tạo/nâng cấp PostgreSQL schema");
                throw;
            }
        }
    }
}
