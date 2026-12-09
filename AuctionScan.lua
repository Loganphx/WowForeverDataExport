local _, addon = ...

local COOLDOWN = 15 * 60
local MAX_TIERS = 2000
local CHUNK = 2000
local TIMEOUT = 20
local pending, auctionOpen

local function whole(value)
    return type(value) == "number" and not (issecretvalue and issecretvalue(value))
        and value >= 1 and value <= 9007199254740991 and value == math.floor(value)
end

local function stamp()
    return GetServerTime and GetServerTime() or time()
end

local function showStatus(phase, message)
    addon.auctionScanStatus = { phase = phase, message = message }
    addon.refreshPanel()
end

local function finish(scan, message, save)
    if pending ~= scan then return end
    pending = nil
    if save then
        local now = stamp()
        scan.data.partial = scan.data.rowsRead < scan.data.rowsReported or scan.loss == true
        local previous = scan.export.auction
        if previous then
            local backlog = scan.export.auctionBacklog or {}
            table.insert(backlog, 1, previous)
            backlog[3] = nil
            scan.export.auctionBacklog = backlog
        end
        scan.export.auction = { observedAtUnix = now, data = scan.data }
        local coverage = scan.data.partial and "Partial scan saved" or "Scan saved"
        showStatus("complete", ("%s: %d price tiers."):format(coverage, #scan.data.tiers))
    else
        showStatus("stopped", message)
    end
    scan.report(message)
end

local function readRow(api, index)
    local _, _, size, _, _, _, _, _, _, buyout, _, _, _, _, _, _, itemId = api.GetReplicateItemInfo(index)
    return itemId, buyout, size
end

local function readChunk(scan)
    if pending ~= scan then return end
    local data, api = scan.data, scan.api
    local stop = math.min(scan.next + CHUNK, scan.base + data.rowsReported)
    for index = scan.next, stop - 1 do
        local ok, id, price, size = pcall(readRow, api, index)
        if ok and whole(id) then
            data.rowsRead = data.rowsRead + 1
            if scan.items[id] and whole(price) and whole(size) and size <= 100000 then
                local variant
                if api.GetReplicateItemLink then
                    local linkOk, link = pcall(api.GetReplicateItemLink, index)
                    if linkOk and type(link) == "string" and not (issecretvalue and issecretvalue(link)) then
                        local key, linkId = link:match("|H(item:(%d+)[:%-0-9]*)|h")
                        if key and tonumber(linkId) == id and #key <= 128 then variant = key end
                    end
                end
                local key = ("%d/%.0f/%d/%s"):format(id, price, size, variant or "")
                local tier = scan.tiers[key]
                if tier then tier.listingCount = tier.listingCount + 1
                elseif #data.tiers < MAX_TIERS then
                    tier = { itemId = id, variant = variant, stackCopper = price, stackSize = size, listingCount = 1 }
                    scan.tiers[key] = tier
                    data.tiers[#data.tiers + 1] = tier
                else scan.loss = true end
            elseif scan.items[id] and (type(price) ~= "number" or (issecretvalue and issecretvalue(price)) or price ~= 0) then
                scan.loss = true
            end
        end
    end
    if pending ~= scan then return end
    scan.next = stop
    if stop < scan.base + data.rowsReported then
        local processed = stop - scan.base
        local percent = math.floor(processed * 100 / data.rowsReported)
        if percent >= scan.progress + 5 then
            scan.progress = percent
            showStatus("reading", ("Reading auction rows: %d of %d (%d%%)"):format(processed, data.rowsReported, percent))
        end
        C_Timer.After(0, function() readChunk(scan) end)
    else
        finish(scan, ("Captured %d price tiers. WoW saves the scan on reload or logout."):format(#data.tiers), true)
    end
end

local function startRead(scan)
    if pending ~= scan or scan.reading then return end
    local ok, rows = pcall(scan.api.GetNumReplicateItems)
    if not ok or not whole(rows) or rows > 2000000 then
        finish(scan, "The client returned no readable auction rows. Previous scan kept.")
        return
    end
    local okFirst, first = pcall(readRow, scan.api, 0)
    local okLast, last = pcall(readRow, scan.api, rows)
    scan.base = not (okFirst and whole(first)) and okLast and whole(last) and 1 or 0
    scan.next, scan.reading, scan.data.rowsReported = scan.base, true, rows
    scan.progress = 0
    showStatus("reading", ("Reading auction rows: 0 of %d"):format(rows))
    C_Timer.After(0, function() readChunk(scan) end)
end

function addon.startAuctionScan(input, export, report)
    if pending then report("An auction scan is already running."); return end
    local function blocked(message)
        showStatus("stopped", message)
        report(message)
    end
    local api = C_AuctionHouse
    if not (api and api.ReplicateItems and api.GetNumReplicateItems and api.GetReplicateItemInfo and C_Timer) then
        blocked("This client does not expose the replicated auction listing API."); return
    end
    if not auctionOpen then blocked("Open the auction house before scanning."); return end

    input = input or "3858 3860 12359"
    local items, requested = {}, {}
    for word in input:gmatch("[^,%s]+") do
        local id = word:match("^%d+$") and tonumber(word)
        if not whole(id) or id > 2147483647 then blocked("Enter item IDs separated by spaces or commas."); return end
        if not items[id] then requested[#requested + 1], items[id] = id, true end
    end
    if #requested < 1 or #requested > 12 then blocked("Select between one and 12 item IDs per scan."); return end
    if api.IsThrottledMessageSystemReady and not api.IsThrottledMessageSystemReady() then
        blocked("The auction house is busy. Try again when it is ready."); return
    end
    local now = stamp()
    ForeverPoolAuctionSettings = ForeverPoolAuctionSettings or {}
    local last = ForeverPoolAuctionSettings.lastRequest
    if type(last) == "number" and last <= now and now - last < COOLDOWN then
        blocked(("Next scan in about %d min."):format(math.ceil((COOLDOWN - now + last) / 60))); return
    end
    local faction = UnitFactionGroup and UnitFactionGroup("player")
    local region = GetCurrentRegion and GetCurrentRegion()
    local market = (export.realm or "Unknown realm") .. (whole(region) and " / Region " .. region or "")
        .. (faction and " / " .. faction or "")
    local scan = { api = api, export = export, report = report, items = items, tiers = {},
        data = { version = 1, market = market, requestedItems = requested, startedAtUnix = now, rowsRead = 0, tiers = {} } }
    pending = scan
    ForeverPoolAuctionSettings.lastRequest = now
    showStatus("waiting", "Waiting for auction results. Keep the auction house open.")
    local ok, accepted = pcall(api.ReplicateItems)
    if not ok or accepted == false then finish(scan, "The client declined the scan. Previous scan kept."); return end
    report("Scanning selected auction items. Keep the auction house open.")
    C_Timer.After(TIMEOUT, function()
        if pending == scan and not scan.reading then
            if scan.changed then scan.loss = true; startRead(scan)
            else finish(scan, "No auction update arrived. Previous scan kept.") end
        end
    end)
end

local frame = CreateFrame("Frame")
for _, event in ipairs({ "AUCTION_HOUSE_SHOW", "AUCTION_HOUSE_CLOSED", "REPLICATE_ITEM_LIST_UPDATE" }) do
    pcall(frame.RegisterEvent, frame, event)
end
frame:SetScript("OnEvent", function(_, event)
    if event == "AUCTION_HOUSE_SHOW" then auctionOpen = true; return end
    if event == "AUCTION_HOUSE_CLOSED" then
        auctionOpen = false
        if pending then finish(pending, "Scan stopped when the auction house closed. Previous scan kept.") end
        return
    end
    local scan = pending
    if not scan then return end
    if scan.reading then
        -- Reading an uncached row may itself trigger this event. A stable row count allows the read to continue.
        local ok, count = pcall(scan.api.GetNumReplicateItems)
        if not ok or not whole(count) or count ~= scan.data.rowsReported then
            finish(scan, "Auction row count changed during reading. Previous scan kept.")
        end
        return
    end
    local change = {}
    scan.changed = change
    C_Timer.After(2, function()
        if pending == scan and scan.changed == change then startRead(scan) end
    end)
end)
