-- =======================================================
-- CINEMA MANAGEMENT — FULL DATABASE SCRIPT (POSTGRESQL)
-- Bản hoàn chỉnh: schema + constraints + indexes tối ưu + seed data
-- Đã sửa: ngày tháng khớp thời điểm hiện tại, cơ chế giữ ghế, FK an toàn
-- =======================================================

-- =======================================================
-- 1. DROP EXISTING TABLES
-- =======================================================
SET TIME ZONE 'Asia/Ho_Chi_Minh';

DROP TABLE IF EXISTS "PasswordResetTokens" CASCADE;
DROP TABLE IF EXISTS "DataProtectionKeys" CASCADE;
DROP TABLE IF EXISTS "MovieReviews" CASCADE;
DROP TABLE IF EXISTS "BookingOrderCombos" CASCADE;
DROP TABLE IF EXISTS "ComboItems" CASCADE;
DROP TABLE IF EXISTS "Payments" CASCADE;
DROP TABLE IF EXISTS "Tickets" CASCADE;
DROP TABLE IF EXISTS "BookingOrders" CASCADE;
DROP TABLE IF EXISTS "PricingRules" CASCADE;
DROP TABLE IF EXISTS "Showtimes" CASCADE;
DROP TABLE IF EXISTS "Seats" CASCADE;
DROP TABLE IF EXISTS "Rooms" CASCADE;
DROP TABLE IF EXISTS "Theaters" CASCADE;
DROP TABLE IF EXISTS "MovieGenres" CASCADE;
DROP TABLE IF EXISTS "Movies" CASCADE;
DROP TABLE IF EXISTS "Genres" CASCADE;
DROP TABLE IF EXISTS "Users" CASCADE;
DROP TABLE IF EXISTS "Roles" CASCADE;

-- =======================================================
-- 2. CREATE TABLES
-- =======================================================

-- Roles
CREATE TABLE "Roles" (
    "RoleId"   SERIAL PRIMARY KEY,
    "RoleName" VARCHAR(50) NOT NULL UNIQUE
);

-- Users
CREATE TABLE "Users" (
    "UserId"          SERIAL PRIMARY KEY,
    "Username"        VARCHAR(50)  NOT NULL UNIQUE,
    "PasswordHash"    VARCHAR(255) NULL,
    "FullName"        VARCHAR(100),
    "Email"           VARCHAR(150),
    "GoogleSubjectId" VARCHAR(100) NULL,
    "EmailConfirmed"  BOOLEAN      NOT NULL DEFAULT FALSE,
    "SecurityStamp"   VARCHAR(64)  NOT NULL DEFAULT md5(random()::text || clock_timestamp()::text),
    "RoleId"          INT          NOT NULL,
    "Status"          VARCHAR(20)  DEFAULT 'Active',
    CONSTRAINT "FK_Users_Roles" FOREIGN KEY ("RoleId") REFERENCES "Roles"("RoleId"),
    CONSTRAINT "CK_Users_Status" CHECK ("Status" IN ('Active', 'Locked', 'Inactive', 'Deleted'))
);

-- DataProtectionKeys
CREATE TABLE "DataProtectionKeys" (
    "Id"           SERIAL PRIMARY KEY,
    "FriendlyName" TEXT NULL,
    "Xml"          TEXT NULL
);

-- PasswordResetTokens
CREATE TABLE "PasswordResetTokens" (
    "Id"        SERIAL PRIMARY KEY,
    "UserId"    INT         NOT NULL REFERENCES "Users"("UserId") ON DELETE CASCADE,
    "TokenHash" VARCHAR(64) NOT NULL,
    "ExpiresAt" TIMESTAMPTZ NOT NULL,
    "UsedAt"    TIMESTAMPTZ NULL,
    "CreatedAt" TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "RequestIp" VARCHAR(45) NULL
);

-- Genres
CREATE TABLE "Genres" (
    "GenreId"   SERIAL PRIMARY KEY,
    "GenreName" VARCHAR(100) NOT NULL UNIQUE
);

-- Movies
CREATE TABLE "Movies" (
    "MovieId"     SERIAL PRIMARY KEY,
    "Title"       VARCHAR(200) NOT NULL,
    "Duration"    INT          NOT NULL,
    "Description" TEXT,
    "ReleaseDate" TIMESTAMPTZ,
    "PosterUrl"   VARCHAR(500),
    "BannerUrl"   VARCHAR(500),
    "TrailerUrl"  VARCHAR(500),
    "AgeRating"   VARCHAR(10)  NOT NULL DEFAULT 'P',
    "Status"      VARCHAR(50)  DEFAULT 'Now Showing',
    CONSTRAINT "CK_Movies_Duration" CHECK ("Duration" > 0),
    CONSTRAINT "CK_Movies_AgeRating" CHECK ("AgeRating" IN ('P', 'K', 'T13', 'T16', 'T18')),
    CONSTRAINT "CK_Movies_Status" CHECK ("Status" IN ('Now Showing', 'Coming Soon', 'Ended'))
);

-- MovieGenres
CREATE TABLE "MovieGenres" (
    "MovieId" INT NOT NULL,
    "GenreId" INT NOT NULL,
    CONSTRAINT "PK_MovieGenres" PRIMARY KEY ("MovieId", "GenreId"),
    CONSTRAINT "FK_MovieGenres_Movies" FOREIGN KEY ("MovieId") REFERENCES "Movies"("MovieId") ON DELETE CASCADE,
    CONSTRAINT "FK_MovieGenres_Genres" FOREIGN KEY ("GenreId") REFERENCES "Genres"("GenreId") ON DELETE CASCADE
);

