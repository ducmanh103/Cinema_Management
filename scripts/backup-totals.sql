SELECT (SELECT count(*) FROM "BookingOrders"),
       (SELECT count(*) FROM "Tickets"),
       count(*), coalesce(sum("Amount"), 0)
FROM "Payments" WHERE "Status" = 'Completed';
