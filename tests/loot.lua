local feed, minSeconds = {}, 0
local slots, combat
local player, pet = "Player-91-1", "Pet-0-0-0-0-1-1"
local one = "Creature-0-1-2-3-100-0000000001"
local two = "Creature-0-1-2-3-100-0000000002"
local three = "Creature-0-1-2-3-100-0000000003"
local four = "Creature-0-1-2-3-200-0000000004"
local other = "Creature-0-1-2-3-300-0000000005"
Enum = { LootSlotType = { Item = 1, Money = 2 } }

function GetTime() return minSeconds end
function UnitGUID(unit) return unit == "player" and player or pet end
function CombatLogGetCurrentEventInfo() return unpack(combat, 1, 9) end
function GetNumLootItems() return #slots end
function GetLootSlotLink(slot) return slots[slot].link end
function GetLootSlotType(slot) return slots[slot].type or Enum.LootSlotType.Item end
function GetLootSourceInfo(slot) return unpack(slots[slot].sources) end
function CreateFrame()
    return {
        RegisterEvent = function(self, event) feed[event] = self end,
        SetScript = function(self, _, handler) self.onEvent = handler end,
    }
end

assert(loadfile("Loot.lua"))("ForeverPool", {})

local function kill(source, guid, name)
    combat = { 0, "PARTY_KILL", false, source, "", 0, 0, guid, name }
    feed.COMBAT_LOG_EVENT_UNFILTERED:onEvent("COMBAT_LOG_EVENT_UNFILTERED")
end

local function loot(rows, fromItem)
    slots = rows
    feed.LOOT_OPENED:onEvent("LOOT_OPENED", true, fromItem)
end

kill(player, one, "Fixture Rat")
kill(player, one, "Fixture Rat")
kill(pet, two, "Fixture Rat")
kill(player, three, "Fixture Rat")
kill(player, four, "Fixture Rat")
kill("Player-91-other", other, "Other player kill")
local rat = ForeverPoolLoot[100]
assert(rat.kills == 3 and rat.inspected == 0)
assert(ForeverPoolLoot[200].kills == 1 and ForeverPoolLoot[300] == nil)

local dropLink = "|cffffffff|Hitem:42::::::::|h[Rat Tooth]|h|r"
local window = {
    { link = dropLink, sources = { one, 2, two, 1, other, 7 } },
    { link = dropLink, sources = { one, 3 } },
    { type = Enum.LootSlotType.Money, sources = { four, 12 } },
    { sources = { three, 1 } },
    { link = dropLink, sources = { "GameObject-0-1-2-3-100-1", 20 } },
}
loot(window, true)
assert(rat.inspected == 0)
loot(window)
loot(window)
assert(rat.inspected == 2 and rat.kills == 3)
local item = rat.items[42]
assert(item.quantity == 6 and item.corpses == 2 and item.name == "Rat Tooth")
assert(ForeverPoolLoot[200].inspected == 1 and not next(ForeverPoolLoot[200].items))

minSeconds = 1801
loot({ { link = dropLink, sources = { three, 10 } } })
assert(rat.inspected == 2 and item.quantity == 6)
print("PASS personal and pet kills, uninspected corpses, loot source quantities, and repeat window deduplication")
