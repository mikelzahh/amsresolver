"""Read-only pilot detail for outgoing exchange in amos_ii."""
from datetime import timedelta

import pyodbc


PILOT_CHANNELS = {
    "217": "217_WORKORDER-TOIR-GDP",
    "219": "219_TMCUSED-TOIR-GDP",
    "220": "220_LOGDISCIPLINE-TOIR-GDP",
}


def as_records(cursor):
    columns = [column[0] for column in cursor.description]
    return [dict(zip(columns, row)) for row in cursor.fetchall()]


def read_pilot(dsn, code, period="latest"):
    channel = PILOT_CHANNELS[code]
    # The identifier is restricted to the three reviewed tables above.
    table = f"web.[{channel}]"
    batch_error = """COALESCE(NULLIF(LTRIM(RTRIM(p.LocalException)), N''),
                              NULLIF(LTRIM(RTRIM(p.ErrText)), N'')) IS NOT NULL"""
    row_error = """COALESCE(NULLIF(LTRIM(RTRIM(r.LocalException)), N''),
                            NULLIF(LTRIM(RTRIM(r.ErrText)), N'')) IS NOT NULL"""
    connection = pyodbc.connect(dsn, timeout=5, autocommit=True, readonly=True)
    try:
        connection.timeout = 20
        cursor = connection.cursor()
        cursor.execute("SELECT MAX(Created), CAST(GETDATE() AS date) FROM web.Delivery WHERE ChannelID=?", channel)
        latest, db_today = cursor.fetchone()
        last_day = latest.date() if period == "latest" and latest else db_today
        start, end = last_day - timedelta(days=6), last_day + timedelta(days=1)
        parameters = (channel, start, end)

        cursor.execute(f"""
            WITH PackageFacts AS (
                SELECT p.DeliveryID, p.Launched, p.Completed,
                    CASE WHEN {batch_error} THEN 1 ELSE 0 END AS HasError,
                    CASE WHEN EXISTS (SELECT 1 FROM {table} AS r WHERE r.DeliveryID=p.DeliveryID)
                         THEN 1 ELSE 0 END AS HasRows
                FROM web.Delivery AS p
                WHERE p.ChannelID=? AND p.Created>=? AND p.Created<?
            )
            SELECT COUNT_BIG(*) AS packages, COUNT_BIG(Launched) AS launched,
                COUNT_BIG(Completed) AS completed,
                COUNT_BIG(CASE WHEN HasError=1 THEN 1 END) AS packageErrors,
                COUNT_BIG(CASE WHEN HasRows=0 THEN 1 END) AS packagesWithoutRows,
                COUNT_BIG(CASE WHEN Launched IS NULL THEN 1 END) AS withoutLaunch,
                COUNT_BIG(CASE WHEN Launched IS NOT NULL AND Completed IS NULL THEN 1 END)
                    AS launchedWithoutCompletion
            FROM PackageFacts
        """, parameters)
        totals = as_records(cursor)[0]

        cursor.execute(f"""
            SELECT COUNT_BIG(*) AS channelRows, COUNT_BIG(DISTINCT r.id_wo_toir) AS orders,
                COUNT_BIG(CASE WHEN {row_error} THEN 1 END) AS rowErrors
            FROM {table} AS r JOIN web.Delivery AS p ON p.DeliveryID=r.DeliveryID
            WHERE p.ChannelID=? AND p.Created>=? AND p.Created<?
        """, parameters)
        totals.update(as_records(cursor)[0])

        cursor.execute(f"""
            SELECT TOP (40) p.DeliveryID AS delivery, p.Created AS created,
                p.Launched AS launched, p.Completed AS completed, r.rowsInPackage,
                CASE WHEN {batch_error} THEN 1 ELSE 0 END AS hasError
            FROM web.Delivery AS p
            CROSS APPLY (SELECT COUNT_BIG(*) AS rowsInPackage FROM {table} AS r
                         WHERE r.DeliveryID=p.DeliveryID) AS r
            WHERE p.ChannelID=? AND p.Created>=? AND p.Created<?
            ORDER BY CASE WHEN {batch_error} OR r.rowsInPackage=0 OR p.Launched IS NULL
                               OR p.Completed IS NULL THEN 0 ELSE 1 END,
                p.Created DESC, p.DeliveryID DESC
        """, parameters)
        packages = as_records(cursor)

        cursor.execute(f"""
            SELECT TOP (40) r.DeliveryID AS delivery, r.entityID AS entity,
                r.itemID AS item, r.id_wo_toir AS workOrder, p.Created AS created,
                CASE WHEN {row_error} THEN 1 ELSE 0 END AS hasError
            FROM {table} AS r JOIN web.Delivery AS p ON p.DeliveryID=r.DeliveryID
            WHERE p.ChannelID=? AND p.Created>=? AND p.Created<?
            ORDER BY hasError DESC, p.Created DESC, r.DeliveryID DESC, r.itemID DESC
        """, parameters)
        rows = as_records(cursor)

        early_args = (code, channel[4:].replace("-", "_"), start, end)
        cursor.execute("""
            SELECT COUNT_BIG(*) AS earlyErrors
            FROM web.DeliveryWeAreGo
            WHERE Num=? AND RTRIM(Element)=? AND Created>=? AND Created<?
                AND NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL
        """, early_args)
        totals.update(as_records(cursor)[0])
        cursor.execute("""
            SELECT TOP (40) WeAreGoID AS observation, Created AS created
            FROM web.DeliveryWeAreGo
            WHERE Num=? AND RTRIM(Element)=? AND Created>=? AND Created<?
                AND NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL
            ORDER BY Created DESC, WeAreGoID DESC
        """, early_args)
        early = as_records(cursor)
    finally:
        connection.close()

    # Keys can exceed the exact integer range of browser JavaScript.
    for record in packages + rows + early:
        for key in ("delivery", "entity", "item", "workOrder", "observation"):
            if key in record and record[key] is not None:
                record[key] = str(record[key])

    return {
        "channel": code, "from": start, "to": end - timedelta(days=1),
        "period": period, "latestPackage": latest, "totals": totals,
        "packages": packages, "rows": rows, "early": early,
        "expected": None, "sent": None,
    }