-- Theaters
CREATE TABLE "Theaters" (
    "TheaterId" SERIAL PRIMARY KEY,
    "Name"      VARCHAR(150)  NOT NULL,
    "Address"   VARCHAR(255),
    "City"      VARCHAR(100),
    "Tier"      VARCHAR(30)   NOT NULL DEFAULT 'Standard',
    "BasePrice" DECIMAL(18,2) NOT NULL DEFAULT 85000,
    "IsActive"  BOOLEAN       NOT NULL DEFAULT TRUE
);

-- Rooms
CREATE TABLE "Rooms" (
    "RoomId"         SERIAL PRIMARY KEY,
    "TheaterId"      INT           NOT NULL,
    "RoomName"       VARCHAR(50),
    "SeatCount"      INT           NOT NULL,
    "RoomType"       VARCHAR(30)   NOT NULL DEFAULT 'Standard2D',
    "PriceSurcharge" DECIMAL(18,2) NOT NULL DEFAULT 0,
    "RowCount"       INT           NOT NULL DEFAULT 5,
    "ColCount"       INT           NOT NULL DEFAULT 10,
    "IsActive"       BOOLEAN       NOT NULL DEFAULT TRUE,
    CONSTRAINT "FK_Rooms_Theaters" FOREIGN KEY ("TheaterId") REFERENCES "Theaters"("TheaterId") ON DELETE CASCADE
);

-- Seats
CREATE TABLE "Seats" (
    "SeatId"        SERIAL PRIMARY KEY,
    "SeatNumber"    VARCHAR(10) NOT NULL,
    "RowLabel"      VARCHAR(5)  NOT NULL DEFAULT '',
    "RowIndex"      INT         NOT NULL DEFAULT 0,
    "ColIndex"      INT         NOT NULL DEFAULT 0,
    "SeatType"      VARCHAR(20) NOT NULL DEFAULT 'Standard',
    "CoupleGroupId" VARCHAR(20) NULL,
    "Status"        VARCHAR(20) NOT NULL DEFAULT 'Active',
    "RoomId"        INT         NOT NULL,
    CONSTRAINT "FK_Seats_Rooms" FOREIGN KEY ("RoomId") REFERENCES "Rooms"("RoomId") ON DELETE CASCADE,
    CONSTRAINT "CK_Seats_Type" CHECK ("SeatType" IN ('Standard', 'VIP', 'Couple')),
    CONSTRAINT "CK_Seats_Status" CHECK ("Status" IN ('Active', 'Maintenance', 'Disabled'))
);

CREATE UNIQUE INDEX "UQ_Seats_Room_SeatNumber" ON "Seats"("RoomId", "SeatNumber");
CREATE UNIQUE INDEX "UQ_Seats_Room_Coords" ON "Seats"("RoomId", "RowIndex", "ColIndex");

-- PricingRules
CREATE TABLE "PricingRules" (
    "RuleId"           SERIAL PRIMARY KEY,
    "Name"             VARCHAR(150)  NOT NULL,
    "TheaterId"        INT           NULL REFERENCES "Theaters"("TheaterId") ON DELETE CASCADE,
    "RoomType"         VARCHAR(30)   NULL,
    "SeatType"         VARCHAR(20)   NULL,
    "DayType"          VARCHAR(20)   NOT NULL DEFAULT 'All',
    "TimeSlot"         VARCHAR(20)   NOT NULL DEFAULT 'All',
    "AdjustmentAmount" DECIMAL(18,2) NOT NULL DEFAULT 0,
    "Priority"         INT           NOT NULL DEFAULT 0,
    "IsActive"         BOOLEAN       NOT NULL DEFAULT TRUE
);

-- Showtimes
CREATE TABLE "Showtimes" (
    "ShowtimeId" SERIAL PRIMARY KEY,
    "MovieId"    INT           NOT NULL,
    "RoomId"     INT           NOT NULL,
    "StartTime"  TIMESTAMPTZ   NOT NULL,
    "Price"      DECIMAL(18,2) NOT NULL,
    CONSTRAINT "FK_Showtimes_Movies" FOREIGN KEY ("MovieId") REFERENCES "Movies"("MovieId") ON DELETE RESTRICT,
    CONSTRAINT "FK_Showtimes_Rooms"  FOREIGN KEY ("RoomId")  REFERENCES "Rooms"("RoomId") ON DELETE RESTRICT,
    CONSTRAINT "CK_Showtimes_Price" CHECK ("Price" > 0)
);

