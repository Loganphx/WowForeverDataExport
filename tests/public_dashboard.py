"""Exercise anonymous dashboard reads and per-token upload ownership."""
import argparse
import base64
import json
import os
from pathlib import Path
import subprocess
import tempfile
import zlib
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
assert call("/api/dashboard")["auctionScanVersion"] == 3
assert isinstance(call(guild + "/presence"), list)
assert isinstance(call(guild + "/market/prices?itemId=3858"), list)
auction_items = call(guild + "/market/items")
assert set(auction_items) == {"quotes", "scans"}
assert all(isinstance(items, list) for items in auction_items.values())
call("/api/guilds/other/market/items", status=401)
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
    review_path = Path(folder) / "review.json"
    review_command = command.copy()
    review_command[2] = "guild-review"
    review = subprocess.run(review_command + ["bags", "gold", "recipes"], capture_output=True, text=True, timeout=20,
                            env=dict(os.environ, FOREVER_POOL_PREVIEW_PATH=str(review_path)))
    assert review.returncode == 0 and "Older Fixture" in review.stdout and "Latest Fixture" in review.stdout
    assert "recipes: no saved observation" in review.stdout and "Trace sync: preview file serialization" in review.stdout
    assert len(review.stdout.splitlines()) < 30 and '"itemId"' not in review.stdout
    detailed = json.loads(review_path.read_text(encoding="utf-8"))
    assert len(detailed) == 2 and all(set(character["sections"]) == {"bags", "gold"} for character in detailed)
    assert detailed[0]["sections"]["bags"]["data"][0]["itemId"] == 12359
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

loot_options = call(guild + "/loot/options")
assert "Pool Fixture Gnoll" in loot_options["mobs"]
assert "Pool Fixture Fang" in loot_options["items"]
assert call(guild + "/loot?type=mob&name=Pool%20Fixture%20Gnoll")["mobs"][0]["inspected"] == 6
assert call(guild + "/loot?type=item&name=pool%20fixture%20fang")["mobs"][0]["drops"][0]["itemId"] == 883314
assert call(guild + "/loot?type=mob&name=Pool%20Fixture%20Fang")["mobs"] == []
assert call(guild + "/loot?type=item&name=Pool%20Fixture")["mobs"] == []
call(guild + "/loot?type=other&name=Pool%20Fixture%20Fang", status=400)
call("/api/guilds/other/loot/options", status=401)
call(guild + "/characters/" + two["id"] + "/sharing/loot", token=second["token"], method="PUT",
     payload={"enabled": False, "generation": two["generation"]})
loot_options = call(guild + "/loot/options")
assert "Pool Fixture Gnoll" not in loot_options["mobs"]
assert "Pool Fixture Fang" not in loot_options["items"]
print("PASS loot dropdown names, exact type filters, guild scope and revocation")

opportunity_reporter = call(guild + "/reporting/characters", token=first["token"], method="PUT", payload={
    "guid": "Player-market-opportunities-fixture", "realm": "US PvP", "name": "Market Fixture",
    "categories": ["auction", "recipes"]})
opportunity_character = guild + "/characters/" + quote(opportunity_reporter["id"], safe="")
opportunity_gen = opportunity_reporter["generation"]
market = "US PvP - Alliance"
other_market = "US PvP - Horde"


def opportunity_snapshot(observed, sections):
    call(opportunity_character + "/snapshot", token=first["token"], method="PUT", payload={
        "version": 1, "generation": opportunity_gen,
        "sections": {category: {"observedAt": observed.isoformat(), "data": data} for category, data in sections.items()}})


def send_scan(observed, market_name, requested, tiers, partial=False):
    rows = [{"itemId": item, "stackCopper": copper, "stackSize": size, "listingCount": count}
            for item, copper, size, count in tiers]
    read = max(1, sum(row["listingCount"] for row in rows))
    opportunity_snapshot(observed, {"auction": {"version": 1, "market": market_name,
        "startedAtUnix": int(observed.timestamp()) - 5, "rowsReported": read + int(partial), "rowsRead": read,
        "partial": partial, "requestedItems": requested, "tiers": rows}})


