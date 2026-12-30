using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CinemaManagement.Services
{
    public class TicketService : ITicketService
    {
        private readonly CinemaDbContext _context;
        private readonly IPricingService _pricingService;
        private readonly IQrTicketService _qrService;
        private readonly ISeatRealtimeNotifier _seatNotifier;
        private readonly ITicketEmailQueue _emailQueue;
        private readonly ISecurityAlertService _securityAlert;
        private readonly BookingOptions _options;

        public TicketService(
            CinemaDbContext context,
            IPricingService pricingService,
            IQrTicketService qrService,
            ISeatRealtimeNotifier seatNotifier,
            ITicketEmailQueue emailQueue,
            ISecurityAlertService securityAlert,
            IOptions<BookingOptions> options)
        {
            _context = context;
            _pricingService = pricingService;
            _qrService = qrService;
            _seatNotifier = seatNotifier;
            _emailQueue = emailQueue;
            _securityAlert = securityAlert;
            _options = options.Value;
        }

        private int HoldTtlMinutes => _options.HoldTimeoutMinutes > 0 ? _options.HoldTimeoutMinutes : 5;
        private int MaxSeatsPerOrder => _options.MaxSeatsPerOrder > 0 ? _options.MaxSeatsPerOrder : 8;

        public async Task<(BookingOrderDto Order, int PaymentId, DateTime HeldUntilUtc)> CreatePendingOrderAsync(
            int userId,
            CheckoutOrderDto dto)
        {
            var requestedSeatIds = dto.ResolveSeatIds();
            if (requestedSeatIds.Count == 0)
                throw new InvalidOperationException("Vui lòng chọn ít nhất 1 ghế để thanh toán.");

            var releasedMap = new Dictionary<int, HashSet<int>>();
            BookingOrderDto orderDto;
            int paymentId;
            DateTime heldUntilUtc;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var nowVn = VietnamTime.Now;
                var utcNow = VietnamTime.UtcNow;

                var showtime = await _context.Showtimes
                    .Include(s => s.Movie)
                    .Include(s => s.Room)
                        .ThenInclude(r => r.Theater)
                    .FirstOrDefaultAsync(s => s.ShowtimeId == dto.ShowtimeId)
                    ?? throw new InvalidOperationException("Suất chiếu không tồn tại.");

                if (showtime.Room == null || !showtime.Room.IsActive || showtime.Room.Theater == null || !showtime.Room.Theater.IsActive)
                    throw new InvalidOperationException("Phòng chiếu hoặc cụm rạp hiện đang tạm ngưng phục vụ.");

                int onlineCutoff = Math.Max(0, _options.OnlineCutoffMinutes);
                if (showtime.StartTime <= nowVn.AddMinutes(onlineCutoff))
                    throw new InvalidOperationException($"Chỉ có thể đặt vé trực tuyến trước giờ chiếu ít nhất {onlineCutoff} phút. Vui lòng mua trực tiếp tại quầy.");

                var ageRating = showtime.Movie?.AgeRating ?? StatusConstants.AgeRating.P;
                if (StatusConstants.AgeRating.RequiresConfirmation(ageRating) && !dto.AgeConfirmed)
                    throw new InvalidOperationException($"Phim phân loại {ageRating}. Vui lòng xác nhận đủ độ tuổi theo quy định trước khi thanh toán.");

                // 1. Dọn các đơn Pending đã hết hạn trên suất chiếu này (Lazy cleanup chính xác từng giây)
                await ExpireStalePendingInShowtimeAsync(dto.ShowtimeId, nowVn, releasedMap);

                // 2. Ràng buộc 1 User = 1 Đơn Pending TOÀN HỆ THỐNG (hủy đơn giữ cũ ở mọi suất chiếu)
                await CancelUserExistingPendingOrdersInternalAsync(userId, releasedMap);

                // 3. Nạp toàn bộ ghế của phòng + danh sách ghế đang bị chiếm
                var roomSeats = await _context.Seats
                    .AsNoTracking()
                    .Where(s => s.RoomId == showtime.RoomId && s.Status != StatusConstants.SeatStatus.Disabled)
                    .OrderBy(s => s.RowIndex)
                    .ThenBy(s => s.ColIndex)
                    .ToListAsync();

                var occupiedSeatIds = (await _context.Tickets
                    .AsNoTracking()
                    .Where(t => t.ShowtimeId == dto.ShowtimeId
                             && (t.Status == StatusConstants.Ticket.Booked
                                 || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > nowVn))))
                    .Select(t => t.SeatId)
                    .ToListAsync()).ToHashSet();

                // 4. Kiểm tra 3 quy tắc ghế lẻ CGV/Lotte + Couple + giới hạn số ghế
                var gridCells = roomSeats.Select(s => new SeatGridCell(
                    s.SeatId, s.SeatNumber, s.RowIndex, s.ColIndex, s.SeatType, s.CoupleGroupId, s.Status)).ToList();

                var validation = SeatSelectionRuleValidator.Validate(
                    gridCells,
                    occupiedSeatIds,
                    requestedSeatIds.ToHashSet(),
                    bypassOrphanRule: false,
                    maxSeats: MaxSeatsPerOrder);

                if (!validation.IsValid)
                    throw new InvalidOperationException(validation.ErrorMessage ?? "Lựa chọn ghế không hợp lệ.");

                // 5. Tính giá chuẩn từ PricingService
                var selectedSeats = roomSeats
                    .Where(s => requestedSeatIds.Contains(s.SeatId))
                    .OrderBy(s => s.RowIndex)
                    .ThenBy(s => s.ColIndex)
                    .ToList();

                var seatPriceMap = await _pricingService.CalculateSeatPricesAsync(showtime, showtime.Room, selectedSeats);
                decimal seatTotal = selectedSeats.Sum(s => seatPriceMap[s.SeatId]);

                var comboEntities = await ResolveActiveCombosAsync(dto.ResolveCombos());
                decimal totalAmount = seatTotal + comboEntities.Sum(c => c.UnitPrice * c.Quantity);

                // 6. Lấy thông tin khách & sinh mã QR
                var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
                string bookingCode = _qrService.GenerateBookingCode();
                string qrSignature = _qrService.ComputeSignature(bookingCode);

                heldUntilUtc = utcNow.AddMinutes(HoldTtlMinutes);

                var order = new BookingOrder
                {
                    BookingCode = bookingCode,
                    QrSignature = qrSignature,
                    UserId = userId,
                    BookingChannel = StatusConstants.BookingChannel.Online,
                    ShowtimeId = dto.ShowtimeId,
                    CustomerName = user?.FullName ?? user?.Username,
                    CustomerEmail = !string.IsNullOrWhiteSpace(dto.CustomerEmail) ? dto.CustomerEmail.Trim() : user?.Email,
                    TotalAmount = totalAmount,
                    Status = StatusConstants.Order.Pending,
                    HeldUntil = heldUntilUtc,
                    CreatedAt = utcNow
                };
                _context.BookingOrders.Add(order);
                await _context.SaveChangesAsync();

                var tickets = new List<Ticket>(selectedSeats.Count);
                foreach (var seat in selectedSeats)
                {
                    var tk = new Ticket
                    {
                        BookingOrderId = order.BookingOrderId,
                        ShowtimeId = dto.ShowtimeId,
                        SeatId = seat.SeatId,
                        UserId = userId,
                        BookingTime = utcNow,
                        HeldUntil = heldUntilUtc,
                        Status = StatusConstants.Ticket.Pending,
                        UnitPrice = seatPriceMap[seat.SeatId]
                    };
                    tickets.Add(tk);
                    _context.Tickets.Add(tk);
                }
                await _context.SaveChangesAsync();

                foreach (var ce in comboEntities)
                {
                    _context.BookingOrderCombos.Add(new BookingOrderCombo
                    {
                        BookingOrderId = order.BookingOrderId,
                        ComboItemId = ce.ComboItemId,
                        Quantity = ce.Quantity,
                        UnitPrice = ce.UnitPrice
                    });
                }
                if (comboEntities.Count > 0)
                    await _context.SaveChangesAsync();

                var payment = new Payment
                {
                    BookingOrderId = order.BookingOrderId,
                    TicketId = null,
                    Amount = totalAmount,
                    Method = string.IsNullOrWhiteSpace(dto.PaymentMethod) ? StatusConstants.PaymentMethod.VnPay : dto.PaymentMethod,
                    Status = StatusConstants.Payment.Pending,
                    PaidAt = utcNow
                };
                _context.Payments.Add(payment);
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                paymentId = payment.PaymentId;
                orderDto = BuildOrderDto(order, showtime, selectedSeats, tickets, payment, utcNow, comboEntities);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync();
                throw new InvalidOperationException("Ghế này vừa được người khác giữ chỗ hoặc bạn đang có giao dịch song song. Vui lòng thử lại.");
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            // Phát SignalR cho ghế cũ được giải phóng và ghế mới vừa giữ
            await BroadcastSeatChangesAsync(releasedMap, "Available");
            await _seatNotifier.NotifySeatsChangedAsync(dto.ShowtimeId, requestedSeatIds, StatusConstants.Ticket.Pending, heldUntilUtc);

            return (orderDto, paymentId, heldUntilUtc);
        }

        public async Task<BookingOrderDto> CreatePosBookingAsync(int staffUserId, PosBookDto dto)
        {
            var requestedSeatIds = (dto.SeatIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
            if (requestedSeatIds.Count == 0)
                throw new InvalidOperationException("Vui lòng chọn ít nhất 1 ghế để xuất vé tại quầy.");

            var releasedMap = new Dictionary<int, HashSet<int>>();
            BookingOrderDto orderDto;
            int createdOrderId;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var nowVn = VietnamTime.Now;
                var utcNow = VietnamTime.UtcNow;

                var showtime = await _context.Showtimes
                    .Include(s => s.Movie)
                    .Include(s => s.Room)
                        .ThenInclude(r => r.Theater)
                    .FirstOrDefaultAsync(s => s.ShowtimeId == dto.ShowtimeId)
                    ?? throw new InvalidOperationException("Suất chiếu không tồn tại.");

                int lateEntry = Math.Max(0, _options.PosLateEntryMinutes);
                if (showtime.StartTime.AddMinutes(lateEntry) < nowVn)
                    throw new InvalidOperationException($"Suất chiếu đã bắt đầu quá {lateEntry} phút, không thể xuất vé tại quầy.");

                await ExpireStalePendingInShowtimeAsync(dto.ShowtimeId, nowVn, releasedMap);

                var roomSeats = await _context.Seats
                    .AsNoTracking()
                    .Where(s => s.RoomId == showtime.RoomId && s.Status != StatusConstants.SeatStatus.Disabled)
                    .OrderBy(s => s.RowIndex)
                    .ThenBy(s => s.ColIndex)
                    .ToListAsync();

                var occupiedSeatIds = (await _context.Tickets
                    .AsNoTracking()
                    .Where(t => t.ShowtimeId == dto.ShowtimeId
                             && (t.Status == StatusConstants.Ticket.Booked
                                 || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > nowVn))))
                    .Select(t => t.SeatId)
                    .ToListAsync()).ToHashSet();

                // POS: bypassOrphanRule = true để nhân viên bán vét ghế đơn
                var gridCells = roomSeats.Select(s => new SeatGridCell(
                    s.SeatId, s.SeatNumber, s.RowIndex, s.ColIndex, s.SeatType, s.CoupleGroupId, s.Status)).ToList();

                var validation = SeatSelectionRuleValidator.Validate(
                    gridCells,
                    occupiedSeatIds,
                    requestedSeatIds.ToHashSet(),
                    bypassOrphanRule: true);

                if (!validation.IsValid)
                    throw new InvalidOperationException(validation.ErrorMessage ?? "Ghế không hợp lệ.");

                var selectedSeats = roomSeats
                    .Where(s => requestedSeatIds.Contains(s.SeatId))
                    .OrderBy(s => s.RowIndex)
                    .ThenBy(s => s.ColIndex)
                    .ToList();

                var seatPriceMap = await _pricingService.CalculateSeatPricesAsync(showtime, showtime.Room, selectedSeats);
                decimal seatTotal = selectedSeats.Sum(s => seatPriceMap[s.SeatId]);

                var comboEntities = await ResolveActiveCombosAsync(dto.Combos);
                decimal totalAmount = seatTotal + comboEntities.Sum(c => c.UnitPrice * c.Quantity);

                string bookingCode = _qrService.GenerateBookingCode();
                string qrSignature = _qrService.ComputeSignature(bookingCode);
                string method = dto.PaymentMethod == StatusConstants.PaymentMethod.CardPos
                    ? StatusConstants.PaymentMethod.CardPos
                    : StatusConstants.PaymentMethod.Cash;

                var staffUser = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == staffUserId);

                var order = new BookingOrder
                {
                    BookingCode = bookingCode,
                    QrSignature = qrSignature,
                    UserId = staffUserId,
                    SoldByStaffId = staffUserId,
                    BookingChannel = StatusConstants.BookingChannel.POS,
                    ShowtimeId = dto.ShowtimeId,
                    CustomerName = string.IsNullOrWhiteSpace(dto.CustomerName) ? "Khách tại quầy" : dto.CustomerName.Trim(),
                    CustomerEmail = string.IsNullOrWhiteSpace(dto.CustomerEmail) ? null : dto.CustomerEmail.Trim(),
                    CustomerPhone = string.IsNullOrWhiteSpace(dto.CustomerPhone) ? null : dto.CustomerPhone.Trim(),
                    TotalAmount = totalAmount,
                    Status = StatusConstants.Order.Completed,
                    HeldUntil = null,
                    CreatedAt = utcNow,
                    ConfirmedAt = utcNow
                };
                _context.BookingOrders.Add(order);
                await _context.SaveChangesAsync();

                var tickets = new List<Ticket>(selectedSeats.Count);
                foreach (var seat in selectedSeats)
                {
                    var tk = new Ticket
                    {
                        BookingOrderId = order.BookingOrderId,
                        ShowtimeId = dto.ShowtimeId,
                        SeatId = seat.SeatId,
                        UserId = staffUserId,
                        BookingTime = utcNow,
                        HeldUntil = null,
                        Status = StatusConstants.Ticket.Booked,
                        UnitPrice = seatPriceMap[seat.SeatId]
                    };
                    tickets.Add(tk);
                    _context.Tickets.Add(tk);
                }
                await _context.SaveChangesAsync();

                foreach (var ce in comboEntities)
                {
                    _context.BookingOrderCombos.Add(new BookingOrderCombo
                    {
                        BookingOrderId = order.BookingOrderId,
                        ComboItemId = ce.ComboItemId,
                        Quantity = ce.Quantity,
                        UnitPrice = ce.UnitPrice
                    });
                }

                var payment = new Payment
                {
                    BookingOrderId = order.BookingOrderId,
                    TicketId = null,
                    Amount = totalAmount,
                    Method = method,
                    Status = StatusConstants.Payment.Completed,
                    TransactionId = $"POS-{bookingCode}",
                    PaidAt = utcNow
                };
                _context.Payments.Add(payment);

                _context.AuditLogs.Add(new AuditLog
                {
                    TimestampUtc = DateTime.UtcNow,
                    ActorUsername = staffUser?.Username,
                    ActorUserId = staffUserId,
                    ActorRole = "POS",
                    Action = "POS_BOOK_TICKETS",
                    EntityName = "BookingOrder",
                    EntityId = order.BookingOrderId.ToString(),
                    Details = $"Bán vé quầy {bookingCode}: Suất #{dto.ShowtimeId}, Ghế [{string.Join(", ", selectedSeats.Select(s => s.SeatNumber))}], Tổng={totalAmount:N0}đ ({method})",
                    Path = "/api/PosApi/book"
                });

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                createdOrderId = order.BookingOrderId;
                orderDto = BuildOrderDto(order, showtime, selectedSeats, tickets, payment, utcNow, comboEntities);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync();
                throw new InvalidOperationException("Ghế vừa được khách khác đặt cùng lúc. Vui lòng tải lại sơ đồ ghế.");
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            await BroadcastSeatChangesAsync(releasedMap, "Available");
            await _seatNotifier.NotifySeatsChangedAsync(dto.ShowtimeId, requestedSeatIds, StatusConstants.Ticket.Booked);

            if (!string.IsNullOrWhiteSpace(dto.CustomerEmail))
                _emailQueue.EnqueueOrder(createdOrderId);

            return orderDto;
        }

        public async Task<TicketDto> BookTicketAsync(int userId, BookTicketDto dto)
        {
            var posOrder = await CreatePosBookingAsync(userId, new PosBookDto
            {
                ShowtimeId = dto.ShowtimeId,
                SeatIds = new List<int> { dto.SeatId },
                PaymentMethod = dto.PaymentMethod
            });

            var firstSeat = posOrder.Seats.FirstOrDefault();
            return new TicketDto
            {
                TicketId = firstSeat?.TicketId ?? 0,
                BookingOrderId = posOrder.BookingOrderId,
                BookingCode = posOrder.BookingCode,
                MovieTitle = posOrder.MovieTitle,
                TheaterName = posOrder.TheaterName,
                RoomName = posOrder.RoomName,
                RoomType = posOrder.RoomType,
                StartTime = posOrder.StartTime,
                SeatNumber = firstSeat?.SeatNumber ?? "",
                SeatType = firstSeat?.SeatType ?? "Standard",
                Price = posOrder.TotalAmount,
                Status = StatusConstants.Ticket.Booked,
                BookingTime = posOrder.CreatedAt,
                PaymentStatus = posOrder.PaymentStatus
            };
        }

        public async Task<(TicketDto Ticket, int PaymentId)> CreatePendingBookingAsync(int userId, BookTicketDto dto)
        {
            var (order, paymentId, _) = await CreatePendingOrderAsync(userId, new CheckoutOrderDto
            {
                ShowtimeId = dto.ShowtimeId,
                SeatIds = new List<int> { dto.SeatId },
                PaymentMethod = dto.PaymentMethod,
                AgeConfirmed = true
            });

            var firstSeat = order.Seats.FirstOrDefault();
            var ticketDto = new TicketDto
            {
                TicketId = firstSeat?.TicketId ?? 0,
                BookingOrderId = order.BookingOrderId,
                BookingCode = order.BookingCode,
                MovieTitle = order.MovieTitle,
                TheaterName = order.TheaterName,
                RoomName = order.RoomName,
                RoomType = order.RoomType,
                StartTime = order.StartTime,
                SeatNumber = firstSeat?.SeatNumber ?? "",
                SeatType = firstSeat?.SeatType ?? "Standard",
                Price = order.TotalAmount,
                Status = StatusConstants.Ticket.Pending,
                BookingTime = order.CreatedAt,
                PaymentStatus = order.PaymentStatus
            };
            return (ticketDto, paymentId);
        }

        // Acquire the order lock in a separate statement. Under READ COMMITTED the
        // next query then sees the tickets and payment committed by the prior owner.
        internal static Task LockOrderAsync(CinemaDbContext db, int orderId) =>
            db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "BookingOrders" WHERE "BookingOrderId" = {orderId} FOR UPDATE
                """);

        internal static async Task<List<BookingOrder>> LockPendingOrdersAsync(
            CinemaDbContext db, IQueryable<BookingOrder> candidates)
        {
            var ids = await candidates.Select(o => o.BookingOrderId).ToArrayAsync();
            if (ids.Length == 0) return [];

            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "BookingOrders" WHERE "BookingOrderId" = ANY({ids})
                ORDER BY "BookingOrderId" FOR UPDATE
                """);
            return await candidates.Where(o => ids.Contains(o.BookingOrderId))
                .Include(o => o.Tickets).Include(o => o.Payment).ToListAsync();
        }

        internal const string PaymentNotFound = "Không tìm thấy đơn thanh toán.";
        internal const string InvalidTransaction = "Mã giao dịch VNPay không hợp lệ cho đơn thanh toán này.";
        internal const string AmountMismatch = "Số tiền thanh toán không khớp";

        public async Task<(bool Handled, string? ErrorReason)> ConfirmPaymentAsync(
            int paymentId,
            string transactionId,
            bool success,
            decimal? paidAmount = null)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();

            await _context.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "BookingOrders"
                WHERE "BookingOrderId" = (SELECT "BookingOrderId" FROM "Payments" WHERE "PaymentId" = {paymentId})
                FOR UPDATE
                """);
            await _context.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "Payments" WHERE "PaymentId" = {paymentId} FOR UPDATE
                """);
            var payment = await _context.Payments
                .Include(p => p.Ticket)
                .Include(p => p.BookingOrder)
                    .ThenInclude(o => o!.Tickets)
                .FirstOrDefaultAsync(p => p.PaymentId == paymentId);

            if (payment == null || payment.BookingOrder?.BookingChannel == StatusConstants.BookingChannel.POS)
                return (false, PaymentNotFound);

            if (paidAmount != payment.Amount || (payment.BookingOrder != null && payment.Amount != payment.BookingOrder.TotalAmount))
                return (false, $"{AmountMismatch} (VNPay trả về: {paidAmount:N0}₫, Giá vé: {payment.Amount:N0}₫).");

            if (success && (string.IsNullOrWhiteSpace(transactionId) || transactionId == "0" ||
                            transactionId.Length > 100 || (payment.TransactionId != null && payment.TransactionId != transactionId)))
                return (false, InvalidTransaction);

            if (payment.Status == StatusConstants.Payment.Refunded)
                return (false, "Giao dịch đã được hoàn tiền.");

            if (payment.Status == StatusConstants.Payment.Completed)
                return (true, null);

            if (payment.Status == StatusConstants.Payment.PaidButExpired || payment.BookingOrder?.Status == StatusConstants.Order.NeedsRefund)
                return (false, $"Đơn giữ ghế {payment.BookingOrder?.BookingCode} đã hết hạn {HoldTtlMinutes} phút và ghế đã được khách khác đặt. Hệ thống đã ghi nhận giao dịch cần hoàn tiền.");

            if (success)
            {
                // Two different orders must not redeem the same VNPay transaction.
                await _context.Database.ExecuteSqlAsync($"""
                    SELECT pg_advisory_xact_lock(hashtextextended({transactionId}, 0))
                    """);
                if (await _context.Payments.AnyAsync(p => p.PaymentId != paymentId && p.TransactionId == transactionId))
                    return (false, InvalidTransaction);
            }

            var utcNow = VietnamTime.UtcNow;

            // Xử lý đơn mới (BookingOrder)
            if (payment.BookingOrder != null)
            {
                var order = payment.BookingOrder;

                if (!success)
                {
                    bool wasPending = order.Status == StatusConstants.Order.Pending;
                    if (wasPending)
                    {
                        order.Status = StatusConstants.Order.Cancelled;
                        order.HeldUntil = null;
                        foreach (var t in order.Tickets)
                        {
                            t.Status = StatusConstants.Ticket.Cancelled;
                            t.HeldUntil = null;
                        }
                    }
                    payment.Status = StatusConstants.Payment.Failed;
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    if (wasPending)
                    {
                        var releasedIds = order.Tickets.Select(t => t.SeatId).ToList();
                        await _seatNotifier.NotifySeatsChangedAsync(order.ShowtimeId, releasedIds, "Available");
                    }
                    return (false, "Giao dịch thanh toán không thành công hoặc đã bị hủy.");
                }

                // Giao dịch VNPay thành công -> Kiểm tra xem đơn có bị hết hạn TTL 5 phút hoặc bị hủy trước đó không (Late IPN)
                if (order.Status == StatusConstants.Order.Expired || order.Status == StatusConstants.Order.Cancelled || payment.Status == StatusConstants.Payment.Failed)
                {
                    // A new sale references this showtime via a foreign key. Wait for
                    // those inserts before deciding whether the old seats can be restored.
                    await _context.Database.ExecuteSqlAsync($"""
                        SELECT 1 FROM "Showtimes" WHERE "ShowtimeId" = {order.ShowtimeId} FOR UPDATE
                        """);
                    var seatIds = order.Tickets.Select(t => t.SeatId).ToList();
                    bool seatTakenByAnother = await _context.Tickets.AnyAsync(t =>
                        t.ShowtimeId == order.ShowtimeId
                        && seatIds.Contains(t.SeatId)
                        && t.BookingOrderId != order.BookingOrderId
                        && (t.Status == StatusConstants.Ticket.Booked || t.Status == StatusConstants.Ticket.Pending));

                    if (seatTakenByAnother)
                    {
                        order.Status = StatusConstants.Order.NeedsRefund;
                        payment.Status = StatusConstants.Payment.PaidButExpired;
                        payment.TransactionId = transactionId;
                        payment.PaidAt = utcNow;
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();

                        _securityAlert.EnqueueAlert(new SecurityAlert(
                            SecurityAlertLevel.Critical,
                            "VNPAY_LATE_IPN_CONFLICT",
                            "Thanh toán VNPay thành công sau khi hết TTL 5 phút và ghế đã bán cho người khác",
                            $"BookingCode={order.BookingCode}, OrderId={order.BookingOrderId}, PaymentId={paymentId}, Amount={payment.Amount:N0}₫, TxnId={transactionId}. Đã chuyển trạng thái NeedsRefund.",
                            Path: "/Payment/VnpayIpn"));

                        return (false, $"Đơn giữ ghế {order.BookingCode} đã hết hạn {HoldTtlMinutes} phút và ghế đã được khách khác đặt. Hệ thống đã ghi nhận giao dịch cần hoàn tiền.");
                    }
                }

                // Hợp lệ -> Xác nhận đơn & vé
                payment.Status = StatusConstants.Payment.Completed;
                payment.TransactionId = transactionId;
                payment.PaidAt = utcNow;

                order.Status = StatusConstants.Order.Completed;
                order.HeldUntil = null;
                order.ConfirmedAt = utcNow;

                foreach (var t in order.Tickets)
                {
                    t.Status = StatusConstants.Ticket.Booked;
                    t.HeldUntil = null;
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                await _seatNotifier.NotifySeatsChangedAsync(order.ShowtimeId, order.Tickets.Select(t => t.SeatId), StatusConstants.Ticket.Booked);
                _emailQueue.EnqueueOrder(order.BookingOrderId);
                return (true, null);
            }

            // Legacy 1-ticket flow fallback
            if (payment.Status == StatusConstants.Payment.Failed)
                return (false, "Đơn thanh toán này đã bị huỷ hoặc hết hạn trước đó.");

            if (success)
            {
                payment.Status = StatusConstants.Payment.Completed;
                payment.TransactionId = transactionId;
                payment.PaidAt = utcNow;
                if (payment.Ticket != null)
                {
                    payment.Ticket.Status = StatusConstants.Ticket.Booked;
                    payment.Ticket.HeldUntil = null;
                }
            }
            else
            {
                payment.Status = StatusConstants.Payment.Failed;
                if (payment.Ticket != null)
                {
                    payment.Ticket.Status = StatusConstants.Ticket.Cancelled;
                    payment.Ticket.HeldUntil = null;
                }
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return (success, success ? null : "Giao dịch không thành công.");
        }

        public async Task<BookingOrderDto?> GetActivePendingOrderAsync(int userId)
        {
            var nowVn = VietnamTime.Now;
            var utcNow = VietnamTime.UtcNow;

            var order = await _context.BookingOrders
                .AsNoTracking()
                .Include(o => o.Payment)
                .Include(o => o.Showtime).ThenInclude(s => s.Movie)
                .Include(o => o.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                .Include(o => o.Tickets).ThenInclude(t => t.Seat)
                .Include(o => o.Combos).ThenInclude(c => c.ComboItem)
                .FirstOrDefaultAsync(o => o.UserId == userId
                                       && o.Status == StatusConstants.Order.Pending
                                       && o.BookingChannel == StatusConstants.BookingChannel.Online
                                       && o.HeldUntil != null
                                       && o.HeldUntil > nowVn);

            if (order == null) return null;

            var seats = order.Tickets.Where(t => t.Seat != null).Select(t => t.Seat!).ToList();
            return BuildOrderDto(order, order.Showtime, seats, order.Tickets.ToList(), order.Payment, utcNow, order.Combos.ToList());
        }

        public async Task<(BookingOrderDto Order, int PaymentId, DateTime HeldUntilUtc)?> GetResumablePendingOrderAsync(int userId)
        {
            var utcNow = VietnamTime.UtcNow;
            var order = await _context.BookingOrders
                .Include(o => o.Payment)
                .Include(o => o.Showtime).ThenInclude(s => s.Movie)
                .Include(o => o.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                .Include(o => o.Tickets).ThenInclude(t => t.Seat)
                .Include(o => o.Combos).ThenInclude(c => c.ComboItem)
                .FirstOrDefaultAsync(o => o.UserId == userId
                                       && o.Status == StatusConstants.Order.Pending
                                       && o.BookingChannel == StatusConstants.BookingChannel.Online);

            if (order == null || order.Payment == null || !order.HeldUntil.HasValue)
                return null;

            var heldUntilUtc = VietnamTime.EnsureUtc(order.HeldUntil.Value);
            if ((heldUntilUtc - utcNow).TotalSeconds < 20)
            {
                // Quá sát ngưỡng hết hạn (<20s): tự hết hạn để trả ghế an toàn
                order.Status = StatusConstants.Order.Expired;
                order.HeldUntil = null;
                if (order.Payment.Status == StatusConstants.Payment.Pending)
                    order.Payment.Status = StatusConstants.Payment.Failed;
                var releasedIds = new List<int>();
                foreach (var tk in order.Tickets.Where(t => t.Status == StatusConstants.Ticket.Pending))
                {
                    tk.Status = StatusConstants.Ticket.Expired;
                    tk.HeldUntil = null;
                    releasedIds.Add(tk.SeatId);
                }
                await _context.SaveChangesAsync();
                await _seatNotifier.NotifySeatsChangedAsync(order.ShowtimeId, releasedIds, "Available");
                return null;
            }

            var seats = order.Tickets.Where(t => t.Seat != null).Select(t => t.Seat!).ToList();
            var dto = BuildOrderDto(order, order.Showtime, seats, order.Tickets.ToList(), order.Payment, utcNow, order.Combos.ToList());
            return (dto, order.Payment.PaymentId, heldUntilUtc);
        }

        public async Task<List<BookingOrderDto>> GetUserBookingOrdersAsync(int userId)
        {
            var utcNow = VietnamTime.UtcNow;
            var orders = await _context.BookingOrders
                .AsNoTracking()
                .Where(o => o.UserId == userId && o.BookingChannel == StatusConstants.BookingChannel.Online)
                .OrderByDescending(o => o.CreatedAt)
                .Include(o => o.Payment)
                .Include(o => o.Showtime).ThenInclude(s => s.Movie)
                .Include(o => o.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                .Include(o => o.Tickets).ThenInclude(t => t.Seat)
                .Include(o => o.Combos).ThenInclude(c => c.ComboItem)
                .ToListAsync();

            var result = orders.Select(o =>
            {
                var seats = o.Tickets.Where(t => t.Seat != null).Select(t => t.Seat!).ToList();
                return BuildOrderDto(o, o.Showtime, seats, o.Tickets.ToList(), o.Payment, utcNow, o.Combos.ToList());
            }).ToList();

            // Gộp các vé legacy chưa gắn BookingOrderId để không mất lịch sử cũ của khách
            var legacyTickets = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.BookingOrderId == null)
                .OrderByDescending(t => t.BookingTime)
                .Include(t => t.Payment)
                .Include(t => t.Seat)
                .Include(t => t.Showtime).ThenInclude(s => s.Movie)
                .Include(t => t.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                .ToListAsync();

            foreach (var lt in legacyTickets)
            {
                decimal price = lt.Payment?.Amount ?? (lt.UnitPrice > 0 ? lt.UnitPrice : lt.Showtime.Price + (lt.Seat.SeatType == "VIP" ? 15000m : 0m));
                result.Add(new BookingOrderDto
                {
                    BookingOrderId = -lt.TicketId,
                    BookingCode = $"CH-{lt.TicketId:D5}",
                    QrPayload = $"CH-{lt.TicketId:D5}",
                    ShowtimeId = lt.ShowtimeId,
                    MovieTitle = lt.Showtime.Movie.Title,
                    AgeRating = lt.Showtime.Movie.AgeRating,
                    TheaterName = lt.Showtime.Room.Theater.TheaterName,
                    TheaterAddress = lt.Showtime.Room.Theater.Address,
                    RoomName = lt.Showtime.Room.RoomName,
                    RoomType = lt.Showtime.Room.RoomType,
                    StartTime = lt.Showtime.StartTime,
                    BookingChannel = StatusConstants.BookingChannel.Online,
                    TotalAmount = price,
                    Status = lt.Status == StatusConstants.Ticket.Booked ? StatusConstants.Order.Completed : lt.Status,
                    PaymentMethod = lt.Payment?.Method ?? "VnPay",
                    PaymentStatus = lt.Payment?.Status ?? "N/A",
                    CreatedAt = lt.BookingTime,
                    HeldUntil = lt.HeldUntil,
                    Seats = new List<OrderSeatItemDto>
                    {
                        new()
                        {
                            TicketId = lt.TicketId,
                            SeatId = lt.SeatId,
                            SeatNumber = lt.Seat.SeatNumber,
                            SeatType = lt.Seat.SeatType,
                            UnitPrice = price,
                            Status = lt.Status,
                            CheckedInAt = lt.CheckedInAt
                        }
                    }
                });
            }

            return result.OrderByDescending(x => x.CreatedAt).ToList();
        }

        public async Task<List<TicketDto>> GetUserTicketsAsync(int userId)
        {
            return await _context.Tickets
                .AsNoTracking()
                .Where(t => t.UserId == userId)
                .OrderByDescending(t => t.BookingTime)
                .Select(t => new TicketDto
                {
                    TicketId = t.TicketId,
                    BookingOrderId = t.BookingOrderId,
                    BookingCode = t.BookingOrder != null ? t.BookingOrder.BookingCode : $"CH-{t.TicketId:D5}",
                    MovieTitle = t.Showtime.Movie.Title,
                    TheaterName = t.Showtime.Room.Theater.TheaterName,
                    RoomName = t.Showtime.Room.RoomName,
                    RoomType = t.Showtime.Room.RoomType,
                    StartTime = t.Showtime.StartTime,
                    SeatNumber = t.Seat.SeatNumber,
                    SeatType = t.Seat.SeatType,
                    Price = t.UnitPrice > 0 ? t.UnitPrice : (t.Payment != null ? t.Payment.Amount : (t.Showtime.Price + (t.Seat.SeatType == "VIP" ? 15000m : 0m))),
                    Status = t.Status,
                    BookingTime = t.BookingTime,
                    PaymentStatus = t.BookingOrder != null && t.BookingOrder.Payment != null
                        ? t.BookingOrder.Payment.Status
                        : (t.Payment != null ? t.Payment.Status : "N/A"),
                    CheckedInAt = t.CheckedInAt
                })
                .ToListAsync();
        }

        public async Task<(bool Success, string Message)> CancelOrderAsync(
            int bookingOrderId,
            int userId,
            bool isStaffOverride = false,
            string? actorUsername = null)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await LockOrderAsync(_context, bookingOrderId);
            var order = await _context.BookingOrders
                .Include(o => o.Showtime)
                .Include(o => o.Tickets)
                .Include(o => o.Payment)
                .FirstOrDefaultAsync(o => o.BookingOrderId == bookingOrderId);

            if (order == null)
                return (false, "Không tìm thấy đơn đặt vé.");

            if (!isStaffOverride && order.UserId != userId)
                return (false, "Bạn không có quyền hủy đơn vé này.");

            if (order.Status == StatusConstants.Order.NeedsRefund)
                return (false, "Đơn vé đang chờ hoàn tiền.");

            if (order.Status == StatusConstants.Order.Cancelled || order.Status == StatusConstants.Order.Expired)
                return (false, "Đơn vé đã ở trạng thái hủy hoặc hết hạn.");

            if (order.Tickets.Any(t => t.CheckedInAt.HasValue))
                return (false, "Không thể hủy đơn vé đã có ghế soát vé vào rạp.");

            if (!isStaffOverride && order.Status == StatusConstants.Order.Completed)
            {
                int cutoff = Math.Max(0, _options.CancelCutoffMinutes);
                if (order.Showtime.StartTime <= VietnamTime.Now.AddMinutes(cutoff))
                    return (false, $"Chỉ được hủy vé trước giờ chiếu ít nhất {cutoff} phút.");
            }

            var wasCompleted = order.Status == StatusConstants.Order.Completed;
            order.Status = StatusConstants.Order.Cancelled;
            order.HeldUntil = null;

            if (order.Payment != null)
            {
                order.Payment.Status = wasCompleted ? StatusConstants.Payment.Refunded : StatusConstants.Payment.Failed;
            }

            var releasedSeatIds = new List<int>();
            foreach (var tk in order.Tickets)
            {
                if (tk.Status == StatusConstants.Ticket.Booked || tk.Status == StatusConstants.Ticket.Pending)
                {
                    tk.Status = StatusConstants.Ticket.Cancelled;
                    tk.HeldUntil = null;
                    releasedSeatIds.Add(tk.SeatId);
                }
            }

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = actorUsername ?? $"user#{userId}",
                ActorUserId = userId,
                ActorRole = isStaffOverride ? "Admin/Staff" : "Customer",
                Action = "CANCEL_BOOKING_ORDER",
                EntityName = "BookingOrder",
                EntityId = order.BookingOrderId.ToString(),
                Details = $"Hủy đơn {order.BookingCode} (Trạng thái trước={ (wasCompleted ? "Completed" : "Pending") }, Ghế={releasedSeatIds.Count})"
            });

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            await _seatNotifier.NotifySeatsChangedAsync(order.ShowtimeId, releasedSeatIds, "Available");

            return (true, $"Đã hủy đơn vé {order.BookingCode}.");
        }

        public async Task<bool> CancelTicketAsync(int ticketId, int userId)
        {
            // Do not track the ticket until CancelOrderAsync has acquired its lock.
            var owned = _context.Tickets.Where(t => t.TicketId == ticketId && t.UserId == userId);
            var orderId = await owned.Select(t => t.BookingOrderId).FirstOrDefaultAsync();
            if (orderId.HasValue)
            {
                var (ok, _) = await CancelOrderAsync(orderId.Value, userId);
                return ok;
            }

            var ticket = await owned.Include(t => t.Showtime).FirstOrDefaultAsync(t => t.BookingOrderId == null);
            if (ticket == null || ticket.Status == StatusConstants.Ticket.Cancelled || ticket.CheckedInAt.HasValue)
                return false;

            int cutoff = Math.Max(0, _options.CancelCutoffMinutes);
            if (ticket.Showtime != null && ticket.Showtime.StartTime <= VietnamTime.Now.AddMinutes(cutoff))
                return false;

            ticket.Status = StatusConstants.Ticket.Cancelled;
            ticket.HeldUntil = null;

            var payment = await _context.Payments.FirstOrDefaultAsync(p => p.TicketId == ticketId);
            if (payment != null) payment.Status = StatusConstants.Payment.Refunded;

            await _context.SaveChangesAsync();
            await _seatNotifier.NotifySeatsChangedAsync(ticket.ShowtimeId, new[] { ticket.SeatId }, "Available");
            return true;
        }

        public async Task<int> ReleaseUserPendingTicketsAsync(int userId, int? showtimeId = null)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            var nowVn = VietnamTime.Now;
            var releasedMap = new Dictionary<int, HashSet<int>>();
            int affected = 0;

            var orderQuery = _context.BookingOrders
                .Where(o => o.Status == StatusConstants.Order.Pending);

            if (showtimeId.HasValue)
            {
                int sid = showtimeId.Value;
                orderQuery = orderQuery.Where(o => (o.UserId == userId && o.ShowtimeId == sid)
                                                || (o.ShowtimeId == sid && o.HeldUntil != null && o.HeldUntil <= nowVn));
            }
            else
            {
                orderQuery = orderQuery.Where(o => o.UserId == userId || (o.HeldUntil != null && o.HeldUntil <= nowVn));
            }

            var pendingOrders = await LockPendingOrdersAsync(_context, orderQuery);
            foreach (var order in pendingOrders)
            {
                order.Status = (order.HeldUntil.HasValue && order.HeldUntil <= nowVn)
                    ? StatusConstants.Order.Expired
                    : StatusConstants.Order.Cancelled;
                order.HeldUntil = null;
                if (order.Payment != null && order.Payment.Status == StatusConstants.Payment.Pending)
                    order.Payment.Status = StatusConstants.Payment.Failed;

                foreach (var tk in order.Tickets)
                {
                    if (tk.Status == StatusConstants.Ticket.Pending)
                    {
                        tk.Status = order.Status == StatusConstants.Order.Expired
                            ? StatusConstants.Ticket.Expired
                            : StatusConstants.Ticket.Cancelled;
                        tk.HeldUntil = null;
                        AddReleased(releasedMap, tk.ShowtimeId, tk.SeatId);
                        affected++;
                    }
                }
            }

            // Legacy standalone pending tickets
            var ticketQuery = _context.Tickets
                .Include(t => t.Payment)
                .Where(t => t.Status == StatusConstants.Ticket.Pending && t.BookingOrderId == null);

            if (showtimeId.HasValue)
            {
                int sid = showtimeId.Value;
                ticketQuery = ticketQuery.Where(t => (t.UserId == userId && t.ShowtimeId == sid)
                                                  || (t.ShowtimeId == sid && t.HeldUntil != null && t.HeldUntil <= nowVn));
            }
            else
            {
                ticketQuery = ticketQuery.Where(t => t.UserId == userId || (t.HeldUntil != null && t.HeldUntil <= nowVn));
            }

            var standaloneTickets = await ticketQuery.ToListAsync();
            foreach (var ticket in standaloneTickets)
            {
                ticket.Status = StatusConstants.Ticket.Cancelled;
                ticket.HeldUntil = null;
                if (ticket.Payment != null && ticket.Payment.Status == StatusConstants.Payment.Pending)
                    ticket.Payment.Status = StatusConstants.Payment.Failed;
                AddReleased(releasedMap, ticket.ShowtimeId, ticket.SeatId);
                affected++;
            }

            if (affected > 0 || pendingOrders.Count > 0)
            {
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                await BroadcastSeatChangesAsync(releasedMap, "Available");
            }

            return affected;
        }

        private async Task ExpireStalePendingInShowtimeAsync(
            int showtimeId,
            DateTime nowVn,
            Dictionary<int, HashSet<int>> releasedMap)
        {
            var expiredOrders = await LockPendingOrdersAsync(_context, _context.BookingOrders
                .Where(o => o.ShowtimeId == showtimeId
                         && o.Status == StatusConstants.Order.Pending
                         && o.HeldUntil != null
                         && o.HeldUntil <= nowVn));

            foreach (var order in expiredOrders)
            {
                order.Status = StatusConstants.Order.Expired;
                order.HeldUntil = null;
                if (order.Payment != null && order.Payment.Status == StatusConstants.Payment.Pending)
                    order.Payment.Status = StatusConstants.Payment.Failed;
                foreach (var tk in order.Tickets)
                {
                    if (tk.Status == StatusConstants.Ticket.Pending)
                    {
                        tk.Status = StatusConstants.Ticket.Expired;
                        tk.HeldUntil = null;
                        AddReleased(releasedMap, tk.ShowtimeId, tk.SeatId);
                    }
                }
            }

            var staleTickets = await _context.Tickets
                .Include(t => t.Payment)
                .Where(t => t.ShowtimeId == showtimeId
                         && t.BookingOrderId == null
                         && t.Status == StatusConstants.Ticket.Pending
                         && t.HeldUntil != null
                         && t.HeldUntil <= nowVn)
                .ToListAsync();

            foreach (var st in staleTickets)
            {
                st.Status = StatusConstants.Ticket.Expired;
                st.HeldUntil = null;
                if (st.Payment != null && st.Payment.Status == StatusConstants.Payment.Pending)
                    st.Payment.Status = StatusConstants.Payment.Failed;
                AddReleased(releasedMap, st.ShowtimeId, st.SeatId);
            }

            if (expiredOrders.Count > 0 || staleTickets.Count > 0)
                await _context.SaveChangesAsync();
        }

        private async Task CancelUserExistingPendingOrdersInternalAsync(
            int userId,
            Dictionary<int, HashSet<int>> releasedMap)
        {
            // Hủy toàn bộ đơn Pending Online cũ của user trên MỌI suất chiếu (1 User = 1 Đơn Pending)
            var existingOrders = await LockPendingOrdersAsync(_context, _context.BookingOrders
                .Where(o => o.UserId == userId
                         && o.Status == StatusConstants.Order.Pending
                         && o.BookingChannel == StatusConstants.BookingChannel.Online));

            foreach (var oldOrder in existingOrders)
            {
                oldOrder.Status = StatusConstants.Order.Cancelled;
                oldOrder.HeldUntil = null;
                if (oldOrder.Payment != null && oldOrder.Payment.Status == StatusConstants.Payment.Pending)
                    oldOrder.Payment.Status = StatusConstants.Payment.Failed;

                foreach (var tk in oldOrder.Tickets)
                {
                    if (tk.Status == StatusConstants.Ticket.Pending)
                    {
                        tk.Status = StatusConstants.Ticket.Cancelled;
                        tk.HeldUntil = null;
                        AddReleased(releasedMap, tk.ShowtimeId, tk.SeatId);
                    }
                }
            }

            var legacyPending = await _context.Tickets
                .Include(t => t.Payment)
                .Where(t => t.UserId == userId && t.BookingOrderId == null && t.Status == StatusConstants.Ticket.Pending)
                .ToListAsync();

            foreach (var tk in legacyPending)
            {
                tk.Status = StatusConstants.Ticket.Cancelled;
                tk.HeldUntil = null;
                if (tk.Payment != null && tk.Payment.Status == StatusConstants.Payment.Pending)
                    tk.Payment.Status = StatusConstants.Payment.Failed;
                AddReleased(releasedMap, tk.ShowtimeId, tk.SeatId);
            }

            if (existingOrders.Count > 0 || legacyPending.Count > 0)
                await _context.SaveChangesAsync();
        }

        private BookingOrderDto BuildOrderDto(
            BookingOrder order,
            Showtime showtime,
            List<Seat> seats,
            List<Ticket> tickets,
            Payment? payment,
            DateTime utcNow,
            List<BookingOrderCombo>? combos = null)
        {
            var seatMap = seats.ToDictionary(s => s.SeatId);
            DateTime? heldUntilUtc = order.HeldUntil.HasValue ? VietnamTime.EnsureUtc(order.HeldUntil.Value) : null;
            int remainingSec = heldUntilUtc.HasValue
                ? Math.Max(0, (int)(heldUntilUtc.Value - utcNow).TotalSeconds)
                : 0;

            var comboSummaries = (combos ?? new List<BookingOrderCombo>())
                .Select(c => new OrderComboSummaryDto
                {
                    ComboItemId = c.ComboItemId,
                    Name = c.ComboItem?.Name ?? $"Combo #{c.ComboItemId}",
                    Quantity = c.Quantity,
                    UnitPrice = c.UnitPrice
                })
                .ToList();

            return new BookingOrderDto
            {
                BookingOrderId = order.BookingOrderId,
                BookingCode = order.BookingCode,
                QrPayload = _qrService.BuildQrPayload(order.BookingCode, order.QrSignature),
                ShowtimeId = order.ShowtimeId,
                MovieTitle = showtime.Movie?.Title ?? "",
                AgeRating = showtime.Movie?.AgeRating ?? StatusConstants.AgeRating.P,
                TheaterName = showtime.Room?.Theater?.TheaterName ?? "",
                TheaterAddress = showtime.Room?.Theater?.Address,
                RoomName = showtime.Room?.RoomName ?? "",
                RoomType = showtime.Room?.RoomType ?? StatusConstants.RoomType.Standard2D,
                StartTime = showtime.StartTime,
                BookingChannel = order.BookingChannel,
                CustomerName = order.CustomerName,
                CustomerEmail = order.CustomerEmail,
                ComboAmount = comboSummaries.Sum(c => c.LineTotal),
                TotalAmount = order.TotalAmount,
                Status = order.Status,
                PaymentMethod = payment?.Method ?? StatusConstants.PaymentMethod.VnPay,
                PaymentStatus = payment?.Status ?? StatusConstants.Payment.Pending,
                CreatedAt = order.CreatedAt.ToVietnamTime(),
                HeldUntil = order.HeldUntil?.ToVietnamTime(),
                HeldUntilUtc = heldUntilUtc,
                RemainingSeconds = remainingSec,
                TicketEmailSent = order.TicketEmailSentAt.HasValue,
                Combos = comboSummaries,
                Seats = tickets
                    .OrderBy(t => seatMap.TryGetValue(t.SeatId, out var s) ? s.RowIndex : 0)
                    .ThenBy(t => seatMap.TryGetValue(t.SeatId, out var s) ? s.ColIndex : 0)
                    .Select(t =>
                    {
                        seatMap.TryGetValue(t.SeatId, out var s);
                        return new OrderSeatItemDto
                        {
                            TicketId = t.TicketId,
                            SeatId = t.SeatId,
                            SeatNumber = s?.SeatNumber ?? "",
                            SeatType = s?.SeatType ?? StatusConstants.SeatType.Standard,
                            UnitPrice = t.UnitPrice,
                            Status = t.Status,
                            CheckedInAt = t.CheckedInAt
                        };
                    })
                    .ToList()
            };
        }

        private async Task BroadcastSeatChangesAsync(Dictionary<int, HashSet<int>> map, string state)
        {
            foreach (var kv in map)
            {
                await _seatNotifier.NotifySeatsChangedAsync(kv.Key, kv.Value, state);
            }
        }

        private async Task<List<BookingOrderCombo>> ResolveActiveCombosAsync(IEnumerable<OrderComboInputDto>? requested)
        {
            var merged = (requested ?? Enumerable.Empty<OrderComboInputDto>())
                .Where(c => c != null && c.ComboItemId > 0 && c.Quantity > 0)
                .GroupBy(c => c.ComboItemId)
                .Select(g => new OrderComboInputDto
                {
                    ComboItemId = g.Key,
                    Quantity = Math.Clamp(g.Sum(x => x.Quantity), 1, 10)
                })
                .ToList();

            var result = new List<BookingOrderCombo>();
            if (merged.Count == 0) return result;

            var ids = merged.Select(c => c.ComboItemId).ToList();
            var activeMap = await _context.ComboItems
                .AsNoTracking()
                .Where(c => c.IsActive && ids.Contains(c.ComboItemId))
                .ToDictionaryAsync(c => c.ComboItemId);

            foreach (var item in merged)
            {
                if (activeMap.TryGetValue(item.ComboItemId, out var ci))
                {
                    result.Add(new BookingOrderCombo
                    {
                        ComboItemId = ci.ComboItemId,
                        ComboItem = ci,
                        Quantity = item.Quantity,
                        UnitPrice = ci.Price
                    });
                }
            }
            return result;
        }

        private static void AddReleased(Dictionary<int, HashSet<int>> map, int showtimeId, int seatId)
        {
            if (!map.TryGetValue(showtimeId, out var set))
            {
                set = new HashSet<int>();
                map[showtimeId] = set;
            }
            set.Add(seatId);
        }
    }
}