-- BookingOrders
CREATE TABLE "BookingOrders" (
    "BookingOrderId"   SERIAL PRIMARY KEY,
    "BookingCode"      VARCHAR(32)   NOT NULL,
    "QrSignature"      VARCHAR(64)   NOT NULL,
    "UserId"           INT           NOT NULL REFERENCES "Users"("UserId") ON DELETE RESTRICT,
    "SoldByStaffId"    INT           NULL REFERENCES "Users"("UserId") ON DELETE SET NULL,
    "BookingChannel"   VARCHAR(20)   NOT NULL DEFAULT 'Online',
    "ShowtimeId"       INT           NOT NULL REFERENCES "Showtimes"("ShowtimeId") ON DELETE RESTRICT,
    "CustomerName"     VARCHAR(500)  NULL,
    "CustomerEmail"    VARCHAR(500)  NULL,
    "CustomerPhone"    VARCHAR(30)   NULL,
    "TotalAmount"      DECIMAL(18,2) NOT NULL DEFAULT 0,
    "Status"           VARCHAR(30)   NOT NULL DEFAULT 'Pending',
    "HeldUntil"        TIMESTAMPTZ   NULL,
    "CreatedAt"        TIMESTAMPTZ   NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "ConfirmedAt"      TIMESTAMPTZ   NULL,
    "TicketEmailSentAt" TIMESTAMPTZ  NULL
);

CREATE UNIQUE INDEX "UQ_BookingOrders_Code" ON "BookingOrders"("BookingCode");
CREATE UNIQUE INDEX "UQ_BookingOrders_User_Pending" ON "BookingOrders"("UserId") WHERE "Status" = 'Pending' AND "BookingChannel" = 'Online';
CREATE INDEX "IX_BookingOrders_Status_HeldUntil" ON "BookingOrders"("Status", "HeldUntil");

-- Tickets
CREATE TABLE "Tickets" (
    "TicketId"        SERIAL PRIMARY KEY,
    "BookingOrderId"  INT           NULL REFERENCES "BookingOrders"("BookingOrderId") ON DELETE RESTRICT,
    "ShowtimeId"      INT           NOT NULL,
    "SeatId"          INT           NULL,
    "UserId"          INT           NOT NULL,
    "BookingTime"     TIMESTAMPTZ   DEFAULT CURRENT_TIMESTAMP,
    "HeldUntil"       TIMESTAMPTZ   NULL,
    "Status"          VARCHAR(50)   DEFAULT 'Booked',
    "UnitPrice"       DECIMAL(18,2) NOT NULL DEFAULT 0,
    "CheckedInAt"     TIMESTAMPTZ   NULL,
    "CheckedInByUserId" INT         NULL REFERENCES "Users"("UserId") ON DELETE SET NULL,
    CONSTRAINT "FK_Tickets_Showtimes" FOREIGN KEY ("ShowtimeId") REFERENCES "Showtimes"("ShowtimeId"),
    CONSTRAINT "FK_Tickets_Seats"     FOREIGN KEY ("SeatId")     REFERENCES "Seats"("SeatId"),
    CONSTRAINT "FK_Tickets_Users"     FOREIGN KEY ("UserId")     REFERENCES "Users"("UserId"),
    CONSTRAINT "CK_Tickets_Status" CHECK ("Status" IN ('Pending', 'Booked', 'Cancelled', 'Expired'))
);

CREATE UNIQUE INDEX "UQ_Ticket_Showtime_Seat" ON "Tickets"("ShowtimeId", "SeatId") WHERE "Status" IN ('Booked', 'Pending');

-- Payments
CREATE TABLE "Payments" (
    "PaymentId"      SERIAL PRIMARY KEY,
    "Amount"         DECIMAL(18,2) NOT NULL DEFAULT 0,
    "Method"         VARCHAR(50)   NOT NULL DEFAULT 'Cash',
    "Status"         VARCHAR(50)   NOT NULL DEFAULT 'Pending',
    "TransactionId"  VARCHAR(100)  NULL,
    "PaidAt"         TIMESTAMPTZ   NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "TicketId"       INT           NULL UNIQUE,
    "BookingOrderId" INT           NULL,
    CONSTRAINT "FK_Payments_Tickets" FOREIGN KEY ("TicketId") REFERENCES "Tickets"("TicketId") ON DELETE CASCADE,
    CONSTRAINT "FK_Payments_BookingOrders" FOREIGN KEY ("BookingOrderId") REFERENCES "BookingOrders"("BookingOrderId") ON DELETE CASCADE
);

CREATE UNIQUE INDEX "UQ_Payments_BookingOrderId" ON "Payments"("BookingOrderId") WHERE "BookingOrderId" IS NOT NULL;

-- ComboItems (F&B)
CREATE TABLE "ComboItems" (
    "ComboItemId"  SERIAL PRIMARY KEY,
    "Name"         VARCHAR(150)  NOT NULL,
    "Description"  VARCHAR(500)  NULL,
    "Price"        DECIMAL(18,2) NOT NULL DEFAULT 0,
    "ImageUrl"     VARCHAR(500)  NULL,
    "Category"     VARCHAR(30)   NOT NULL DEFAULT 'Combo',
    "IsActive"     BOOLEAN       NOT NULL DEFAULT TRUE,
    "DisplayOrder" INT           NOT NULL DEFAULT 0
);

-- BookingOrderCombos
CREATE TABLE "BookingOrderCombos" (
    "BookingOrderComboId" SERIAL PRIMARY KEY,
    "BookingOrderId"      INT           NOT NULL REFERENCES "BookingOrders"("BookingOrderId") ON DELETE CASCADE,
    "ComboItemId"         INT           NOT NULL REFERENCES "ComboItems"("ComboItemId") ON DELETE RESTRICT,
    "Quantity"            INT           NOT NULL DEFAULT 1,
    "UnitPrice"           DECIMAL(18,2) NOT NULL DEFAULT 0
);
CREATE INDEX "IX_BookingOrderCombos_OrderId" ON "BookingOrderCombos"("BookingOrderId");

