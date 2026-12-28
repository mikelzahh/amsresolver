"""Start the installed SQL MCP with settings loaded before server import."""
import os
from pathlib import Path
import sys
import tomllib


def main():
    path = Path.home() / ".codex" / "config.toml"
    try:
        env = tomllib.loads(path.read_text(encoding="utf-8-sig"))["mcp_servers"]["mssql"]["env"]
    except (OSError, KeyError, ValueError, TypeError):
        sys.exit("Cannot read [mcp_servers.mssql.env] from ~/.codex/config.toml")
    keys = ("MSSQL_SERVER", "MSSQL_PORT", "MSSQL_DB", "MSSQL_USER", "MSSQL_PWD")
    for key in keys:
        if not isinstance(env.get(key), str) or not env[key].strip():
            sys.exit("Missing setting: " + key)
    if not env["MSSQL_PORT"].isascii() or not env["MSSQL_PORT"].isdigit() or not 1 <= int(env["MSSQL_PORT"]) <= 65535:
        sys.exit("Invalid MSSQL_PORT")
    os.environ.update({key: env[key] for key in keys})
    os.environ["READ_ONLY"] = "true"
    from dreez_mssql_mcp import server
    if server.READ_ONLY is not True or any(getattr(server, k, None) != env[k] for k in keys):
        sys.exit("SQL MCP settings validation failed")
    if sys.argv[1:] == ["--check"]:
        print("SQL MCP: five settings verified, READ_ONLY=true. No connection attempted.")
        return
    server.main()


if __name__ == "__main__":
    main()
