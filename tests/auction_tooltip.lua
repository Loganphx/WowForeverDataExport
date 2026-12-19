local addon = {}
local market = "Forever (91) / Region 1 / Alliance"
local now = 1735820000
function GetServerTime() return now end
function addon.auctionMarket() return market end

local function tooltip()
    local tip = { lines = {}, scripts = {}, item = 3858 }
    function tip:GetItem() return "Ore", "|Hitem:" .. self.item .. "|h[Ore]|h" end
    function tip:NumLines() return #self.lines end
    function tip:AddLine(label) self.lines[#self.lines + 1] = label end
    function tip:AddDoubleLine(label, value) self:AddLine(label .. " = " .. value) end
    function tip:HookScript(event, handler) self.scripts[event] = handler end
    function tip:clear(item)
        self.lines, self.item = {}, item or self.item
        self.scripts.OnTooltipCleared(self)
    end
    return tip
end
GameTooltip, ItemRefTooltip = tooltip(), tooltip()
local render, restore
Enum = { TooltipDataType = { Item = 0 } }
TooltipDataProcessor = { AddTooltipPostCall = function(_, callback) render = callback end }
C_Timer = { After = function(_, callback) restore = callback end }

local function observation(at, scanMarket, partial, packed)
    return { observedAtUnix = at, data = { market = scanMarket, partial = partial, packedTiers = packed } }
end
local old = observation(now - 7200, market, false, { "3858/200/2/5/", "3858/600/3/2/" })
local recent = observation(now - 120, market, true, { "3858/750/5/2/", "3858/400/2/3/", "42/100/1/1/" })
ForeverPoolExport = { auction = recent, auctionBacklog = { old } }
assert(loadfile("AuctionTooltip.lua"))("ForeverPool", addon)
restore()
addon.recordAuctionHistory(recent) -- repeated scan must not count twice
addon.recordAuctionHistory(observation(now, "Other market", false, { "3858/1/1/1/" }))
local quote = assert(addon.auctionItemPrice(3858, market))
assert(quote.low == 150 and quote.high == 200 and quote.units == 16 and quote.listings == 5)
assert(quote.median == 125 and quote.samples == 2 and quote.partialSamples == 1 and quote.partial)
assert(quote.at == now - 120)
assert(not addon.auctionItemPrice(9999, market))

render(GameTooltip, { id = 3858 })
local lines = table.concat(GameTooltip.lines, "\n")
assert(lines:match("Forever Pool") and lines:match("Auction low / unit = 0g 1s 50c"))
assert(lines:match("Typical low %(2 scans%)%* = 0g 1s 25c"))
assert(lines:match("Units / listings = 16 / 5") and lines:match("2m ago %(partial%)"))
local lineCount = GameTooltip:NumLines()
render(GameTooltip, { id = 3858 })
assert(GameTooltip:NumLines() == lineCount)
GameTooltip:clear(9999)
render(GameTooltip, { id = 9999 })
assert(GameTooltip.lines[2] == "No observed auction price")

-- The fallback tooltip hook works with the legacy interface and saved history,
-- even after both third-party addons have been removed.
TooltipDataProcessor, Enum = nil, nil
ForeverPoolExport = nil
GameTooltip = tooltip()
assert(loadfile("AuctionTooltip.lua"))("ForeverPool", addon)
GameTooltip.scripts.OnTooltipSetItem(GameTooltip)
assert(table.concat(GameTooltip.lines, "\n"):match("0g 1s 50c"))

-- Never replace a previously observed item with zero just because another scan
-- did not include it, and limit the retained local summary history.
for index = 1, 15 do
    addon.recordAuctionHistory(observation(now + index, market, false, { "42/100/1/1/" }))
    if index == 1 then assert(addon.auctionItemPrice(3858, market).at == now - 120) end
end
assert(#ForeverPoolAuctionSettings.priceHistory == 12)
assert(not addon.auctionItemPrice(3858, market))
assert(addon.auctionItemPrice(42, market).samples == 12)
print("PASS first-party auction tooltip, historical median, scope, deduplication, retained history and both tooltip APIs")