-- MovieReviews (Verified purchase)
CREATE TABLE "MovieReviews" (
    "ReviewId"           SERIAL PRIMARY KEY,
    "MovieId"            INT           NOT NULL REFERENCES "Movies"("MovieId") ON DELETE CASCADE,
    "UserId"             INT           NOT NULL REFERENCES "Users"("UserId") ON DELETE CASCADE,
    "BookingOrderId"     INT           NULL REFERENCES "BookingOrders"("BookingOrderId") ON DELETE SET NULL,
    "Rating"             INT           NOT NULL DEFAULT 5,
    "Comment"            VARCHAR(1000) NULL,
    "IsVerifiedPurchase" BOOLEAN       NOT NULL DEFAULT TRUE,
    "CreatedAt"          TIMESTAMPTZ   NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"          TIMESTAMPTZ   NULL,
    "IsHidden"           BOOLEAN       NOT NULL DEFAULT FALSE,
    CONSTRAINT "CK_MovieReviews_Rating" CHECK ("Rating" >= 1 AND "Rating" <= 5)
);
CREATE UNIQUE INDEX "UQ_MovieReviews_Movie_User" ON "MovieReviews"("MovieId", "UserId");

-- =======================================================
-- 3. INDEXES
-- =======================================================
CREATE INDEX "IX_Showtimes_MovieId" ON "Showtimes"("MovieId");
CREATE INDEX "IX_Showtimes_RoomId" ON "Showtimes"("RoomId");
CREATE INDEX "IX_Showtimes_StartTime" ON "Showtimes"("StartTime");
CREATE INDEX "IX_Rooms_TheaterId" ON "Rooms"("TheaterId");
CREATE INDEX "IX_Seats_RoomId" ON "Seats"("RoomId");
CREATE INDEX "IX_Tickets_ShowtimeId" ON "Tickets"("ShowtimeId");
CREATE INDEX "IX_Tickets_UserId" ON "Tickets"("UserId");
CREATE INDEX "IX_Tickets_SeatId" ON "Tickets"("SeatId");
CREATE INDEX "IX_Tickets_BookingTime" ON "Tickets"("BookingTime");
CREATE INDEX "IX_Payments_TicketId" ON "Payments"("TicketId");
CREATE INDEX "IX_Payments_PaidAt" ON "Payments"("PaidAt");
CREATE INDEX "IX_Users_RoleId" ON "Users"("RoleId");
CREATE UNIQUE INDEX "IX_User_Username" ON "Users"("Username");
CREATE UNIQUE INDEX "UX_Users_Username_Lower" ON "Users"(LOWER("Username"));
CREATE INDEX "IX_User_Email" ON "Users"("Email");
CREATE UNIQUE INDEX "UX_Users_Email_Lower" ON "Users"(LOWER("Email")) WHERE "Email" IS NOT NULL AND "Email" <> '';
CREATE UNIQUE INDEX "UX_User_GoogleSubjectId" ON "Users"("GoogleSubjectId") WHERE "GoogleSubjectId" IS NOT NULL;
CREATE INDEX "IX_PasswordResetToken_User_Hash" ON "PasswordResetTokens"("UserId", "TokenHash");
CREATE INDEX "IX_Showtime_MovieId_StartTime" ON "Showtimes"("MovieId", "StartTime");
CREATE INDEX "IX_Ticket_UserId_BookingTime" ON "Tickets"("UserId", "BookingTime");
CREATE INDEX "IX_Movies_Status" ON "Movies"("Status");
CREATE INDEX "IX_Tickets_Pending_HeldUntil" ON "Tickets"("HeldUntil") WHERE "Status" = 'Pending';
CREATE INDEX "IX_Payments_Status_Pending" ON "Payments"("Status") WHERE "Status" = 'Pending';

-- =======================================================
-- 4. SEED DATA
-- =======================================================

-- Roles
INSERT INTO "Roles" ("RoleName") VALUES ('Admin'), ('Staff'), ('Customer');

-- Admin User (Pass: Admin@123)
INSERT INTO "Users" ("Username", "PasswordHash", "FullName", "Email", "RoleId", "Status")
VALUES ('admin', '$2a$11$V.Co51b1VTU8zRBPdCcMUeYFNuCBgiTGoyngz5kPfWe3iyFC1AcKq', 'Nguyễn Đức Mạnh', 'necma2005@gmail.com', 1, 'Active');

-- Genres
INSERT INTO "Genres" ("GenreName")
VALUES ('Hành động'), ('Hài hước'), ('Tâm lý'), ('Kinh dị'), ('Khoa học viễn tưởng'), ('Hoạt hình');

