from acceptance_support import dotnet_executable

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import Request, urlopen

parser = argparse.ArgumentParser()
parser.add_argument("--url", default="http://127.0.0.1:5115")
parser.add_argument("--verify-persisted", action="store_true")
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
bundle = root / "companion/desktop/bin/guild"
dotnet = dotnet_executable()
engine = [dotnet, bundle / "Companion.dll"]
guild = "Stood In Fire"
prefix = args.url + "/api/guilds/" + quote(guild)
alice = "fixture-host-member-alice-0042"
bob = "fixture-host-member-bob-0043"
other = "fixture-host-member-other-0044"


def call(path, token=alice, payload=None, expected=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    data = None if payload is None else json.dumps(payload).encode()
    request = Request(prefix + path, data=data, method="GET" if data is None else "PUT", headers=headers)
    try:
        response = urlopen(request, timeout=5)
    except HTTPError as error:
        response = error
    with response:
        body = response.read()
        assert response.status == expected, (path, response.status, body)
        return json.loads(body) if response.status == 200 else None


prices = "/market/prices?itemId=12359"
inventory = "/inventory/characters"
call(inventory, None, expected=401)
call(inventory, other, expected=403)
if args.verify_persisted:
    assert len(call(inventory)) == 2
    owned = call("/characters")
    assert len(owned) == 1
    sections = call("/inventory/" + owned[0]["id"])["sections"]
    assert next(s for s in sections if s["category"] == "bags")["data"][0]["quantity"] == 12
    assert call(prices) == []
    print("PASS PostgreSQL retains character registration, uploaded stock and market revocation after API restart")
    raise SystemExit

with tempfile.TemporaryDirectory() as folder:
    target = Path(folder) / "_forever_/WTF/Account/Sample/US PvP/Fixture/SavedVariables/ForeverPool.lua"
    target.parent.mkdir(parents=True)
    shutil.copyfile(root / "fixtures/savedvariables-market.lua", target)
    env = dict(os.environ, FOREVER_POOL_TOKEN=alice)
    preview = subprocess.check_output(engine + ["guild-preview", folder, guild, args.url, "bags", "market"], env=env)
    document = json.loads(preview)
    assert set(document["sections"]) == {"bags", "market"}
    assert call(inventory) == []
    worker = subprocess.Popen(engine + ["guild-auto", folder, guild, args.url, "bags", "market"], env=env)
    try:
        for _ in range(40):
            existing = call("/characters")
            reported = call(prices)
            if existing and reported:
                break
            time.sleep(.15)
        assert len(existing) == 1 and len(reported) == 3
    finally:
        worker.terminate()
        worker.wait(timeout=5)

    alice_id = existing[0]["id"]
    identity = {"guid": "Player-fixture-guild", "realm": "US PvP", "name": "Fixture Guild Reporter", "categories": ["bags"]}
    bob_report = call("/reporting/characters", bob, identity)
    assert bob_report["id"] != alice_id
    assert call("/inventory/" + alice_id, bob)["reportedBy"] == "alice"
    alice_route = "/characters/" + alice_id
    same = call("/reporting/characters", alice, {**identity, "categories": ["market"]})
    assert same["id"] == alice_id
    change = {"enabled": False, "generation": same["generation"]}
    call(alice_route + "/sharing/market", bob, change, expected=403)
    assert call(prices + "&market=" + quote("us-pvp-Alliance"))[0]["priceObservedAt"] is not None
    assert all(row["priceObservedAt"] is None for row in reported if row["source"] == "TSM")
    assert {row["kind"] for row in reported if row["source"] == "TSM"} == {"lowest-listing", "market-average"}
    assert call("/market/prices?itemId=12358") == []
    assert {q["name"] for q in call("/market/prices?itemId=thorium")} == {"Thorium Bar"}
    assert len(call("/market/prices?query=thorium")) == 3
    call(alice_route + "/sharing/market", alice, change)
    assert call(prices) == []
    rediscovered = call("/reporting/characters", alice, {**identity, "categories": ["market"]})
    assert "market" not in rediscovered["shared"]
    print("PASS guild preview, self-report enrollment, member ownership, source-specific AH timestamps, and revocation")
