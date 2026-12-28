"""Local, read-only snapshot service for the AMSResolver monitoring prototype."""
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import argparse
import json
from pathlib import Path
import re
from threading import Event, Lock, Thread
from time import monotonic
import tomllib
from urllib.parse import parse_qs, urlsplit

import pyodbc
from AMSResolver_reconciliation import PILOT_CHANNELS, read_pilot


ROOT = Path(__file__).resolve().parent
HOST = "127.0.0.1"
POLL_SECONDS = 120
PACKAGE_SQL = """
SELECT ChannelID,COUNT_BIG(*) AS packages,COUNT_BIG(Launched) AS launched,COUNT_BIG(Completed) AS completed,COUNT_BIG(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(LocalException)),N''),NULLIF(LTRIM(RTRIM(ErrText)),N''),NULLIF(LTRIM(RTRIM(ErrConfirm)),N'')) IS NOT NULL THEN 1 END) AS errors,MAX(Created) AS latest FROM web.Delivery GROUP BY ChannelID ORDER BY ChannelID
"""
ERROR_SQL = """
SELECT RTRIM(CONVERT(nvarchar(30),Num)) AS channel_code,RTRIM(Element) AS element,COUNT_BIG(*) AS errors FROM web.DeliveryWeAreGo WHERE NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL GROUP BY RTRIM(CONVERT(nvarchar(30),Num)),RTRIM(Element)
"""
CATALOG_SQL = "SELECT ChannelID FROM web.Channel"
FILTER_SQL = "SELECT ChannelID, LoadUnload, ProcessingOrder, IsDisabled FROM web.ChannelFilter"


def utc_now():
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def connection_string(trust_server_certificate):
    config = Path.home() / ".codex" / "config.toml"
    settings = tomllib.loads(config.read_text(encoding="utf-8-sig"))["mcp_servers"]["mssql"]["env"]
    if settings["MSSQL_DB"].lower() != "amos_ii" or settings["MSSQL_USER"].lower() != "mcp_readonly":
        raise ValueError("Unexpected database or login")
    port = int(settings["MSSQL_PORT"])
    if not 1 <= port <= 65535:
        raise ValueError("Invalid SQL Server port")
    def quoted(value):
        return "{" + value.replace("}", "}}") + "}"
    parts = {
        "DRIVER": "ODBC Driver 18 for SQL Server",
        "SERVER": f'tcp:{settings["MSSQL_SERVER"]},{port}',
        "DATABASE": settings["MSSQL_DB"],
        "UID": settings["MSSQL_USER"],
        "PWD": settings["MSSQL_PWD"],
        "Encrypt": "yes",
        "TrustServerCertificate": "yes" if trust_server_certificate else "no",
        "APP": "AMSResolver Local",
    }
    return ";".join(f"{key}={quoted(value)}" for key, value in parts.items())


def source_directions():
    base = ROOT / "Datagram" / "Datagram" / "Seligdar" / "Datagram"
    result = {}
    for folder, direction in (("Loader", "Входящий"), ("Unloader", "Исходящий")):
        for path in (base / folder).glob("*.cs"):
            if re.match(r"^\d{3}_", path.stem):
                result.setdefault(channel_key(path.stem), set()).add((direction, folder))
    return {key: next(iter(values)) for key, values in result.items() if len(values) == 1}


def channel_key(value):
    return value.strip().replace("-", "_").upper()


def aggregate_snapshot(dsn):
    started = monotonic()
    connection = pyodbc.connect(dsn, timeout=5, autocommit=True, readonly=True)
    try:
        connection.timeout = 20
        cursor = connection.cursor()
        cursor.execute("SELECT DB_NAME(), USER_NAME()")
        database, principal = cursor.fetchone()
        if (database.lower(), principal.lower()) != ("amos_ii", "mcp_readonly"):
            raise ValueError("Unexpected database or user")
        tables = []
        for statement in (CATALOG_SQL, FILTER_SQL, PACKAGE_SQL, ERROR_SQL):
            cursor.execute(statement)
            tables.append(cursor.fetchall())
    finally:
        connection.close()

    catalog, filters, packages, early_errors = tables
    directions = source_directions()
    catalog_ids = {channel_key(row[0]): row[0] for row in catalog}
    settings = {}
    for row in filters:
        settings.setdefault(channel_key(row[0]), []).append(row)
    channels = {}
    for name, count, launched, completed, errors, latest in packages:
        key = channel_key(name) if name else ""
        if key in channels:
            previous = channels[key]
            count += previous[1]
            launched += previous[2]
            completed += previous[3]
            errors += previous[4]
            latest = max((value for value in (previous[5], latest) if value is not None), default=None)
        channels[key] = (name or "Без кода", count, launched, completed, errors, latest)
    known_keys = set(catalog_ids) | set(settings) | set(channels)
    early_counts = {}
    unmapped_errors = 0
    for number, element, errors in early_errors:
        key = channel_key(f"{number or ''}_{element or ''}")
        if key in known_keys:
            early_counts[key] = early_counts.get(key, 0) + errors
        else:
            unmapped_errors += errors

    rows = []
    for key in sorted(known_keys):
        options = settings.get(key, [])
        name, count, launched, completed, errors, latest = channels[key] if key in channels else (
            catalog_ids.get(key) or options[0][0], 0, 0, 0, 0, None
        )
        modes = {str(r[1]).strip().lower() for r in options if r[1] is not None}
        states = {r[3] == 1 for r in options}
        direction, folder = directions.get(key, ("Не определено", ""))
        source = f"Обработчик {folder}" if folder else "Источник направления не найден"
        if modes in ({"l"}, {"u"}):
            direction = "Входящий" if modes == {"l"} else "Исходящий"
            source = "Настройка ChannelFilter"
        elif len(modes) > 1:
            direction, source = "Неоднозначно", "Несколько направлений в ChannelFilter"
        rows.append([
            name, count, launched, completed, errors, early_counts.get(key, 0),
            latest.isoformat(sep=" ", timespec="seconds") if latest is not None else None,
            direction, states == {True}, source, key in catalog_ids, bool(options), len(states) > 1,
        ])
    return {
        "rows": rows, "capturedAt": utc_now(), "durationMs": round((monotonic() - started) * 1000),
        "unmappedErrors": unmapped_errors,
    }


