"""Exercise anonymous dashboard reads and per-token upload ownership."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
from datetime import datetime, timedelta, timezone
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import Request, urlopen

from acceptance_support import dotnet_executable

parser = argparse.ArgumentParser()
parser.add_argument("--url", required=True)
parser.add_argument("--bundle", required=True, type=Path)
args = parser.parse_args()
root = args.url
guild = "/api/guilds/Stood%20In%20Fire"


def call(path, *, token=None, payload=None, method="GET", status=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    body = None if payload is None else json.dumps(payload).encode()
    try:
        response = urlopen(Request(root + path, body, headers, method=method), timeout=5)
    except HTTPError as error:
        response = error
    with response:
        data = response.read()
        assert response.status == status, (path, response.status, data if status != 200 else "")
        return json.loads(data) if data and status == 200 else None


assert call("/api/dashboard")["publicGuild"] == "Stood In Fire"
assert isinstance(call(guild + "/presence"), list)
assert isinstance(call(guild + "/market/prices?itemId=3858"), list)
call(guild + "/characters", status=401)
call(guild + "/reporting/status", status=401)
call("/api/guilds/other/presence", status=401)

with tempfile.TemporaryDirectory() as folder:
    account = Path(folder) / "_forever_" / "WTF" / "Account" / "Sample" / "91"
    fixture = (Path(__file__).resolve().parents[1] / "fixtures" / "savedvariables-sample.lua").read_text()
    for name, data, written in (("Older-Fixture", fixture, 1735819000),
                                ("Latest-Fixture", fixture, 1735819200),
                                ("Broken-Fixture", "not a valid export", 1735819300)):
        export = account / name / "SavedVariables" / "ForeverPool.lua"
        export.parent.mkdir(parents=True)
        export.write_text(data, encoding="utf-8")
        os.utime(export, (written, written))
    command = [dotnet_executable(), str(args.bundle / "Companion.dll"), "guild-enroll",
               folder, "Stood In Fire", root]
    empty = subprocess.run(command + ["recipes"], capture_output=True, text=True, timeout=20)
    assert empty.returncode == 1 and not empty.stdout and "No saved observations" in empty.stderr
    enrolled = subprocess.run(command + ["bags"], capture_output=True, text=True, timeout=20)
    assert enrolled.returncode == 0 and not enrolled.stderr, "Automatic enrollment failed"
    owner = call(guild + "/reporting/status", token=enrolled.stdout.strip())["owner"]
    assert owner["characterName"] == "Latest Fixture" and owner["realm"] == "Forever (91)"
    assert call(guild + "/characters", token=enrolled.stdout.strip()) == []
print("PASS automatic token request uses the latest eligible export and leaves uploads pending")

label = {"characterName": "Roster Fixture", "realm": "US PvP"}
call("/api/guilds/other/upload-tokens", method="POST", payload=label, status=404)
first = call(guild + "/upload-tokens", method="POST", payload=label)
second = call(guild + "/upload-tokens", method="POST", payload=label)
assert first["token"] != second["token"] and first["characterName"] == label["characterName"]
owner = call(guild + "/reporting/status", token=first["token"])["owner"]
assert owner["characterName"] == label["characterName"] and owner["realm"] == label["realm"] and "token" not in owner
report = {"guid": "Player-public-dashboard-fixture", "realm": "US PvP", "name": label["characterName"], "categories": ["bags", "travel"]}
call(guild + "/reporting/characters", method="PUT", payload=report, status=401)
created = call(guild + "/reporting/characters", token=first["token"], method="PUT", payload=report)
character = "/characters/" + quote(created["id"], safe="")
call(guild + character + "/sharing", token=second["token"], status=403)
assert call(guild + "/characters", token=second["token"]) == []
assert set(call(guild + character + "/sharing", token=first["token"])["shared"]) == {"bags", "travel"}
now = datetime.now(timezone.utc)
old = now - timedelta(minutes=1)
old_point = {"at": int(old.timestamp()), "mapId": 10, "zone": "Fixture Zone", "x": 4200, "y": 5100}
new_point = {"at": int(now.timestamp()), "mapId": 10, "zone": "Fixture Zone", "x": 4400, "y": 5300}


def travel_snapshot(observed, point):
    return {"version": 1, "generation": created["generation"],
            "sections": {"travel": {"observedAt": observed.isoformat(), "data": [point]}}}


for observed, point in ((old, old_point), (now, new_point), (old, old_point)):
    call(guild + character + "/snapshot", token=first["token"], method="PUT", payload=travel_snapshot(observed, point))
owner_view = call(guild + "/inventory/" + quote(created["id"], safe="") + "?progression=true", token=first["token"])
assert next(section for section in owner_view["sections"] if section["category"] == "travel")["data"] == [old_point, new_point]
for token in (None, second["token"]):
    view = call(guild + "/inventory/" + quote(created["id"], safe=""), token=token)
    assert {section["category"] for section in view["sections"]} == {"xp", "professions", "recipes", "quests"}
call(guild + character + "/sharing/travel", token=first["token"], method="PUT",
     payload={"enabled": False, "generation": created["generation"]})
call(guild + character + "/snapshot", token=first["token"], method="PUT",
     payload=travel_snapshot(now, new_point), status=409)
owner_view = call(guild + "/inventory/" + quote(created["id"], safe="") + "?progression=true", token=first["token"])
assert next(section for section in owner_view["sections"] if section["category"] == "travel")["status"] == "notShared"
call(guild + "/inventory/missing/appearance", status=404)
call("/api/guilds/other/inventory/missing/appearance", status=401)
call(guild + "/materials?itemId=3858", token=second["token"], status=403)
print("PASS public dashboard, ungated token issuance, named tokens and independent upload ownership")


def enroll_loot(token, guid, name):
    return call(guild + "/reporting/characters", token=token, method="PUT",
                payload={"guid": guid, "realm": "US PvP", "name": name, "categories": ["loot"]})


def send_loot(token, reporter, guid, observed, inspected, corpses, status=200):
    drop = {"itemId": 883314, "name": "Pool Fixture Fang", "corpses": corpses, "quantity": corpses + 1}
    data = {"guid": guid, "mobs": [{"npcId": 883312, "name": "Pool Fixture Gnoll", "kills": inspected + 2,
                                   "inspected": inspected, "drops": [drop]}]}
    return call(guild + "/characters/" + reporter["id"] + "/snapshot", token=token, method="PUT", status=status,
                payload={"version": 1, "generation": reporter["generation"],
                         "sections": {"loot": {"observedAt": observed.isoformat(), "data": data}}})


guid_a = "Player-loot-first"
guid_b = "Player-loot-second"
one = enroll_loot(first["token"], guid_a, "Loot First")
two = enroll_loot(second["token"], guid_b, "Loot Second")
send_loot(first["token"], one, guid_a, old, 4, 2)
send_loot(second["token"], two, guid_b, now, 6, 1)
assert send_loot(first["token"], one, guid_a, old, 4, 2)["accepted"] == []
send_loot(first["token"], one, guid_b, now, 4, 2, status=400)
send_loot(first["token"], one, guid_a, now, 4, 5, status=400)
view = call(guild + "/loot?query=Pool%20Fixture%20Fang")
assert view == {"nextOffset": None, "mobs": [
    {"npcId": 883312, "name": "Pool Fixture Gnoll", "kills": 14, "inspected": 10,
     "drops": [{"itemId": 883314, "name": "Pool Fixture Fang", "corpses": 3, "quantity": 5}]}
]}
duplicate = enroll_loot(second["token"], guid_a, "Loot First")
send_loot(second["token"], duplicate, guid_a, now, 4, 2)
assert call(guild + "/loot?query=883312") == view
for token, reporter in ((first["token"], one), (second["token"], duplicate)):
    call(guild + "/characters/" + reporter["id"] + "/sharing/loot", token=token, method="PUT",
         payload={"enabled": False, "generation": reporter["generation"]})
send_loot(first["token"], one, guid_a, now, 4, 2, status=409)
assert call(guild + "/loot?query=883312")["mobs"][0]["inspected"] == 6
call("/api/guilds/other/loot", status=401)
print("PASS pooled loot, sample counts, duplicate reports, validation, revocation and guild boundary")