opportunity_snapshot(now, {"recipes": [
    {"name": "Priced craft", "outputItemId": 2002, "reagents": [{"itemId": 2001, "quantity": 2}]},
    {"name": "Partial reagent", "outputItemId": 2002, "reagents": [{"itemId": 2003, "quantity": 1}]},
    {"name": "Stale reagent", "outputItemId": 2002, "reagents": [{"itemId": 2004, "quantity": 1}]},
    {"name": "Unobserved reagent", "outputItemId": 2002, "reagents": [{"itemId": 2005, "quantity": 1}]},
    {"name": "Insufficient reagent", "outputItemId": 2002, "reagents": [{"itemId": 2001, "quantity": 25}]}]})
send_scan(now - timedelta(hours=26), market, [2004], [(2004, 100, 1, 1)])
for index, low in ((5, 120), (4, 80), (3, 100)):
    send_scan(now - timedelta(hours=index), market, [2001, 2002, 2003],
              [(2001, low, 1, 1), (2002, low, 1, 1), (2003, low, 1, 1)])
send_scan(now - timedelta(hours=2), other_market, [2001], [(2001, 1, 1, 1)])
send_scan(now - timedelta(minutes=45), market, [2003], [(2003, 1, 1, 1)], partial=True)
send_scan(now - timedelta(minutes=5), market, [2001, 2002, 2005],
          [(2001, 240, 4, 1), (2001, 90, 1, 5), (2002, 400, 1, 1)])
opportunities = "/market/opportunities?market=" + quote(market) + "&characterId=" + quote(opportunity_reporter["id"], safe="")
view = call(guild + opportunities)
assert {market, other_market} <= set(view["markets"])
alerts = {alert["itemId"]: alert for alert in view["alerts"]}
assert set(alerts) == {2001, 2002}
assert (alerts[2001]["baselineCopper"], alerts[2001]["changePercent"], alerts[2001]["units"], alerts[2001]["samples"]) == (100, -40, 4, 3)
assert (alerts[2002]["changePercent"], alerts[2002]["units"]) == (300, 1)
crafts = {craft["name"]: craft for craft in view["crafts"]}
priced = crafts["Priced craft"]
assert priced["output"]["lowUnitCopper"] == 400 and priced["materialCost"] == 240
assert priced["reagents"][0]["estimate"]["purchasedUnits"] == 4
for name, status in (("Partial", "partial"), ("Stale", "stale"), ("Unobserved", "unobserved"), ("Insufficient", "insufficient")):
    craft = crafts[name + " reagent"]
    assert craft["materialCost"] is None and craft["reagents"][0]["status"] == status
assert crafts["Insufficient reagent"]["reagents"][0]["estimate"]["missingUnits"] == 16
assert call(guild + opportunities.replace(quote(market), quote(other_market)))["alerts"] == []


def mcp(method, params, *, origin=None, status=200):
    headers = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream",
               "MCP-Protocol-Version": "2025-11-25"}
    if origin:
        headers["Origin"] = origin
    message = {"jsonrpc": "2.0", "id": 1, "method": method, "params": params}
    request = Request(root + "/mcp", json.dumps(message).encode(), headers, method="POST")
    try:
        response = urlopen(request, timeout=6)
    except HTTPError as error:
        response = error
    with response:
        assert response.status == status
        if status != 200:
            return None
        body = response.read().decode()
        if response.headers.get("Content-Type", "").startswith("text/event-stream"):
            body = next(line[6:] for line in body.splitlines() if line.startswith("data: "))
        return json.loads(body)


def mcp_tool(name, arguments):
    return mcp("tools/call", {"name": name, "arguments": arguments})