-- Movies (đã sửa: Godzilla x Kong có ReleaseDate tương lai đúng logic "Coming Soon";
-- thêm 2 phim Coming Soon mới cho tháng 10 và 12/2026)
INSERT INTO "Movies" ("Title", "Duration", "Description", "ReleaseDate", "PosterUrl", "BannerUrl", "TrailerUrl", "AgeRating", "Status")
VALUES
('Kung Fu Panda 4', 94, 'Sau khi được chọn làm Thủ Lĩnh Tinh Thần của Thung Lũng Bình Yên, Po cần tìm và huấn luyện một chiến binh Rồng mới, trong khi một kẻ thù độc ác mới là Tắc Kè Bông Chameleon đang nhăm nhe triệu hồi tất cả những kẻ phản diện từ quá khứ.', '2024-03-08', '/img/movies/kungfupanda4.jpg', '/img/movies/kungfupanda4-banner.jpg', 'https://www.youtube.com/embed/_inKs4eeHiI', 'P', 'Now Showing'),
('Dune: Phần 2', 166, 'Paul Atreides hội ngộ cùng Chani và người Fremen khi anh tìm cách trả thù những kẻ đã hủy diệt gia đình mình. Đối mặt với sự lựa chọn giữa tình yêu của đời mình và số phận của vũ trụ, Paul cố gắng ngăn chặn một tương lai khủng khiếp mà chỉ anh mới có thể thấy trước.', '2024-03-01', '/img/movies/dune2.jpg', '/img/movies/dune2-banner.jpg', 'https://www.youtube.com/embed/Way9Dexny3w', 'T18', 'Now Showing'),
('Mai', 131, 'Mai là câu chuyện tình cảm nhẹ nhàng nhưng chứa đựng nhiều góc khuất tâm lý sâu sắc xoay quanh cuộc đời của một người phụ nữ tên Mai, người luôn nỗ lực vượt lên số phận và định kiến xã hội để tìm kiếm hạnh phúc đích thực.', '2024-02-10', '/img/movies/mai.jpg', '/img/movies/mai-banner.jpg', 'https://www.youtube.com/embed/W8VekFsJKZc', 'T18', 'Now Showing'),
('Quật Mộ Trùng Ma', 134, 'Hai pháp sư, một thầy phong thủy và một người chôn cất cùng nhau hợp tác để khai quật một ngôi mộ bí ẩn của một gia đình giàu có ở Mỹ, vô tình giải phóng một thế lực tà ác đáng sợ ẩn giấu bên dưới.', '2024-03-15', '/img/movies/quatmotrungma.jpg', '/img/movies/quatmotrungma-banner.jpg', 'https://www.youtube.com/embed/ag5d9Su53nA', 'T18', 'Now Showing'),
('Godzilla x Kong', 115, 'Godzilla và Kong phải gạt bỏ những bất hòa xưa cũ để cùng nhau hợp tác chống lại một mối đe dọa khổng lồ mới từ bên trong Trái Đất Rỗng, đe dọa sự tồn vong của cả hai loài và toàn nhân loại.', '2026-11-20', '/img/movies/godzillaxkong.jpg', '/img/movies/godzillaxkong-banner.jpg', 'https://www.youtube.com/embed/lV1OOlGwExM', 'T13', 'Coming Soon'),
('Avatar', 162, 'Một cựu thủy quân lục chiến bị liệt được phái đến hành tinh Pandora để thực hiện một nhiệm vụ đặc biệt, nhưng anh đã yêu một cô gái bản địa người Na''vi và phải chiến đấu để bảo vệ hành tinh quê hương của cô.', '2009-12-18', '/img/movies/avatar.jpg', '/img/movies/avatar-banner.jpg', 'https://www.youtube.com/embed/d9MyW72ELq0', 'T13', 'Now Showing'),
('Deadpool 2', 119, 'Deadpool phải thành lập một nhóm dị nhân mang tên X-Force để bảo vệ một cậu bé dị nhân trẻ tuổi khỏi Cable, một người lính đi xuyên thời gian.', '2018-05-18', '/img/movies/deadpool2.jpg', '/img/movies/deadpool2-banner.jpg', 'https://www.youtube.com/embed/73_1biulkYk', 'T16', 'Now Showing'),
('Fast & Furious 10', 141, 'Dom Toretto và gia đình của mình phải đối mặt với đối thủ nguy hiểm nhất từ trước đến nay: một kẻ thù đầy thù hận từ quá khứ muốn phá hủy tất cả những gì Dom yêu quý.', '2023-05-19', '/img/movies/fastx.jpg', '/img/movies/fastx-banner.jpg', 'https://www.youtube.com/embed/32RAq6JzguY', 'T13', 'Now Showing'),
('Biệt Đội Săn Ma: Kỷ Nguyên Băng Giá', 115, 'Gia đình Spengler quay trở lại nơi mọi thứ bắt đầu - trạm cứu hỏa thành phố New York mang tính biểu tượng - để lập nhóm với các Ghostbusters ban đầu, những người đã phát triển một phòng thí nghiệm nghiên cứu tối mật.', '2024-03-22', '/img/movies/ghostbusters.jpg', '/img/movies/ghostbusters-banner.jpg', 'https://www.youtube.com/embed/AbkYj4X_9g4', 'T16', 'Now Showing'),
('Võ Sĩ Giác Đấu 2', 148, 'Nhiều năm sau khi chứng kiến cái chết của Maximus dưới tay người chú của mình, Lucius buộc phải bước vào Đấu trường La Mã sau khi quê hương anh bị chinh phục bởi những vị hoàng đế tàn bạo.', '2024-11-22', '/img/movies/gladiator2.jpg', '/img/movies/gladiator2-banner.jpg', 'https://www.youtube.com/embed/4rgYUipGJNo', 'T16', 'Now Showing'),
('Sát Thủ John Wick: Phần 4', 169, 'John Wick tìm ra con đường đánh bại High Table. Nhưng trước khi có thể kiếm được tự do, Wick phải đối mặt với một kẻ thù mới có liên minh hùng mạnh trên toàn cầu và những thế lực biến bạn cũ thành kẻ thù.', '2023-03-24', '/img/movies/johnwick4.jpg', '/img/movies/johnwick4-banner.jpg', 'https://www.youtube.com/embed/qEVUtrk8_B4', 'T18', 'Now Showing'),
('Mufasa: Vua Sư Tử', 120, 'Rafiki kể câu chuyện về huyền thoại Mufasa cho cô sư tử con Kiara, con gái của Simba và Nala, với Timon và Pumbaa đóng vai trò kể chuyện hài hước.', '2024-12-20', '/img/movies/mufasa.jpg', '/img/movies/mufasa-banner.jpg', 'https://www.youtube.com/embed/o17MF9vnabg', 'K', 'Now Showing'),
('Vùng Đất Câm Lặng: Ngày Một', 100, 'Trải nghiệm ngày thế giới rơi vào tĩnh lặng trong phần tiền truyện này của loạt phim kinh dị sinh tồn ăn khách.', '2024-06-28', '/img/movies/quietplace.jpg', '/img/movies/quietplace-banner.jpg', 'https://www.youtube.com/embed/YPY7J-flzE8', 'T13', 'Now Showing'),
('Sonic the Hedgehog 3', 110, 'Sonic, Knuckles và Tails tái hợp chống lại một đối thủ mới mạnh mẽ, Shadow, kẻ thù bí ẩn với sức mạnh vượt trội.', '2024-12-20', '/img/movies/sonic3.jpg', '/img/movies/sonic3-banner.jpg', 'https://www.youtube.com/embed/qSu6i2iFMO0', 'K', 'Now Showing'),
('Người Nhện: Du Hành Vũ Trụ Nhện', 140, 'Miles Morales tái hợp với Gwen Stacy để thực hiện một cuộc phiêu lưu xuyên qua Đa vũ trụ, nơi anh gặp một nhóm Người Nhện chịu trách nhiệm bảo vệ sự tồn tại của nó.', '2023-06-02', '/img/movies/spiderman.jpg', '/img/movies/spiderman-banner.jpg', 'https://www.youtube.com/embed/shW9i6k8cB0', 'T13', 'Now Showing'),
('Titanic', 194, 'Câu chuyện tình yêu đầy bi kịch giữa chàng họa sĩ nghèo Jack Dawson và tiểu thư quý tộc Rose DeWitt Bukater trên con tàu Titanic định mệnh.', '1997-12-19', '/img/movies/titanic.jpg', '/img/movies/titanic-banner.jpg', 'https://www.youtube.com/embed/I10q6fj4n3U', 'T16', 'Now Showing'),
('Chiến Binh Báo Đen: Wakanda Bất Diệt', 161, 'Nữ hoàng Ramonda, Shuri, M''Baku, Okoye và Dora Milaje chiến đấu để bảo vệ quốc gia của họ khỏi sự can thiệp của các cường quốc thế giới sau cái chết của Vua T''Challa.', '2022-11-11', '/img/movies/wakanda.jpg', '/img/movies/wakanda-banner.jpg', 'https://www.youtube.com/embed/_Z3QKkl1WyM', 'T13', 'Now Showing'),
('Avatar 3: Lửa và Tro Tàn', 190, 'Jake Sully và gia đình Na''vi tiếp tục cuộc chiến bảo vệ Pandora trước một bộ tộc Na''vi hung hãn mới xuất hiện.', '2026-10-16', '/img/movies/avatar3.jpg', '/img/movies/avatar3-banner.jpg', 'https://www.youtube.com/embed/a8Gx8wiNbs8', 'T13', 'Coming Soon'),
('Zootopia 2', 108, 'Judy Hopps và Nick Wilde trở lại điều tra một vụ án mới, dẫn họ khám phá những ngóc ngách chưa từng biết đến của thành phố Zootopia.', '2026-12-04', '/img/movies/zootopia2.jpg', '/img/movies/zootopia2-banner.jpg', 'https://www.youtube.com/embed/jWM0ct-OLsM', 'P', 'Coming Soon');

