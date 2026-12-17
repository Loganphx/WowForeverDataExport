from acceptance_support import dotnet_executable
from datetime import datetime, timezone, timedelta

import argparse
import json
import os
from pathlib import Path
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
history = "/market/history?itemId=12359"
scans = "/market/scans?itemId=3858&quantity=40"
inventory = "/inventory/characters"
call(inventory, None, expected=401)
call(inventory, other, expected=403)
call(history, None, expected=401)
call(history, other, expected=403)
call(scans, other, expected=403)
call("/presence", other, expected=403)
if args.verify_persisted:
    assert len(call(inventory)) == 2
    owned = call("/characters")
    assert len(owned) == 1
    sections = call("/inventory/" + owned[0]["id"])["sections"]
    assert next(s for s in sections if s["category"] == "bags")["data"][0]["quantity"] == 12
    assert call(prices) == []
    assert call(history) == []
    assert [q["copper"] for q in call("/market/history?itemId=12358")] == [800, 900]
    sample = call(scans)
    assert len(sample["history"]) == 1 and sample["selected"]["market"].endswith("Horde")
    print("PASS PostgreSQL retains auction history, first-party scan data and revocation after API restart")
    raise SystemExit

with tempfile.TemporaryDirectory() as folder:
    target = Path(folder) / "_forever_/WTF/Account/Sample/US PvP/Fixture/SavedVariables/ForeverPool.lua"
    target.parent.mkdir(parents=True)
    target.write_text((root / "fixtures/savedvariables-market.lua").read_text(encoding="utf-8")
                      + '\nForeverPoolLoot = { [100] = { ["name"] = "Fixture Gnoll", ["kills"] = 4, ["inspected"] = 2,'
                      + ' ["items"] = { [42] = { ["name"] = "Fixture Fang", ["corpses"] = 1, ["quantity"] = 2 } } } }\n',
                      encoding="utf-8")
    env = dict(os.environ, FOREVER_POOL_TOKEN=alice)
    preview = subprocess.check_output(engine + ["guild-preview", folder, guild, args.url, "bags", "market"], env=env)
    document = json.loads(preview)
    assert set(document["sections"]) == {"bags", "market"}
    assert call(inventory) == []
    scan_preview = subprocess.check_output(engine + ["guild-preview", folder, guild, args.url, "auction"], env=env)
    auction_preview = json.loads(scan_preview)["sections"]
    assert set(auction_preview) == {"auction"} and len(auction_preview["auction"]["data"]["backlog"]) == 1
    presence_preview = subprocess.check_output(engine + ["guild-preview", folder, guild, args.url, "presence"], env=env)
    presence_fixture = json.loads(presence_preview)["sections"]["presence"]["data"]
    assert presence_fixture["online"] == ["Friend-Realm"] and presence_fixture["changes"][0]["online"] is True
    assert presence_fixture["members"][1] == {"name": "Other-Realm", "level": 31, "class": "Hunter", "online": False}
    second_export = target.parents[3] / "91/Logan-Phx/SavedVariables/ForeverPool.lua"
    second_export.parent.mkdir(parents=True)
    second_export.write_text(target.read_text(encoding="utf-8").replace('["realm"] = "US PvP"', '["realm"] = ""'), encoding="utf-8")
    scoped_env = dict(env, FOREVER_POOL_GUILD_CHARACTER="Logan Phx")
    scoped_preview = json.loads(subprocess.check_output(
        engine + ["guild-preview", folder, guild, args.url, "presence"], env=scoped_env))
    assert scoped_preview["name"] == "Logan Phx" and scoped_preview["realm"] == "Forever (91)"
    assert scoped_preview["sections"]["presence"]["data"]["realm"] == "Forever (91)"
    second_export.unlink()
    loot_preview = json.loads(subprocess.check_output(
        engine + ["guild-preview", folder, guild, args.url, "loot"], env=env))["sections"]
    assert loot_preview["loot"]["data"]["mobs"][0]["drops"][0]["quantity"] == 2
    call("/loot", other, expected=403)
    worker = subprocess.Popen(engine + ["guild-auto", folder, guild, args.url, "bags", "market", "auction", "loot"], env=env)
    try:
        for _ in range(40):
            existing = call("/characters")
            reported = call(prices)
            loot = call("/loot?query=Fixture%20Fang")["mobs"]
            if existing and reported and loot:
                break
            time.sleep(.15)
        assert len(existing) == 1 and len(reported) == 3
        assert loot[0]["npcId"] == 100 and loot[0]["inspected"] == 2 and loot[0]["drops"][0]["corpses"] == 1
    finally:
        worker.terminate()
        worker.wait(timeout=5)

    alice_id = existing[0]["id"]
    identity = {"guid": "Player-fixture-guild", "realm": "US PvP", "name": "Fixture Guild Reporter", "categories": ["bags"]}
    bob_report = call("/reporting/characters", bob, {**identity, "categories": ["market", "recipes", "auction", "presence"]})
    assert bob_report["id"] != alice_id
    assert call("/inventory/" + alice_id, bob)["reportedBy"] == "alice"
    progression = "/inventory/" + alice_id + "?progression=true"
    assert {s["category"] for s in call(progression, bob)["sections"]} == {"xp", "professions", "recipes", "quests"}
    assert {s["category"] for s in call(progression)["sections"]} == {"equipment", "xp", "professions", "recipes", "quests", "travel"}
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
    assert {"itemId": 12359, "name": "Thorium Bar"} in call("/market/items")["quotes"]
    call("/market/items", other, expected=403)
    assert len(call(history)) == 3
    market = {"itemId": 12359, "market": "us-pvp-Alliance", "source": "Mastercraft", "kind": "lowest-listing"}
    def snapshot(generation, observed, rows):
        return {"version": 1, "generation": generation,
                "sections": {"market": {"observedAt": observed, "data": rows}}}

    earlier = {**market, "copper": 4200, "priceObservedAtUnix": 1735815600}
    later = {**market, "copper": 4600, "priceObservedAtUnix": 1735820000}
    update = snapshot(same["generation"], "2025-01-02T16:00:00Z", [earlier, later])
    assert call(alice_route + "/snapshot", alice, update)["accepted"] == ["market"]
    assert call(alice_route + "/snapshot", alice, update)["accepted"] == []
    assert call(alice_route + "/snapshot", alice,
                snapshot(same["generation"], "2025-01-02T15:00:00Z", [earlier]))["accepted"] == []
    assert [q["copper"] for q in call(history) if q["source"] == "Mastercraft"] == [4200, 4600]
    assert len([q for q in call(history) if q["source"] == "TSM"]) == 2
    assert {q["name"] for q in call("/market/history?query=thorium")} == {"Thorium Bar"}
    bob_route = "/characters/" + bob_report["id"] + "/snapshot"
    second = {**earlier, "itemId": 12358, "copper": 800}
    call(bob_route, bob, snapshot(bob_report["generation"], "2025-01-02T16:00:00Z", [second]))
    call(bob_route, bob, snapshot(bob_report["generation"], "2025-01-02T17:00:00Z",
                                [{**second, "copper": 900, "priceObservedAtUnix": 1735820000}]))
    call(bob_route, bob, {"version": 1, "generation": bob_report["generation"], "sections": {
        "recipes": {"observedAt": "2025-01-02T17:00:00Z", "data": [{"name": "Fixture Warder gear", "outputItemId": 12358,
            "reagents": [{"itemId": 3858, "quantity": 28}, {"itemId": 3858, "quantity": 11},
                         {"itemId": 3860, "quantity": 1}, {"itemId": 12359, "quantity": 3}]}]}}})
    craft_matches = call("/crafters?outputItemId=12358")
    assert [r["characterId"] for r in craft_matches if r["result"]] == [bob_report["id"]]
    candidates = call("/gear/candidates")
    assert candidates["recipeOutputs"] == [12358] and set(candidates["pricedItems"]) == {12358, 12359, 3858, 3860}
    call(alice_route + "/sharing/market", alice, change)
    assert call(prices) == []
    assert all(item["itemId"] != 12359 for item in call("/market/items")["quotes"])
    assert call(history) == []
    call(alice_route + "/snapshot", alice, update, expected=409)
    assert call(history) == []
    rediscovered = call("/reporting/characters", alice, {**identity, "categories": ["market"]})
    assert "market" not in rediscovered["shared"]

    first_scan = call(scans)["selected"]
    assert first_scan["variants"][0]["estimate"] == {"requestedUnits": 40, "purchasedUnits": 40, "copper": 7500, "missingUnits": 0}
    assert call("/market/scans?itemId=3858&quantity=39")["selected"]["variants"][0]["estimate"]["purchasedUnits"] == 40
    assert call("/market/scans?itemId=3858&quantity=45")["selected"]["variants"][0]["estimate"]["missingUnits"] == 5
    assert len(call("/market/scans?itemId=3860")["selected"]["variants"]) == 2
    assert call("/market/scans?itemId=12359")["selected"]["variants"] == []
    assert call("/market/scans?itemId=12358")["selected"] is None
    assert {item["itemId"] for item in call("/market/items")["scans"]} == {3858, 3860, 12359}

    recipe = call("/crafting/estimate?outputItemId=12358")["recipes"][0]
    assert recipe["character"] == "Fixture Guild Reporter"
    prices_by_reagent = {row["itemId"]: row for row in recipe["reagents"]}
    assert prices_by_reagent[3858]["quantity"] == 39 and prices_by_reagent[3858]["estimate"]["copper"] == 7500
    assert prices_by_reagent[3860]["ambiguous"] and prices_by_reagent[3860]["estimate"] is None
    assert prices_by_reagent[12359]["estimate"] is None

    def scan_snapshot(generation, observed, market, partial=True):
        return {"version": 1, "generation": generation, "sections": {"auction": {"observedAt": observed, "data": {
            "version": 1, "market": market, "startedAtUnix": 1735820010, "partial": partial,
            "rowsReported": 135, "rowsRead": 130, "requestedItems": [3858], "tiers": [
                {"itemId": 3858, "stackCopper": 1250, "stackSize": 10, "listingCount": 2}
            ]}}}}

    alliance = first_scan["market"]
    alice_update = scan_snapshot(rediscovered["generation"], "2025-01-02T17:00:00Z", alliance)
    call(alice_route + "/snapshot", alice,
         scan_snapshot(rediscovered["generation"], "2025-01-02T17:00:00Z", alliance, partial=False), expected=400)
    assert call(alice_route + "/snapshot", alice, alice_update)["accepted"] == ["auction"]
    assert call(alice_route + "/snapshot", alice, alice_update)["accepted"] == []
    older = scan_snapshot(rediscovered["generation"], "2025-01-02T16:00:00Z", alliance)
    assert call(alice_route + "/snapshot", alice, older)["accepted"] == []
    history_rows = call(scans)
    assert len(history_rows["history"]) == 3 and history_rows["selected"]["partial"]
    assert history_rows["selected"]["variants"][0]["estimate"]["missingUnits"] == 20
    assert call(scans + "&observedAtUnix=1735819200")["selected"] == first_scan
    horde = "US PvP / Region 1 / Horde"
    call(bob_route, bob, scan_snapshot(bob_report["generation"], "2025-01-02T18:00:00Z", horde))
    assert call(scans + "&market=" + quote(alliance))["selected"]["market"] == alliance
    assert set(call(scans)["markets"]) == {alliance, horde}
    disabled = call(alice_route + "/sharing/auction", alice, {"enabled": False, "generation": rediscovered["generation"]})
    call(alice_route + "/snapshot", alice, alice_update, expected=409)
    assert call(scans + "&market=" + quote(alliance))["selected"] is None
    assert call(scans)["markets"] == [horde]

    assert call("/presence") == []
    observed = datetime.now(timezone.utc) - timedelta(seconds=5)
    activity = {"guild": "Other Guild", "realm": "US PvP", "online": ["Friend-Realm"], "changes": [
        {"name": "Friend-Realm", "at": int(observed.timestamp()), "online": True}]}
    presence_upload = {"version": 1, "generation": bob_report["generation"], "sections": {
        "presence": {"observedAt": observed.isoformat(), "data": activity}}}
    assert call(bob_route, bob, presence_upload)["accepted"] == []
    activity["guild"] = guild
    assert call(bob_route, bob, presence_upload)["accepted"] == ["presence"]
    result = call("/presence")[0]
    assert result["online"] == ["Friend-Realm"] and result["changes"] == activity["changes"]
    assert result["members"] is None
    presence_upload["sections"]["presence"]["observedAt"] = (observed + timedelta(seconds=1)).isoformat()
    activity["members"] = presence_fixture["members"]
    activity["members"][1]["online"] = True
    call(bob_route, bob, presence_upload, expected=400)
    activity["members"][1]["online"] = False
    assert call(bob_route, bob, presence_upload)["accepted"] == ["presence"]
    result = call("/presence")[0]
    assert result["members"] == activity["members"] and result["rosterObservedAt"] == result["observedAt"]
    sharing = "/characters/" + bob_report["id"] + "/sharing/presence"
    call(sharing, bob, {"enabled": False, "generation": bob_report["generation"]})
    assert call("/presence") == []
    call(bob_route, bob, presence_upload, expected=409)
    enabled = call(alice_route + "/sharing/auction", alice, {"enabled": True, "generation": disabled["generation"]})
    assert call(alice_route + "/snapshot", alice, {**alice_update, "generation": enabled["generation"]})["accepted"] == []
    assert call(scans)["markets"] == [horde]
    print("PASS guild preview, self-report enrollment, member ownership, source-specific AH timestamps, and revocation")
    print("PASS scoped progression, recipe output lookup, pooled auction history, stale upload rejection and revocation")
    print("PASS first-party scan export, variants, separate markets, partial and historical depth, stack estimates and unpriced reagents")
    print("PASS guild presence preview, private reads, matching in-game guild and revocation")