mcp("tools/list", {}, origin="https://other.example", status=403)
tool_list = mcp("tools/list", {}, origin="https://chatgpt.com")["result"]["tools"]
assert {tool["name"] for tool in tool_list} == {"get_auction_price", "get_auction_history", "get_auction_listings",
    "get_market_alerts", "get_crafting_opportunities", "find_crafter", "find_loot",
    "get_guild_members_online", "get_total_guild_members", "get_guild_roster", "get_guild_activity",
    "list_characters", "get_character_progression", "get_character_appearance", "get_gear_candidates",
    "list_auction_items", "find_crafters_by_output", "get_crafting_estimate", "list_loot_names"}
assert all(tool["annotations"]["readOnlyHint"] is True for tool in tool_list)
alerts_mcp = mcp_tool("get_market_alerts", {"market": market})["result"]["structuredContent"]
assert alerts_mcp["guild"] == "Stood In Fire" and alerts_mcp["data"]["alerts"] == view["alerts"]
crafts_mcp = mcp_tool("get_crafting_opportunities", {"market": market,
    "characterId": opportunity_reporter["id"], "outputItemId": 2002})["result"]["structuredContent"]["data"]["crafts"]
assert next(craft for craft in crafts_mcp if craft["name"] == "Priced craft")["materialCost"] == 240
assert mcp_tool("get_inventory", {"characterId": opportunity_reporter["id"]}).get("error")
assert mcp_tool("find_material", {"itemId": 2001}).get("error")


def tool_data(name, arguments=None):
    result = mcp_tool(name, arguments or {})["result"]
    assert not result.get("isError") and result["structuredContent"]["guild"] == "Stood In Fire"
    return result["structuredContent"]["data"]


assert any(row["id"] == opportunity_reporter["id"] for row in tool_data("list_characters"))
progression = tool_data("get_character_progression", {"characterId": opportunity_reporter["id"]})
assert {row["category"] for row in progression["sections"]} == {"xp", "professions", "quests", "recipes"}
assert "reportedBy" not in progression
recipes = tool_data("get_character_progression", {"characterId": opportunity_reporter["id"], "category": "recipes"})["sections"]
assert len(recipes) == 1 and recipes[0]["status"] == "known" and len(recipes[0]["data"]) == 5
assert mcp_tool("get_character_progression", {"characterId": created["id"], "category": "travel"})["result"]["isError"]
assert mcp_tool("get_character_appearance", {"characterId": "missing"})["result"]["isError"]
assert 2002 in tool_data("get_gear_candidates")["recipeOutputs"]
assert tool_data("list_auction_items", {"type": "scans", "query": "2001"})["items"][0]["itemId"] == 2001
assert tool_data("list_auction_items", {"type": "scans", "query": "2001", "offset": 1})["items"] == []
historical = tool_data("get_auction_listings", {"itemId": 2001, "market": market,
    "observedAtUnix": int((now - timedelta(hours=5)).timestamp())})
assert historical["selected"]["variants"][0]["tiers"][0]["stackCopper"] == 120
assert any(row["result"] for row in tool_data("find_crafters_by_output", {"outputItemId": 2002}))
estimates = tool_data("get_crafting_estimate", {"outputItemId": 2002, "market": market})
assert next(row for row in estimates["recipes"] if row["name"] == "Priced craft")["reagents"][0]["estimate"]["copper"] == 240
assert tool_data("list_loot_names", {"type": "item", "query": "Pool Fixture Fang"})["items"] == []
print("PASS public Streamable HTTP MCP, fixed guild, scoped reads, and browser Origin guard")

presence_realm = "US PvP Presence Fixture"
presence_filter = {"realm": presence_realm.lower()}


def presence_tool(name):
    result = mcp_tool(name, presence_filter)["result"]["structuredContent"]
    assert result["guild"] == "Stood In Fire"
    return result["data"]