-- MovieGenres (đã thêm genre cho 2 phim mới: id 18, 19)
INSERT INTO "MovieGenres" ("MovieId", "GenreId") VALUES
(1, 6), (1, 2),
(2, 5), (2, 1),
(3, 3),
(4, 4),
(5, 1), (5, 5),
(6, 1), (6, 5),
(7, 1), (7, 2),
(8, 1),
(9, 1), (9, 2), (9, 5),
(10, 1), (10, 3),
(11, 1),
(12, 1), (12, 3), (12, 6),
(13, 4), (13, 5),
(14, 1), (14, 6),
(15, 1), (15, 6), (15, 5),
(16, 3),
(17, 1), (17, 5),
(18, 1), (18, 5),
(19, 2), (19, 6);

-- Theaters (Cụm rạp theo hạng giá khác nhau)
INSERT INTO "Theaters" ("Name", "Address", "City", "Tier", "BasePrice", "IsActive") VALUES
('CinemaHub Nguyễn Huệ', '123 Nguyễn Huệ, Q1, TP.HCM', 'TP.HCM', 'Flagship', 95000, TRUE),
('CinemaHub Hà Đông', '110 Trần Phú, Hà Đông, Hà Nội', 'Hà Nội', 'Flagship', 90000, TRUE),
('CinemaHub Đà Nẵng', '910A Ngô Quyền, Sơn Trà, Đà Nẵng', 'Đà Nẵng', 'Standard', 80000, TRUE),
('CinemaHub Cần Thơ', 'Đại lộ Hoà Bình, Ninh Kiều, Cần Thơ', 'Cần Thơ', 'Regional', 75000, TRUE),
('CinemaHub Huế', 'Vincom Plaza, Phú Nhuận, Huế', 'Huế', 'Regional', 70000, TRUE);

