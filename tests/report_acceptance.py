from acceptance_support import dotnet_executable

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from contextlib import ExitStack
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import Request, urlopen

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument("--bundle", type=Path, default=root / "companion/desktop/bin/character-report")
bundle = parser.parse_args().bundle.resolve()
dotnet = dotnet_executable()
fixture = root / "fixtures/savedvariables-report.lua"
guild = "Stood In Fire"
origin = "http://127.0.0.1:5114"
prefix = origin + "/api/guilds/" + quote(guild)
character = quote("US PvP:Player-fixture-report")
progress = ["xp", "professions", "equipment", "reputations", "quests"]


def api(path, payload=None, expected=200):
    data = None if payload is None else json.dumps(payload).encode()
    request = Request(prefix + path, data=data, method="GET" if data is None else "PUT",
                      headers={"Content-Type": "application/json", "X-Forever-Pool-Local": "1"})
    try:
        response = urlopen(request, timeout=3)
    except HTTPError as error:
        response = error
    with response:
        content = response.read()
        assert response.status == expected, (path, response.status, content)
        return json.loads(content) if response.status == 200 else None


def wait(check):
    for _ in range(45):
        try:
            result = check()
            if result:
                return result
        except (OSError, AssertionError):
            pass
        time.sleep(.2)
    raise AssertionError("Expected local report did not appear.")


def stop(process):
    if process.poll() is None:
        process.terminate()
    process.wait(timeout=5)


with ExitStack() as cleanup:
    folder = Path(cleanup.enter_context(tempfile.TemporaryDirectory()))
    target = folder / "_forever_/WTF/Account/Sample/US PvP/Report-Fixture/SavedVariables/ForeverPool.lua"
    target.parent.mkdir(parents=True)
    shutil.copyfile(fixture, target)
    env = dict(os.environ, LocalAuto="true", LocalPort="5114", LocalGuild=guild, LocalStore=str(folder / "store"))
    service = subprocess.Popen([dotnet, "ForeverPool.dll"], cwd=bundle / "local-api", env=env, stdout=subprocess.DEVNULL)
    cleanup.callback(stop, service)
    wait(lambda: api("/local/status")["mode"] == "forever-pool-local")

    engine = [dotnet, bundle / "Companion.dll"]
    preview = json.loads(subprocess.check_output(engine + [
        "preview", origin, guild, "unused", "Player-fixture-report", target, "xp", "quests"
    ], env=env))
    assert set(preview["sections"]) == {"xp", "quests"}
    assert "objectives" in preview["sections"]["quests"]["data"]["entries"][0]

    sync = subprocess.Popen(engine + ["local-auto", folder, guild, "bags", *progress], env=env)
    cleanup.callback(stop, sync)

    def report():
        sections = {r["category"]: r for r in api("/inventory/" + character)["sections"]}
        return sections if sections["quests"]["status"] == "known" else None

    sections = wait(report)
    assert sections["bags"]["data"][0]["slot"] == 4 and sections["bank"]["status"] == "notShared"
    assert sections["xp"]["data"] == {"level": 34, "current": 18400, "maximum": 36000, "rested": 1200}
    assert sections["professions"]["data"]["entries"][0]["rank"] == 225
    assert sections["equipment"]["data"]["armor"] == 1280
    gear = {entry["slot"]: entry for entry in sections["equipment"]["data"]["entries"]}
    assert gear[5]["enchantId"] == 1891 and gear[9]["enchantId"] == 0 and gear[10]["enchantId"] is None
    assert sections["reputations"]["data"]["partial"] is True
    assert sections["reputations"]["data"]["entries"][0]["standingName"] == "Friendly"
    quests = sections["quests"]["data"]["entries"]
    assert quests[0]["objectives"][0]["fulfilled"] == 2 and quests[1]["ready"] is True
    assert len({sections[section]["observedAt"] for section in progress}) == len(progress)
    print("PASS selective preview, auto-discovery, bags, XP, professions, armor and gear, faction standings, and active quests")

    sharing = api("/characters/" + character + "/sharing")
    invalid = {"version": 1, "generation": sharing["generation"], "sections": {
        "xp": {"observedAt": "2025-01-03T10:00:00Z", "data": {
            "level": 34, "current": 4000, "maximum": 36000, "unexpected": "reject"}}}}
    api("/characters/" + character + "/snapshot", invalid, expected=400)
    api("/characters/" + character + "/sharing/quests", {"enabled": False, "generation": sharing["generation"]})
    revoked = next(r for r in api("/inventory/" + character)["sections"] if r["category"] == "quests")
    assert revoked["status"] == "notShared" and revoked["data"] is None
    assert next(r for r in api("/inventory/" + character)["sections"] if r["category"] == "xp") == sections["xp"]
    print("PASS invalid report rejection, independent section times, and immediate quest revocation")
