from contextlib import contextmanager
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
from urllib.request import urlopen

from acceptance_support import dotnet_executable

root = Path(__file__).resolve().parents[1]
dotnet = dotnet_executable()
api = root / "api" / "obj" / "mcp-check"
guild_bundle = root / "companion" / "desktop" / "bin" / "guild"


def run(*command, env=None):
    subprocess.run(command, cwd=root, env=env, check=True)


def test(name, *arguments, env):
    run(sys.executable, root / "tests" / name, *arguments, env=env)


@contextmanager
def service(port, env):
    origin = f"http://127.0.0.1:{port}"
    with tempfile.TemporaryFile() as log:
        process = subprocess.Popen([dotnet, api / "ForeverPool.dll", "--urls", origin],
                                   cwd=root / "api", env=env, stdout=log, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 20
            while process.poll() is None and time.monotonic() < deadline:
                try:
                    with urlopen(origin + "/healthz", timeout=1) as response:
                        if response.status == 200:
                            break
                except OSError:
                    time.sleep(.15)
            else:
                raise RuntimeError(f"Fixture API at {origin} did not start.")
            yield origin
        except Exception:
            log.seek(0)
            sys.stderr.write(log.read().decode("utf-8", errors="replace"))
            raise
        finally:
            if process.poll() is None:
                process.terminate()
            process.wait(timeout=10)


def main():
    run(dotnet, "publish", "api/ForeverPool.csproj", "-c", "Release", "-o", api)
    run(dotnet, "build", "mcp/ForeverPool.Mcp.csproj")
    run(dotnet, "build", "companion/Companion.csproj", "-o", guild_bundle)
    shutil.copytree(api, guild_bundle / "local-api", dirs_exist_ok=True)

    config = dict(os.environ, LocalAuto="false", FixtureMemory="true",
                  MarketCatalogEnabled="false", SelfReporting="false", PublicDashboardGuild="", TokenRequestsGuild="")
    for key in ("ConnectionStrings__Pool", "DATABASE_URL", "RosterJson"):
        config.pop(key, None)
    fixture = dict(config, Roster=str(root / "fixtures" / "roster.json"))
    with service(5087, fixture) as origin:
        test("acceptance.py", "--url", origin, env=fixture)
    test("report_acceptance.py", "--bundle", guild_bundle, env=config)
    test("mcp_acceptance.py", env=config)

    guild = dict(config, RosterJson=json.dumps({
        "members": [
            {"guild": "Stood In Fire", "id": "alice", "token": "fixture-host-member-alice-0042"},
            {"guild": "Stood In Fire", "id": "bob", "token": "fixture-host-member-bob-0043"},
            {"guild": "other", "id": "outside", "token": "fixture-host-member-other-0044"}
        ],
        "characters": []
    }), SelfReporting="true")
    postgres = os.environ.get("FOREVER_POOL_TEST_POSTGRES")
    if postgres:
        guild.update(ConnectionStrings__Pool=postgres, FixtureMemory="false")
    with service(5115, guild) as origin:
        test("guild_acceptance.py", "--url", origin, env=guild)
    if postgres:
        with service(5115, guild) as origin:
            test("guild_acceptance.py", "--url", origin, "--verify-persisted", env=guild)
    public = dict(guild, PublicDashboardGuild="Stood In Fire", TokenRequestsGuild="Stood In Fire",
                  PublicMcpApiOrigin="http://127.0.0.1:5116")
    with service(5116, public) as origin:
        test("public_dashboard.py", "--url", origin, "--bundle", guild_bundle, env=public)


if __name__ == "__main__":
    main()