-- Rooms (25 phòng — có phân loại IMAX, DolbyAtmos, 3D và Standard2D)
INSERT INTO "Rooms" ("TheaterId", "RoomName", "SeatCount", "RoomType", "PriceSurcharge", "RowCount", "ColCount", "IsActive") VALUES
(1, 'Phòng 1', 30, 'IMAX', 65000, 5, 6, TRUE),
(1, 'Phòng 2', 20, 'DolbyAtmos', 25000, 4, 5, TRUE),
(2, 'Phòng 1', 40, 'IMAX', 65000, 5, 8, TRUE),
(2, 'Phòng 2', 40, '3D', 20000, 5, 8, TRUE),
(2, 'Phòng 3', 30, 'Standard2D', 0, 5, 6, TRUE),
(2, 'Phòng 4', 30, 'Standard2D', 0, 5, 6, TRUE),
(2, 'Phòng 5', 50, 'Standard2D', 0, 5, 10, TRUE),
(3, 'Phòng 1', 50, 'IMAX', 60000, 5, 10, TRUE),
(3, 'Phòng 2', 40, 'DolbyAtmos', 25000, 5, 8, TRUE),
(3, 'Phòng 3', 40, 'Standard2D', 0, 5, 8, TRUE),
(3, 'Phòng 4', 30, 'Standard2D', 0, 5, 6, TRUE),
(3, 'Phòng 5', 30, 'Standard2D', 0, 5, 6, TRUE),
(3, 'Phòng 6', 30, 'Standard2D', 0, 5, 6, TRUE),
(4, 'Phòng 1', 40, '3D', 20000, 5, 8, TRUE),
(4, 'Phòng 2', 40, 'Standard2D', 0, 5, 8, TRUE),
(4, 'Phòng 3', 30, 'Standard2D', 0, 5, 6, TRUE),
(4, 'Phòng 4', 30, 'Standard2D', 0, 5, 6, TRUE),
(4, 'Phòng 5', 20, 'Standard2D', 0, 4, 5, TRUE),
(5, 'Phòng 1', 50, 'DolbyAtmos', 20000, 5, 10, TRUE),
(5, 'Phòng 2', 40, 'Standard2D', 0, 5, 8, TRUE),
(5, 'Phòng 3', 40, 'Standard2D', 0, 5, 8, TRUE),
(5, 'Phòng 4', 30, 'Standard2D', 0, 5, 6, TRUE),
(5, 'Phòng 5', 30, 'Standard2D', 0, 5, 6, TRUE),
(5, 'Phòng 6', 30, 'Standard2D', 0, 5, 6, TRUE),
(5, 'Phòng 7', 20, 'Standard2D', 0, 4, 5, TRUE);

-- PricingRules mặc định
INSERT INTO "PricingRules" ("Name", "TheaterId", "RoomType", "SeatType", "DayType", "TimeSlot", "AdjustmentAmount", "Priority", "IsActive") VALUES
('Suất sáng trước 12h (-10k)', NULL, NULL, NULL, 'All', 'Morning', -10000, 10, TRUE),
('Suất tối từ 17h (+10k)', NULL, NULL, NULL, 'All', 'Evening', 10000, 10, TRUE),
('Phụ thu Cuối tuần T7-CN (+15k)', NULL, NULL, NULL, 'Weekend', 'All', 15000, 20, TRUE),
('Phụ thu Ghế VIP (+15k)', NULL, NULL, 'VIP', 'All', 'All', 15000, 30, TRUE),
('Phụ thu thêm VIP phòng IMAX (+5k)', NULL, 'IMAX', 'VIP', 'All', 'All', 5000, 40, TRUE),
('Phụ thu Ghế Đôi Couple (+25k/ghế)', NULL, NULL, 'Couple', 'All', 'All', 25000, 30, TRUE);

-- Sinh ghế tự động (PL/pgSQL Block — bao gồm RowIndex/ColIndex và ghế Couple ở hàng cuối phòng >= 40 ghế)
DO $$
DECLARE
    r_id INT;
    s_count INT;
    max_row CHAR(1);
    max_col INT;
    r_char CHAR(1);
    r_idx INT;
    c_idx INT;
    s_type VARCHAR(20);
    c_group VARCHAR(20);
    r_code INT;
