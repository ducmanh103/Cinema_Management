using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CinemaManagement.Data;

public sealed class SchemaHealthCheck(CinemaDbContext db) : IHealthCheck
{
    // Applied once inside the startup transaction. No backfill of historical email.
    internal const string VersionOne = """
        CREATE INDEX IF NOT EXISTS "IX_Payments_TransactionId" ON "Payments" ("TransactionId")
            WHERE "TransactionId" IS NOT NULL;
        CREATE TABLE "TicketEmailOutbox" (
            "OrderId" int PRIMARY KEY REFERENCES "BookingOrders"("BookingOrderId") ON DELETE CASCADE,
            "ForceResend" boolean NOT NULL DEFAULT false,
            "Attempts" int NOT NULL DEFAULT 0,
            "QueuedAt" timestamptz NOT NULL DEFAULT now(),
            "NextAttempt" timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX "IX_EmailDue" ON "TicketEmailOutbox" ("NextAttempt") WHERE "Attempts" < 6;
        CREATE OR REPLACE FUNCTION cinema_queue_ticket_email() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW."Status" = 'Completed'
                AND (TG_OP = 'INSERT' OR OLD."Status" IS DISTINCT FROM NEW."Status")
                AND (NEW."BookingChannel" = 'Online' OR nullif(NEW."CustomerEmail", '') IS NOT NULL)
                AND NEW."TicketEmailSentAt" IS NULL THEN
                INSERT INTO "TicketEmailOutbox" ("OrderId") VALUES (NEW."BookingOrderId")
                ON CONFLICT DO NOTHING;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER cinema_ticket_email AFTER INSERT OR UPDATE OF "Status" ON "BookingOrders"
            FOR EACH ROW EXECUTE FUNCTION cinema_queue_ticket_email();
        INSERT INTO "CinemaSchema" ("Version") VALUES (1);
        """;

    // Parse required column names without reading customer records. Check the indexes used by checkout.
    internal const string Query = """
        WITH required_columns AS (
            SELECT u."EmailHash", u."SecurityStamp", o."TicketEmailSentAt", o."HeldUntil",
                   t."CheckedInAt", p."TransactionId", q."NextAttempt", a."TimestampUtc"
            FROM "Users" u, "BookingOrders" o, "Tickets" t, "Payments" p,
                 "TicketEmailOutbox" q, "AuditLogs" a LIMIT 0
        )
        SELECT EXISTS (SELECT FROM "CinemaSchema" WHERE "Version" = 1)
            AND EXISTS (SELECT FROM pg_trigger WHERE tgname = 'cinema_ticket_email'
                        AND tgrelid = '"BookingOrders"'::regclass AND tgenabled IN ('O','A'))
            AND (SELECT count(*) FROM pg_index WHERE indisvalid AND indisunique AND indexrelid IN
                ('"UQ_Ticket_Showtime_Seat"'::regclass, '"UQ_Payments_BookingOrderId"'::regclass,
                 '"UQ_BookingOrders_User_Pending"'::regclass)) = 3 AS "Value"
        """;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
        => await db.Database.SqlQueryRaw<bool>(Query).SingleAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cinema schema not ready");
}
