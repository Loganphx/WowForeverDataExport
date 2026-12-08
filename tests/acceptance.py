import argparse
import json
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import Request, urlopen

parser = argparse.ArgumentParser()
parser.add_argument("--url", default="http://127.0.0.1:5087")
parser.add_argument("--seed-only", action="store_true")
args = parser.parse_args()
fixtures = Path(__file__).resolve().parents[1] / "fixtures"
a, b, other = [m["token"] for m in json.loads((fixtures / "roster.json").read_text())["members"]]
guild = "/api/guilds/" + quote("Stood In Fire")
first, second = [guild + "/characters/" + quote("us-pvp:sample-" + suffix) for suffix in ("a", "b")]
material = guild + "/materials?itemId=12359"


def call(path, token=a, payload=None, expected=200):
    data = None if payload is None else json.dumps(payload).encode()
    request = Request(args.url + path, data=data, method="GET" if data is None else "PUT",
                      headers={"Authorization": "Bearer " + token, "Content-Type": "application/json"})
    try:
        result = urlopen(request, timeout=5)
    except HTTPError as error:
        result = error
    with result:
        content = result.read()
        assert result.status == expected, (path, result.status, content)
        return json.loads(content) if result.status == 200 else None


def share(path, token, category, enabled=True):
    current = call(path + "/sharing", token)
    return call(path + "/sharing/" + category, token,
                {"enabled": enabled, "generation": current["generation"]})["generation"]


def row(rows, suffix, category):
    return next(r for r in rows if r["characterId"].endswith(suffix) and r["category"] == category)


pending = call(material)
assert row(pending, "a", "bank")["status"] == "notShared"
for path, token, suffix, categories, expected in (
    (first, a, "a", ("bags", "bank"), ["bags", "bank"]),
    (second, b, "b", ("bags", "bank", "recipes"), ["bank", "recipes"]),
):
    payload = json.loads((fixtures / ("sample-" + suffix + ".json")).read_text())
    call(path + "/snapshot", token, payload, 409)
    for category in categories:
        assert share(path, token, category) > 0
    assert set(call(path + "/snapshot", token, payload)["accepted"]) == set(expected)

rows = call(material)
assert row(rows, "a", "bags")["result"] == 12
assert row(rows, "b", "bank")["result"] == 8
assert row(rows, "a", "bank")["result"] == 0
assert row(rows, "b", "bags")["status"] == "unknown"
crafters = call(guild + "/crafters?query=Warder")
assert row(crafters, "b", "recipes")["result"][0]["name"] == "Warder gear (synthetic)"
assert row(crafters, "a", "recipes")["status"] == "notShared"
print("PASS material and crafter search, opt-in, zero, unknown and not shared")
if args.seed_only:
    raise SystemExit

previous_bank = row(rows, "b", "bank")
fresh = {"version": 1, "generation": 3, "sections": {
    "bags": {"observedAt": "2025-01-03T10:00:00Z", "data": []}}}
assert call(second + "/snapshot", b, fresh)["accepted"] == ["bags"]
assert call(second + "/snapshot", b, fresh)["accepted"] == []
fresh["sections"]["bags"]["observedAt"] = "2025-01-02T10:00:00Z"
assert call(second + "/snapshot", b, fresh)["accepted"] == []
assert row(call(material), "b", "bank") == previous_bank
print("PASS independent section times, duplicate and out-of-order uploads")

call(material, other, expected=403)
call(material, "invalid", expected=401)
call(second + "/snapshot", a, fresh, 403)
call(second + "/snapshot", other, fresh, 403)
call(second + "/sharing/bank", a, {"enabled": False, "generation": 3}, 403)
print("PASS authentication, cross-guild reads and writes, character ownership")

late = json.loads((fixtures / "sample-b.json").read_text())
assert share(second, b, "bank", False) == 4
bank = row(call(material), "b", "bank")
assert bank["status"] == "notShared" and bank["result"] is None and bank["observedAt"] is None
call(second + "/snapshot", b, late, 409)
late["generation"] = 4
call(second + "/snapshot", b, late, 409)
assert share(second, b, "bank") == 5
late["generation"] = 3
call(second + "/snapshot", b, late, 409)
assert row(call(material), "b", "bank")["status"] == "unknown"
print("PASS immediate revocation, late retry and explicit re-enable")


inventory = guild + "/inventory/" + quote("us-pvp:sample-a")
old = {entry["category"]: entry for entry in call(inventory)["sections"]}
assert old["bags"]["data"] == [{"itemId": 12359, "quantity": 12}]
assert old["bank"]["status"] == "known" and old["bank"]["data"] == []
assert old["gold"]["status"] == "notShared" and old["gold"]["data"] is None
assert any(character["id"] == "us-pvp:sample-b" for character in call(guild + "/inventory/characters"))
call(inventory, other, expected=403)
assert share(first, a, "gold") == 3
updated = {"version": 1, "generation": 3, "sections": {
    "gold": {"observedAt": "2025-01-03T10:00:00Z", "data": 558410},
    "bags": {"observedAt": "2025-01-03T10:00:00Z", "data": [
        {"itemId": 12359, "quantity": 12, "bag": 0, "slot": 2, "capacity": 16, "name": "Thorium Bar"}
    ]}
}}
assert set(call(first + "/snapshot", a, updated)["accepted"]) == {"bags", "gold"}
current = {entry["category"]: entry for entry in call(inventory, b)["sections"]}
assert current["gold"]["data"] == 558410
assert current["bags"]["data"] == updated["sections"]["bags"]["data"]
named = call(guild + "/materials?query=tHoRiUm")
assert call(guild + "/materials?itemId=tHoRiUm") == named
call(guild + "/materials?itemId=Mithril")
call(guild + "/materials?itemId=0", expected=400)
assert row(named, "a", "bags")["result"] == [{"itemId": 12359, "name": "Thorium Bar", "quantity": 12}]
assert row(named, "b", "bank")["status"] == "unknown"
assert row(named, "b", "bank")["result"] is None
restored = {"version": 1, "generation": 5, "sections": {"bank": late["sections"]["bank"]}}
assert call(second + "/snapshot", b, restored)["accepted"] == ["bank"]
assert row(call(guild + "/materials?query=thorium"), "b", "bank")["result"] == [
    {"itemId": 12359, "name": "Thorium Bar", "quantity": 8}]
call(guild + "/materials?query=Thorium", other, expected=403)
assert row(call(guild + "/materials?query=unmatched"), "a", "bags")["result"] == []

assert current["bank"] == old["bank"]
updated["sections"]["bags"]["data"] *= 2
call(first + "/snapshot", a, updated, 400)
assert share(first, a, "gold", False) == 4
revoked = next(entry for entry in call(inventory)["sections"] if entry["category"] == "gold")
assert revoked["status"] == "notShared" and revoked["data"] is None
print("PASS inventory slot data, legacy stacks, gold, guild isolation and revocation")

