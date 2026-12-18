-- Run from the addon root using Lua 5.1. The game API and clock are synthetic.
local wall, elapsed = 1735819200, 0
local eventHandler, timers, mocks = nil, {}, {}
local requests, statuses = 0, {}
local addon = {}
function addon.refreshPanel()
    statuses[#statuses + 1] = addon.auctionScanStatus
end
local export = { realm = "US PvP" }
local messages = {}

function GetServerTime() return wall + math.floor(elapsed) end
function GetCurrentRegion() return 1 end
function UnitFactionGroup() return "Alliance" end
function CreateFrame()
    return { RegisterEvent = function() end, SetScript = function(_, _, callback) eventHandler = callback end }
end

C_Timer = { After = function(delay, callback)
    timers[#timers + 1] = { at = elapsed + math.max(delay, 0.01), callback = callback }
end }

local function advance(seconds)
    local target = elapsed + seconds
    while #timers > 0 do
        table.sort(timers, function(a, b) return a.at < b.at end)
        if timers[1].at > target then break end
        local timer = table.remove(timers, 1)
        elapsed = timer.at
        timer.callback()
    end
    elapsed = target
end

local rowCount, updateForCache, extendOnRead
C_AuctionHouse = {
    ReplicateItems = function() requests = requests + 1 end,
    GetNumReplicateItems = function() return rowCount end,
    GetReplicateItemInfo = function(index)
        if updateForCache then
            updateForCache = false
            eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
        end
        if extendOnRead and index == 1 then
            extendOnRead = false
            rowCount = rowCount + 1
            eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
        end
        local row = mocks[index]
        if row then return nil, nil, row.size, nil, nil, nil, nil, nil, nil, row.price,
            nil, nil, nil, nil, nil, nil, row.id end
        if index > 3 and index < rowCount then
            return nil, nil, 1, nil, nil, nil, nil, nil, nil, 300,
                nil, nil, nil, nil, nil, nil, 42
        end
    end,
    GetReplicateItemLink = function(index) return mocks[index] and mocks[index].link end
}

assert(loadfile("AuctionScan.lua"))("ForeverPool", addon)
local function scan(input)
    addon.startAuctionScan(input, export, function(message) messages[#messages + 1] = message end)
end

scan("3858")
assert(requests == 0 and messages[#messages]:match("Open the auction house"))
assert(addon.auctionScanStatus.phase == "stopped")
eventHandler(nil, "AUCTION_HOUSE_SHOW")
scan("3858 bogus")
assert(requests == 0)
scan("3858, 3858")
assert(requests == 1 and not export.auction)
assert(addon.auctionScanStatus.phase == "waiting")
scan("3858")
assert(requests == 1 and addon.auctionScanStatus.phase == "waiting")
rowCount = 2003
mocks = {
    [0] = { id = 3858, price = 3500, size = 20, link = "|Hitem:3858:0:1|h[Ore]|h" },
    { id = 3858, price = 3500, size = 20, link = "|Hitem:3858:0:1|h[Ore]|h" },
    { id = 3858, price = 0, size = 10 },
    { id = 3858, price = 1100, size = 5 },
}
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(1)
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(1.5)
assert(not export.auction)
updateForCache = true
advance(1)
local first = assert(export.auction)
assert(first.data.rowsRead == rowCount and first.data.partial == false and #first.data.requestedItems == 1)
assert(#first.data.tiers == 2 and first.data.tiers[1].listingCount == 2)
assert(first.data.tiers[1].variant == "item:3858:0:1" and first.data.tiers[2].variant == nil)
assert(first.data.tiers[1].stackCopper == 3500 and first.data.tiers[2].stackSize == 5)
assert(statuses[#statuses - 2].message:match("0 of 2003"))
assert(statuses[#statuses - 1].message:match("2000 of 2003"))
assert(addon.auctionScanStatus.phase == "complete" and addon.auctionScanStatus.message:match("2 price tiers"))
scan("3858")
assert(requests == 1 and export.auction == first)
assert(addon.auctionScanStatus.phase == "stopped" and addon.auctionScanStatus.message:match("Next scan"))

advance(900)
scan("3858")
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(30)
assert(requests == 2 and export.auction == first)
assert(addon.auctionScanStatus.phase == "stopped" and addon.auctionScanStatus.message:match("auction house closed"))
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(900)
scan("3858")
advance(21)
assert(requests == 3 and export.auction == first)
assert(addon.auctionScanStatus.phase == "stopped" and addon.auctionScanStatus.message:match("No auction update"))

advance(900)
scan("3858")
rowCount = 4
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(2.1)
assert(export.auction ~= first and export.auction.data.partial == false)

advance(900)
local previous = export.auction
scan("3858")
rowCount = 2
mocks[0], mocks[2] = nil, nil
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(2.1)
assert(export.auction ~= previous and export.auction.data.rowsRead == 1 and export.auction.data.partial)
assert(addon.auctionScanStatus.message:match("Partial scan saved"))
assert(#export.auctionBacklog == 2 and export.auctionBacklog[1] == previous and export.auctionBacklog[2] == first)
advance(900)
previous = export.auction
scan("3858")
extendOnRead = true
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(2.1)
assert(previous == export.auction and messages[#messages]:match("row count changed"))
assert(addon.auctionScanStatus.phase == "stopped" and addon.auctionScanStatus.message:match("row count changed"))
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
addon.guildPresenceExport = function() return export end
local published = false
export.liveEnabled = true
addon.publishLive = function(value, categories) published = value == export and categories[1] == "auction" end
rowCount = 3
mocks = { [0] = { id = 42, price = 100, size = 1 }, { id = 3858, price = 250, size = 5 },
    { id = 12359, price = 300, size = 2 } }
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(1.1)
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(2.1)
assert(export.auction.data.version == 2 and #export.auction.data.requestedItems == 3)
assert(#export.auction.data.packedTiers == 3 and export.auction.data.packedTiers[2] == "3858/250/5/1/")
assert(not export.auction.data.partial and published)
local before = requests
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(2)
assert(requests == before)
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
export.autoAuction = false
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(2)
assert(requests == before)
print("PASS automatic full auction scan, opt-out, live publication, timing, cooldown and partial results")
