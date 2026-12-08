local _, addon = ...

local function isNumber(value)
    return type(value) == "number" and not (issecretvalue and issecretvalue(value))
end

local function mastercraftRows(rows, targets)
    local watched = {}
    for _, item in ipairs(targets) do watched[item] = true end
    local db = MastercraftDB
    if type(db) ~= "table" or not db.pricesUnitFixed or type(db.prices) ~= "table" then return end
    for key, book in pairs(db.prices) do
        if type(key) == "string" and #key <= 150 and key:match("^%w.+%-%w+$")
            and type(book) == "table" and type(book.items) == "table" then
            for item, price in pairs(book.items) do
                local id = tonumber(item)
                if id and id > 0 and type(price) == "table" and isNumber(price.p)
                    and isNumber(price.t) and price.p > 0 and price.t > 0 then
                    rows[#rows + 1] = {
                        itemId = id, market = key, source = "Mastercraft",
                        kind = price.gone and "last-seen-listing" or "lowest-listing",
                        copper = math.floor(price.p), priceObservedAtUnix = math.floor(price.t)
                    }
                end
            end
        end
    end
    table.sort(rows, function(a, b)
        if not not watched[a.itemId] ~= not not watched[b.itemId] then return watched[a.itemId] == true end
        if a.kind ~= b.kind then return a.kind == "lowest-listing" end
        if a.priceObservedAtUnix ~= b.priceObservedAtUnix then return a.priceObservedAtUnix > b.priceObservedAtUnix end
        if a.market ~= b.market then return a.market < b.market end
        return a.itemId < b.itemId
    end)
    for i = #rows, 1200 + 1, -1 do rows[i] = nil end
    for i = 1, math.min(#rows, 50) do targets[#targets + 1] = rows[i].itemId end
end

local function tsmRows(rows, targets, export)
    local api = TSM_API and TSM_API.GetCustomPriceValue
    if type(api) ~= "function" then return end
    local realm = export.realm
    if not realm or realm == "" then
        local id = export.guid:match("^Player%-(%d+)%-")
        if not id then return end
        local region = GetCurrentRegion and GetCurrentRegion() or 0
        if not isNumber(region) then region = 0 end
        realm = "region " .. region .. ", server " .. id
    end
    local market = "TSM realm: " .. realm
    local seen, count = {}, 0
    for _, itemId in ipairs(targets) do
        if not seen[itemId] and count < 100 then
            seen[itemId], count = true, count + 1
            for _, source in ipairs({ {"DBMinBuyout", "lowest-listing"}, {"DBMarket", "market-average"} }) do
                local ok, price = pcall(api, source[1], "i:" .. itemId)
                if ok and isNumber(price) and price >= 1 then
                    rows[#rows + 1] = {
                        itemId = itemId, market = market, source = "TSM", kind = source[2], copper = math.floor(price)
                    }
                end
            end
        end
    end
end

function addon.marketRows(export)
    local targets = { 12359, 3858, 3860 } -- Thorium Bar, Mithril Ore, Mithril Bar
    local bags = export.bags and export.bags.data or {}
    for _, item in ipairs(bags) do targets[#targets + 1] = item.itemId end
    for _, profession in pairs(export.recipesByProfession or {}) do
        for _, recipe in ipairs(profession.data) do
            for _, reagent in ipairs(recipe.reagents or {}) do targets[#targets + 1] = reagent.itemId end
        end
    end
    local rows = {}
    local mastercraftOk = pcall(mastercraftRows, rows, targets)
    if not mastercraftOk then
        rows = {}
    end
    pcall(tsmRows, rows, targets, export)
    if #rows > 0 then return rows end
end