online_tool = "get_guild_members_online"
total_tool = "get_total_guild_members"
assert presence_tool(online_tool)["onlineCount"] is None
assert presence_tool(total_tool)["totalMembers"] is None
presence_report = call(guild + "/reporting/characters", token=first["token"], method="PUT", payload={
    "guid": "Player-mcp-presence-fixture", "realm": presence_realm, "name": "Presence Fixture",
    "categories": ["presence"]})
presence_character = guild + "/characters/" + quote(presence_report["id"], safe="")
presence_generation = presence_report["generation"]
roster_report = call(guild + "/reporting/characters", token=second["token"], method="PUT", payload={
    "guid": "Player-mcp-roster-fixture", "realm": presence_realm, "name": "Roster Fixture",
    "categories": ["presence"]})
roster_character = guild + "/characters/" + quote(roster_report["id"], safe="")


def send_presence(observed, online, members=None, changes=None):
    report = {"guild": "Stood In Fire", "realm": presence_realm, "online": online, "changes": changes or []}
    if members is not None:
        report["members"] = members
    path, token, generation = (presence_character, first["token"], presence_generation) if members is None else (
        roster_character, second["token"], roster_report["generation"])
    result = call(path + "/snapshot", token=token, method="PUT", payload={
        "version": 1, "generation": generation,
        "sections": {"presence": {"observedAt": observed.isoformat(), "data": report}}})
    assert result["accepted"] == ["presence"]


send_presence(now - timedelta(minutes=6), ["Fixture One"])
online = presence_tool(online_tool)
assert online["onlineCount"] == 1 and online["onlineMembers"] == ["Fixture One"]
assert online["observedAt"] and online["syncedAt"] and online["stale"] is True
assert presence_tool(total_tool)["totalMembers"] is None
send_presence(now - timedelta(minutes=5), ["Fixture One"], [
    {"name": "Fixture One", "level": 60, "class": "Mage", "online": True},
    {"name": "Fixture Two", "level": 55, "class": "Warrior", "online": False}])
logoff = {"name": "Fixture One", "at": int(now.timestamp()), "online": False}
send_presence(now, [], changes=[logoff])
online = presence_tool(online_tool)
total = presence_tool(total_tool)
assert online["onlineCount"] == 0 and online["onlineMembers"] == [] and online["stale"] is False
assert total["totalMembers"] == 2 and total["rosterObservedAt"] < online["observedAt"]
assert len(presence_tool("get_guild_roster")["members"]) == 2
assert presence_tool("get_guild_activity")["changes"] == [logoff]
call(presence_character + "/sharing/presence", token=first["token"], method="PUT",
     payload={"enabled": False, "generation": presence_generation})
assert presence_tool(online_tool)["onlineCount"] == 1
call(roster_character + "/sharing/presence", token=second["token"], method="PUT",
     payload={"enabled": False, "generation": roster_report["generation"]})
assert presence_tool(online_tool)["onlineCount"] is None
assert presence_tool(total_tool)["totalMembers"] is None
assert presence_tool("get_guild_roster")["members"] is None
assert presence_tool("get_guild_activity")["changes"] is None
print("PASS guild presence tools preserve unknown and zero, observation freshness, full roster totals and revocation")

call("/api/guilds/other/market/opportunities", status=401)
revoked = call(opportunity_character + "/sharing/auction", token=first["token"], method="PUT",
               payload={"enabled": False, "generation": opportunity_gen})
assert call(guild + opportunities)["alerts"] == []
assert all(craft["materialCost"] is None for craft in call(guild + opportunities)["crafts"])
call(opportunity_character + "/sharing/recipes", token=first["token"], method="PUT",
     payload={"enabled": False, "generation": revoked["generation"]})
assert call(guild + opportunities)["crafts"] == []
print("PASS opportunity alerts, market isolation, whole-stack inputs, price coverage and revocation")

full_reporter = call(guild + "/reporting/characters", token=second["token"], method="PUT", payload={
    "guid": "Player-full-scan-fixture", "realm": "US PvP", "name": "Full Scan Fixture", "categories": ["auction"]})