def safe_error(error):
    # Expose only the SQLSTATE. Driver messages may contain connection details.
    code = str(error.args[0]) if isinstance(error, pyodbc.Error) and error.args else ""
    if not re.fullmatch(r"[A-Z0-9]{5}", code):
        code = None
    if isinstance(error, pyodbc.Error) and "certificate" in str(error).lower():
        return f"Ошибка проверки сертификата SQL Server ({code or 'ODBC'})."
    return f"Ошибка опроса SQL Server ({code})." if code else "Ошибка конфигурации или обработки SQL-среза."


def serve(dsn, port):
    state = {"snapshot": None, "error": None, "lastAttemptAt": None}
    lock = Lock()
    stop = Event()

    def poll():
        while not stop.is_set():
            try:
                snapshot = aggregate_snapshot(dsn)
                with lock:
                    state.update(snapshot=snapshot, error=None, lastAttemptAt=utc_now())
            except Exception as error:
                with lock:
                    state.update(error=safe_error(error), lastAttemptAt=utc_now())
            stop.wait(POLL_SECONDS)

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            path = urlsplit(self.path)
            if path.path.startswith("/api/pilot/"):
                code = path.path.rsplit("/", 1)[-1]
                period = parse_qs(path.query).get("period", ["latest"])[0]
                if code not in PILOT_CHANNELS or period not in {"latest", "current"}:
                    self.send_error(404)
                    return
                try:
                    detail = read_pilot(dsn, code, period)
                    detail["capturedAt"] = utc_now()
                except Exception as error:
                    self.respond(json.dumps({"error": safe_error(error)}, ensure_ascii=False).encode(),
                                 "application/json; charset=utf-8", 503)
                    return
                self.respond(json.dumps(detail, default=str, ensure_ascii=False).encode(),
                             "application/json; charset=utf-8")
            elif self.path == "/api/journal":
                with lock:
                    payload = json.dumps(state | {"pollSeconds": POLL_SECONDS}, ensure_ascii=False).encode()
                self.respond(payload, "application/json; charset=utf-8")
            elif self.path in ("/", "/prototype.html"):
                self.respond((ROOT / "prototype.html").read_bytes(), "text/html; charset=utf-8")
            elif self.path == "/AMSResolver_snapshot.local.js":
                snapshot_file = ROOT / "AMSResolver_snapshot.local.js"
                payload = snapshot_file.read_bytes() if snapshot_file.is_file() else b""
                self.respond(payload, "application/javascript; charset=utf-8")
            else:
                self.send_error(404)

        def respond(self, payload, mime_type, status=200):
            self.send_response(status)
            self.send_header("Content-Type", mime_type)
            self.send_header("Content-Length", str(len(payload)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(payload)

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer((HOST, port), Handler) as server:
        Thread(target=poll, daemon=True).start()
        print(f"AMSResolver: http://{HOST}:{port}/", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
        finally:
            stop.set()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--check", action="store_true", help="Run one read-only poll and exit")
    parser.add_argument("--trust-server-certificate", action="store_true")
    args = parser.parse_args()
    try:
        dsn = connection_string(args.trust_server_certificate)
        if args.check:
            snapshot = aggregate_snapshot(dsn)
            print(json.dumps({key: value for key, value in snapshot.items() if key != "rows"} |
                             {"channels": len(snapshot["rows"]), "packages": sum(row[1] for row in snapshot["rows"])}))
        else:
            serve(dsn, args.port)
    except Exception as error:
        raise SystemExit(safe_error(error)) from None


if __name__ == "__main__":
    main()
