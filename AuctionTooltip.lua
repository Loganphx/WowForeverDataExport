local _, addon = ...

local MAX_SCANS = 12
local MAX_ITEMS = 100000

local function history()
    ForeverPoolAuctionSettings = ForeverPoolAuctionSettings or {}
    ForeverPoolAuctionSettings.priceHistory = ForeverPoolAuctionSettings.priceHistory or {}
    return ForeverPoolAuctionSettings.priceHistory
end

function addon.recordAuctionHistory(observation)
    if not observation or not observation.data or not observation.observedAtUnix then return end
    local data = observation.data
    if type(data.market) ~= "string" then return end
    local scans = history()
    for _, scan in ipairs(scans) do
        if scan.at == observation.observedAtUnix and scan.market == data.market then return end
    end

    local summary, count = {}, 0
    local function add(id, stackCopper, stackSize, listings)
        if not (id and stackCopper and stackSize and listings and stackCopper > 0 and stackSize > 0 and listings > 0) then return end
        local unit = math.ceil(stackCopper / stackSize)
        local row = summary[id]
        if not row then
            row = { low = unit, high = unit, units = 0, listings = 0 }
            summary[id] = row
            count = count + 1
        end
        row.low, row.high = math.min(row.low, unit), math.max(row.high, unit)
        row.units = row.units + stackSize * listings
        row.listings = row.listings + listings
    end
    local function addPacked(tier)
        local id, price, size, listings = tier:match("^(%d+)/(%d+)/(%d+)/(%d+)/")
        add(tonumber(id), tonumber(price), tonumber(size), tonumber(listings))
    end
    if addon.eachPackedAuctionTier then
        addon.eachPackedAuctionTier(data, addPacked)
    else
        for _, tier in ipairs(data.packedTiers or {}) do addPacked(tier) end
    end
    for _, tier in ipairs(data.tiers or {}) do
        add(tier.itemId, tier.stackCopper, tier.stackSize, tier.listingCount)
    end
    if count == 0 then return end

    local prices = {}
    for id, row in pairs(summary) do
        prices[id] = ("%.0f/%.0f/%.0f/%.0f"):format(row.low, row.high, row.units, row.listings)
    end
    scans[#scans + 1] = { at = observation.observedAtUnix, market = data.market,
        partial = data.partial == true, count = count, prices = prices }
    table.sort(scans, function(a, b) return a.at > b.at end)
    local total = 0
    for index, scan in ipairs(scans) do
        total = total + scan.count
        if index > MAX_SCANS or total > MAX_ITEMS then
            for remove = #scans, index, -1 do scans[remove] = nil end
            break
        end
    end
end

local function restoreHistory()
    local export = ForeverPoolExport
    if not export then return end
    for _, observation in ipairs(export.auctionBacklog or {}) do addon.recordAuctionHistory(observation) end
    addon.recordAuctionHistory(export.auction)
end

function addon.auctionItemPrice(itemId, market)
    local latest, lows, partialCount = nil, {}, 0
    for _, scan in ipairs(history()) do
        local packed = scan.market == market and scan.prices[itemId]
        if packed then
            local low, high, units, listings = packed:match("^(%d+)/(%d+)/(%d+)/(%d+)$")
            if low then
                lows[#lows + 1] = tonumber(low)
                if scan.partial then partialCount = partialCount + 1 end
                if not latest then
                    latest = { low = tonumber(low), high = tonumber(high), units = tonumber(units),
                        listings = tonumber(listings), at = scan.at, partial = scan.partial }
                end
            end
        end
    end
    if not latest then return end
    table.sort(lows)
    local middle = math.floor((#lows + 1) / 2)
    latest.median = #lows % 2 == 1 and lows[middle] or math.ceil((lows[middle] + lows[middle + 1]) / 2)
    latest.samples, latest.partialSamples = #lows, partialCount
    return latest
end

local function money(copper)
    if GetCoinTextureString then return GetCoinTextureString(copper) end
    return ("%dg %ds %dc"):format(math.floor(copper / 10000), math.floor(copper / 100) % 100, copper % 100)
end

local function age(at)
    local seconds = math.max(0, (GetServerTime and GetServerTime() or time()) - at)
    if seconds < 60 then return "<1m ago" end
    if seconds < 3600 then return math.floor(seconds / 60) .. "m ago" end
    if seconds < 86400 then return math.floor(seconds / 3600) .. "h ago" end
    return math.floor(seconds / 86400) .. "d ago"
end

local shown = setmetatable({}, { __mode = "k" })
local function onItem(tooltip, data)
    local _, link, itemId = tooltip:GetItem()
    if issecretvalue and (issecretvalue(link) or issecretvalue(itemId)) then return end
    itemId = type(itemId) == "number" and itemId or type(link) == "string" and tonumber(link:match("item:(%d+)"))
        or data and data.id
    if type(itemId) ~= "number" or (issecretvalue and issecretvalue(itemId)) then return end
    local previous = shown[tooltip]
    if previous and previous.id == itemId and tooltip:NumLines() >= previous.lines then return end
    local quote = addon.auctionItemPrice(itemId, addon.auctionMarket(ForeverPoolExport or {}))
    tooltip:AddLine("Forever Pool", 0.35, 0.78, 1)
    if quote then
        tooltip:AddDoubleLine("Auction low / unit", money(quote.low), 0.75, 0.82, 0.9, 1, 1, 1)
        tooltip:AddDoubleLine("Observed range / unit", money(quote.low) .. " - " .. money(quote.high), 0.75, 0.82, 0.9, 1, 1, 1)
        tooltip:AddDoubleLine("Units / listings", ("%.0f / %.0f"):format(quote.units, quote.listings))
        tooltip:AddDoubleLine("Last observed", age(quote.at) .. (quote.partial and " (partial)" or ""))
        if quote.samples > 1 then
            local label = ("Typical low (%d scans)"):format(quote.samples)
            if quote.partialSamples > 0 then label = label .. "*" end
            tooltip:AddDoubleLine(label, money(quote.median))
            if quote.partialSamples > 0 then tooltip:AddLine("* Includes partial observations", 0.7, 0.7, 0.7) end
        end
        tooltip:AddLine("Listing prices, all item variants", 0.7, 0.7, 0.7)
    else
        tooltip:AddLine("No observed auction price", 0.7, 0.7, 0.7)
    end
    shown[tooltip] = { id = itemId, lines = tooltip:NumLines() }
end

local function supported(tooltip)
    return tooltip == GameTooltip or tooltip == ItemRefTooltip
        or tooltip == ShoppingTooltip1 or tooltip == ShoppingTooltip2
end

local function render(tooltip, data)
    if supported(tooltip) then pcall(onItem, tooltip, data) end
end

local modern = TooltipDataProcessor and Enum and Enum.TooltipDataType and Enum.TooltipDataType.Item
if modern then TooltipDataProcessor.AddTooltipPostCall(modern, render) end
for _, name in ipairs({ "GameTooltip", "ItemRefTooltip", "ShoppingTooltip1", "ShoppingTooltip2" }) do
    local tooltip = _G[name]
    if tooltip and tooltip.HookScript then
        pcall(tooltip.HookScript, tooltip, "OnTooltipCleared", function() shown[tooltip] = nil end)
        if not modern then pcall(tooltip.HookScript, tooltip, "OnTooltipSetItem", render) end
    end
end

if C_Timer and C_Timer.After then C_Timer.After(1, restoreHistory) end