full_path = guild + "/characters/" + quote(full_reporter["id"], safe="")
full_market = "US PvP - Full Scan Fixture"
items = list(range(21001, 21016))
full_scan = {"version": 2, "market": full_market, "startedAtUnix": int(now.timestamp()) - 5,
             "rowsReported": 15, "rowsRead": 15, "partial": False, "requestedItems": items,
             "tiers": [], "packedTiers": [f"{item}/100/1/1/" for item in items]}
with tempfile.TemporaryDirectory() as folder:
    export = Path(folder) / "WTF/Account/Fixture/91/Full-Scan/SavedVariables/ForeverPool.lua"
    export.parent.mkdir(parents=True)
    def lua_value(value):
        if isinstance(value, dict):
            return "{" + ",".join(f"[{json.dumps(key)}]={lua_value(data)}" for key, data in value.items()) + "}"
        if isinstance(value, list):
            return "{" + ",".join(lua_value(data) for data in value) + "}"
        return json.dumps(value)
    export.write_text("ForeverPoolExport = " + lua_value({"version": 1, "guid": "Player-full-scan-fixture",
        "name": "Full Scan", "realm": "US PvP", "auction": {"observedAtUnix": int(now.timestamp()), "data": full_scan}}),
        encoding="utf-8")
    preview = subprocess.check_output([dotnet_executable(), str(args.bundle / "Companion.dll"), "guild-preview",
        folder, "Stood In Fire", root, "auction"], text=True, timeout=20)
    assert json.loads(preview)["sections"]["auction"]["data"]["packedTiers"] == full_scan["packedTiers"]
full_snapshot = {"version": 1, "generation": full_reporter["generation"], "sections": {
    "auction": {"observedAt": now.isoformat(), "data": full_scan}}}
call(full_path + "/snapshot", token=second["token"], method="PUT", payload=full_snapshot)
full_listings = call(guild + f"/market/scans?itemId={items[-1]}&market=" + quote(full_market))
assert full_listings["selected"]["variants"][0]["estimate"]["copper"] == 100
assert set(items) <= {row["itemId"] for row in call(guild + "/market/items")["scans"]}
full_scan["packedTiers"][0] = "broken"
call(full_path + "/snapshot", token=second["token"], method="PUT", payload=full_snapshot, status=400)
print("PASS compact full-market scan supports more than twelve items, validates data and retains exact tiers")

# A compressed observation larger than the previous text cap retains every tier.
large_items = list(range(22001, 22701))
large_rows = [f"{item}/{100 + price}/1/1/item:{item}:0" for item in large_items for price in range(100)]
assert len(large_rows) > 60000 and sum(len(row) + 1 for row in large_rows) > 1000000
blocks = []
for start in range(0, len(large_rows), 6000):
    compressor = zlib.compressobj(wbits=-15)
    compressed = compressor.compress("\n".join(large_rows[start:start + 6000]).encode()) + compressor.flush()
    blocks.append(base64.b64encode(compressed).decode())
large_scan = {**full_scan, "version": 3, "rowsReported": len(large_rows), "rowsRead": len(large_rows),
              "tierCount": len(large_rows), "requestedItems": large_items, "packedTiers": blocks}
large_snapshot = {**full_snapshot, "sections": {"auction": {"observedAt": (now + timedelta(seconds=1)).isoformat(),
                                                             "data": large_scan}}}
call(full_path + "/snapshot", token=second["token"], method="PUT", payload=large_snapshot)
large_listings = call(guild + f"/market/scans?itemId={large_items[-1]}&market=" + quote(full_market))
assert large_listings["selected"]["partial"] is False
assert len(large_listings["selected"]["variants"][0]["tiers"]) == 100
large_scan["tierCount"] -= 1
call(full_path + "/snapshot", token=second["token"], method="PUT", payload=large_snapshot, status=400)
print("PASS compressed full scan retains 70,000 exact tiers and rejects incomplete data")