BEGIN
    FOR r_id IN 1..25 LOOP
        SELECT "SeatCount" INTO s_count FROM "Rooms" WHERE "RoomId" = r_id;

        IF s_count = 50 THEN max_row := 'E'; max_col := 10;
        ELSIF s_count = 40 THEN max_row := 'E'; max_col := 8;
        ELSIF s_count = 30 THEN max_row := 'E'; max_col := 6;
        ELSE max_row := 'D'; max_col := 5;
        END IF;

        FOR r_code IN ASCII('A')..ASCII(max_row) LOOP
            r_char := CHR(r_code);
            r_idx := r_code - ASCII('A') + 1;
            FOR c_idx IN 1..max_col LOOP
                c_group := NULL;
                IF s_count >= 40 AND r_code = ASCII(max_row) AND (max_col % 2 = 0) THEN
                    s_type := 'Couple';
                    IF (c_idx % 2 = 1) THEN
                        c_group := r_char || c_idx::TEXT || '-' || r_char || (c_idx + 1)::TEXT;
                    ELSE
                        c_group := r_char || (c_idx - 1)::TEXT || '-' || r_char || c_idx::TEXT;
                    END IF;
                ELSIF r_code >= ASCII(max_row) - 1 THEN
                    s_type := 'VIP';
                ELSE
                    s_type := 'Standard';
                END IF;

                INSERT INTO "Seats" ("SeatNumber", "RowLabel", "RowIndex", "ColIndex", "SeatType", "CoupleGroupId", "Status", "RoomId")
                VALUES (r_char || c_idx::TEXT, r_char, r_idx, c_idx, s_type, c_group, 'Active', r_id);
            END LOOP;
        END LOOP;
    END LOOP;
END $$;

-- Sinh suất chiếu tự động — giá tính theo Cụm rạp + Loại phòng (IMAX/Dolby/3D/2D) + Khung giờ + Cuối tuần
DO $$
DECLARE
    movie_ids INT[];
    movie_count INT;
    d DATE;
    r_rec RECORD;
    slot_info RECORD;
    movie_idx INT;
    target_movie_id INT;
    computed_price DECIMAL(18,2);
    day_adj DECIMAL(18,2);
    start_date DATE := CURRENT_DATE;
    end_date   DATE := '2026-12-31';
BEGIN
    SELECT array_agg("MovieId" ORDER BY "MovieId") INTO movie_ids
    FROM "Movies" WHERE "Status" = 'Now Showing';
    movie_count := array_length(movie_ids, 1);

    FOR d IN SELECT generate_series(start_date, end_date, '1 day'::INTERVAL)::DATE LOOP
        day_adj := CASE WHEN EXTRACT(DOW FROM d) IN (0, 6) THEN 15000.0 ELSE 0.0 END;
        FOR r_rec IN (
            SELECT r."RoomId", r."PriceSurcharge", t."BasePrice"
            FROM "Rooms" r
            JOIN "Theaters" t ON t."TheaterId" = r."TheaterId"
            ORDER BY r."RoomId"
        ) LOOP
            FOR slot_info IN (
                SELECT 1 as slot, 9 as h, 0 as mn, -10000.0 as time_adj UNION ALL
                SELECT 2, 11, 30, -10000.0 UNION ALL
                SELECT 3, 14, 0, 0.0 UNION ALL
                SELECT 4, 16, 30, 0.0 UNION ALL
                SELECT 5, 19, 0, 10000.0 UNION ALL
                SELECT 6, 21, 30, 10000.0
            ) LOOP
                movie_idx := ((r_rec."RoomId" + EXTRACT(DAY FROM d)::INT + slot_info.slot) % movie_count) + 1;
                target_movie_id := movie_ids[movie_idx];
                computed_price := GREATEST(45000.0, r_rec."BasePrice" + r_rec."PriceSurcharge" + day_adj + slot_info.time_adj);

                INSERT INTO "Showtimes" ("MovieId", "RoomId", "StartTime", "Price")
                VALUES (
                    target_movie_id,
                    r_rec."RoomId",
                    (d + (slot_info.h || ' hours')::INTERVAL + (slot_info.mn || ' minutes')::INTERVAL),
                    computed_price
                );
            END LOOP;
        END LOOP;
    END LOOP;
END $$;

-- Combo Bắp/Nước mặc định
INSERT INTO "ComboItems" ("Name", "Description", "Price", "Category", "IsActive", "DisplayOrder") VALUES
('Combo Solo (1 Bắp + 1 Nước)', '1 Bắp rang bơ vị truyền thống/caramel + 1 Nước ngọt lớn 32oz', 79000, 'Combo', TRUE, 1),
('Combo Couple (1 Bắp Lớn + 2 Nước)', '1 Bắp rang bơ lớn + 2 Nước ngọt lớn 32oz dành cho 2 người', 119000, 'Combo', TRUE, 2),
('Combo IMAX Family (2 Bắp Lớn + 4 Nước)', '2 Bắp rang bơ lớn + 4 Nước ngọt lớn cho gia đình/nhóm bạn', 199000, 'Combo', TRUE, 3),
('Bắp Rang Bơ Caramel (Lớn)', 'Bắp Mỹ rang bơ phủ caramel giòn thơm cỡ lớn', 55000, 'Popcorn', TRUE, 4),
('Nước Ngọt Tươi (Pepsi/Coca Lớn)', 'Nước ngọt tươi mát lạnh ly lớn 32oz', 35000, 'Drink', TRUE, 5);

-- =======================================================
-- 5. KIỂM TRA NHANH SAU KHI CHẠY
-- =======================================================
SELECT 'Movies' AS bang, COUNT(*) AS so_dong FROM "Movies"
UNION ALL SELECT 'Theaters', COUNT(*) FROM "Theaters"
UNION ALL SELECT 'Rooms', COUNT(*) FROM "Rooms"
UNION ALL SELECT 'Seats', COUNT(*) FROM "Seats"
UNION ALL SELECT 'Showtimes', COUNT(*) FROM "Showtimes";

SELECT MIN("StartTime") AS suat_som_nhat, MAX("StartTime") AS suat_muon_nhat FROM "Showtimes";