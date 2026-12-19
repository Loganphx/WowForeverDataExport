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
function GetTime() return elapsed end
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

local rowCount, updateForCache, extendOnRead, largeRows
C_AuctionHouse = {
    ReplicateItems = function() requests = requests + 1 end,
    GetNumReplicateItems = function() return rowCount end,
    GetReplicateItemInfo = function(index)
        if largeRows and index < rowCount then
            return nil, nil, 1, nil, nil, nil, nil, nil, nil, 100000 + index,
                nil, nil, nil, nil, nil, nil, 42
        end
        if updateForCache then
            updateForCache = false
            eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
        end
        if extendOnRead and index == 1 then
            local signal = extendOnRead ~= "silent"
            extendOnRead = false
            rowCount = rowCount + 1
            if signal then eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE") end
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

function hooksecurefunc(target, name, callback)
    local original = target[name]
    target[name] = function(...)
        original(...)
        callback(...)
    end
end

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
advance(46)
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
advance(3.1)
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(2.1)
assert(export.auction.data.version == 2 and #export.auction.data.requestedItems == 3)
assert(#export.auction.data.packedTiers == 3 and export.auction.data.packedTiers[2] == "3858/250/5/1/")
assert(not export.auction.data.partial and published)
local before = requests
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(4)
assert(requests == before)
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
export.autoAuction = false
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(4)
assert(requests == before)

-- A populated response without the event is fresh only when the count changed.
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
export.autoAuction = true
rowCount = 0
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(3.1)
previous = export.auction
rowCount = 3
advance(4)
assert(export.auction ~= previous and export.auction.data.rowsRead == 3 and not export.auction.data.partial)
assert(requests == before + 1)

-- A pre-existing nonempty buffer without a new response is never timestamped as a new scan.
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
eventHandler(nil, "AUCTION_HOUSE_SHOW")
previous = export.auction
advance(50)
assert(export.auction == previous and addon.auctionScanStatus.message:match("No auction update"))
assert(requests == before + 2)

-- Observe a full scan another addon has started instead of issuing a duplicate request.
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
eventHandler(nil, "AUCTION_HOUSE_SHOW")
C_AuctionHouse.ReplicateItems()
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(5)
assert(requests == before + 3 and export.auction ~= previous and export.auction.data.rowsRead == 3)

-- The automatic request waits for the native throttle without sending extra requests.
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
local ready = false
C_AuctionHouse.IsThrottledMessageSystemReady = function() return ready end
eventHandler(nil, "AUCTION_HOUSE_SHOW")
advance(4)
assert(requests == before + 3 and addon.auctionScanStatus.message:match("become ready"))
ready = true
advance(2)
assert(requests == before + 4 and addon.auctionScanStatus.phase == "waiting")
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(3)
assert(addon.auctionScanStatus.phase == "complete")

eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
export.autoAuction = false
eventHandler(nil, "AUCTION_HOUSE_SHOW")
previous = export.auction
scan("3858")
extendOnRead = "silent"
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(3)
assert(export.auction == previous and addon.auctionScanStatus.message:match("row count changed"))

-- A full scan keeps every distinct tier beyond the former 60k/1MB caps.
eventHandler(nil, "AUCTION_HOUSE_CLOSED")
advance(900)
largeRows, rowCount = true, 100000
C_EncodingUtil = { CompressString = function(value) return value end, EncodeBase64 = function(value) return value end,
    DecompressString = function(value) return value end, DecodeBase64 = function(value) return value end }
eventHandler(nil, "AUCTION_HOUSE_SHOW")
scan("all")
eventHandler(nil, "REPLICATE_ITEM_LIST_UPDATE")
advance(4)
local large = export.auction.data
assert(large.version == 3 and large.tierCount == rowCount and large.rowsRead == rowCount and not large.partial)
local actual = 0
addon.eachPackedAuctionTier(large, function() actual = actual + 1 end)
assert(actual == rowCount and #large.packedTiers > 1)
print("PASS automatic full auction scan, eventless responses, stale buffers, shared requests, opt-out, live publication, timing, cooldown and partial results")
