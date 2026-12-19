local _, addon = ...

local COOLDOWN = 15 * 60
local MAX_TIERS = 2000
local CHUNK = 2000
local TIMEOUT = 45
local SETTLE = 2
local MAX_FULL_ITEMS = 50000
local COMPRESS_BLOCK_BYTES = 256 * 1024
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

local function packFullScan(data)
    local packed = {}
    for _, tier in ipairs(data.tiers) do
        packed[#packed + 1] = ("%d/%.0f/%d/%d/%s"):format(tier.itemId, tier.stackCopper, tier.stackSize,
            tier.listingCount, tier.variant or "")
    end
    data.tierCount = #packed
    local codec = C_EncodingUtil
    if codec and codec.CompressString and codec.EncodeBase64 then
        local ok, blocks = pcall(function()
            local result, rows, bytes = {}, {}, 0
            local function flush()
                if #rows == 0 then return end
                local encoded = codec.EncodeBase64(codec.CompressString(table.concat(rows, "\n")))
                if type(encoded) ~= "string" or #encoded == 0 then error("Auction compression failed") end
                result[#result + 1] = encoded
                rows, bytes = {}, 0
            end
            for _, row in ipairs(packed) do
                if bytes + #row + 1 > COMPRESS_BLOCK_BYTES then flush() end
                rows[#rows + 1], bytes = row, bytes + #row + 1
            end
            flush()
            return result
        end)
        if ok then
            data.version, data.packedTiers, data.tiers = 3, blocks, {}
            return
        end
    end
    -- Older clients without native compression can still save their entire text scan.
    data.version, data.packedTiers, data.tiers = 2, packed, {}
    data.tierCount = nil
end

function addon.eachPackedAuctionTier(data, visit)
    for _, block in ipairs(data.packedTiers or {}) do
        if data.version == 3 then
            local text = C_EncodingUtil.DecompressString(C_EncodingUtil.DecodeBase64(block))
            for row in text:gmatch("[^\n]+") do visit(row) end
        else
            visit(block)
        end
    end
end

local function finish(scan, message, save)
    if pending ~= scan then return end
    pending = nil
    if save then
        local now = stamp()
        if #scan.data.requestedItems == 0 then
            showStatus("stopped", "No readable item IDs. Previous scan kept.")
            scan.report("No readable item IDs. Previous scan kept.")
            return
        end
        if scan.full then packFullScan(scan.data) end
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
        local count = scan.data.tierCount or #(scan.data.packedTiers or scan.data.tiers)
        showStatus("complete", ("%s: %d price tiers."):format(coverage, count))
        scan.report(("Scan timing: %ds total, %d/%d readable rows, %d items, %d tiers."):format(
            now - scan.data.startedAtUnix, scan.data.rowsRead, scan.data.rowsReported, #scan.data.requestedItems, count))
        if scan.export.liveEnabled and addon.publishLive then addon.publishLive(scan.export, { "auction" }) end
        if addon.recordAuctionHistory then
            local ok = pcall(addon.recordAuctionHistory, scan.export.auction)
            if not ok then scan.report("Auction scan saved, but local price history could not be updated.") end
        end
    else
        showStatus("stopped", message)
    end
    scan.report(message)
end

local function readRow(api, index)
    local _, _, size, _, _, _, _, _, _, buyout, _, _, _, _, _, _, itemId = api.GetReplicateItemInfo(index)
    return itemId, buyout, size
end

local function rowCount(api)
    local ok, count = pcall(api.GetNumReplicateItems)
    if ok and type(count) == "number" and not (issecretvalue and issecretvalue(count))
        and (count == 0 or (whole(count) and count <= 2000000)) then return count end
end

local function readChunk(scan)
    if pending ~= scan then return end
    local data, api = scan.data, scan.api
    if rowCount(api) ~= data.rowsReported then
        finish(scan, "Auction row count changed during reading. Previous scan kept.")
        return
    end
    local stop = math.min(scan.next + CHUNK, scan.base + data.rowsReported)
    for index = scan.next, stop - 1 do
        local ok, id, price, size = pcall(readRow, api, index)
        if ok and whole(id) then
            data.rowsRead = data.rowsRead + 1
            if scan.full and id <= 2147483647 and not scan.items[id] then
                if #data.requestedItems < MAX_FULL_ITEMS then
                    data.requestedItems[#data.requestedItems + 1], scan.items[id] = id, true
                else scan.loss = true end
            elseif scan.full and id > 2147483647 then scan.loss = true
            end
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
                elseif scan.full or #data.tiers < MAX_TIERS then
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
    if rowCount(api) ~= data.rowsReported then
        finish(scan, "Auction row count changed during reading. Previous scan kept.")
        return
    end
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
        finish(scan, ("Captured %d price tiers. Live sync sends the result when enabled; WoW also saves on reload or logout."):format(#data.tiers), true)
    end
end

local function startRead(scan)
    if pending ~= scan or scan.reading then return end
    local rows = rowCount(scan.api)
    if not whole(rows) then
        finish(scan, "The client returned no readable auction rows. Previous scan kept.")
        return
    end
    scan.reading, scan.data.rowsReported = true, rows
    local okFirst, first = pcall(readRow, scan.api, 0)
    local okLast, last = pcall(readRow, scan.api, rows)
    scan.base = not (okFirst and whole(first)) and okLast and whole(last) and 1 or 0
    scan.next = scan.base
    scan.progress = 0
    showStatus("reading", ("Reading auction rows: 0 of %d"):format(rows))
    C_Timer.After(0, function() readChunk(scan) end)
end

-- The Forever client can populate replicated rows even when the update event is
-- delayed or absent. A previously cached count alone is not evidence of freshness.
local function observeResponse(scan, event)
    if pending ~= scan or scan.reading then return end
    local count = rowCount(scan.api)
    local now = GetTime and GetTime() or stamp()
    if event or (count ~= nil and scan.lastCount ~= nil and count ~= scan.lastCount) then
        scan.lastChange = now
        scan.changed = true
    end
    if count ~= nil then scan.lastCount = count end
    if scan.changed and whole(count) and now - scan.lastChange >= SETTLE then
        startRead(scan)
    end
end

local function waitForResponse(scan)
    if pending ~= scan or scan.reading then return end
    observeResponse(scan, false)
    if pending == scan and not scan.reading then C_Timer.After(1, function() waitForResponse(scan) end) end
end

function addon.auctionMarket(export)
    local faction = UnitFactionGroup and UnitFactionGroup("player")
    local region = GetCurrentRegion and GetCurrentRegion()
    local realm = export.realm
    if type(realm) ~= "string" or realm == "" then
        realm = GetRealmName and GetRealmName()
        if type(realm) ~= "string" or realm == "" then
            local server = type(export.guid) == "string" and export.guid:match("^Player%-(%d+)%-")
            realm = server and ("Forever (" .. server .. ")") or "Unknown realm"
        end
    end
    return realm .. (whole(region) and " / Region " .. region or "") .. (faction and " / " .. faction or "")
end

local function startAuctionScan(input, export, report, externalRequest)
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

    input = input or "all"
    local full = input == "all"
    local items, requested = {}, {}
    for word in (full and "" or input):gmatch("[^,%s]+") do
        local id = word:match("^%d+$") and tonumber(word)
        if not whole(id) or id > 2147483647 then blocked("Enter item IDs separated by spaces or commas."); return end
        if not items[id] then requested[#requested + 1], items[id] = id, true end
    end
    if not full and (#requested < 1 or #requested > 12) then blocked("Select between one and 12 item IDs per scan."); return end
    if not externalRequest and api.IsThrottledMessageSystemReady and not api.IsThrottledMessageSystemReady() then
        blocked("The auction house is busy. Try again when it is ready."); return
    end
    local now = stamp()
    ForeverPoolAuctionSettings = ForeverPoolAuctionSettings or {}
    local last = ForeverPoolAuctionSettings.lastRequest
    if not externalRequest and type(last) == "number" and last <= now and now - last < COOLDOWN then
        blocked(("Next scan in about %d min."):format(math.ceil((COOLDOWN - now + last) / 60))); return
    end
    local scan = { api = api, export = export, report = report, items = items, tiers = {}, full = full,
        lastCount = rowCount(api), data = { version = full and 2 or 1, market = addon.auctionMarket(export),
            requestedItems = requested, startedAtUnix = now, rowsRead = 0, tiers = {} } }
    pending = scan
    auctionOpen.requested = true
    ForeverPoolAuctionSettings.lastRequest = now
    showStatus("waiting", "Waiting for auction results. Keep the auction house open.")
    if not externalRequest then
        local ok, accepted = pcall(api.ReplicateItems)
        if not ok or accepted == false then finish(scan, "The client declined the scan. Previous scan kept."); return end
    end
    report(full and "Scanning all auction items. Keep the auction house open." or "Scanning selected auction items. Keep the auction house open.")
    C_Timer.After(1, function() waitForResponse(scan) end)
    C_Timer.After(TIMEOUT, function()
        if pending == scan and not scan.reading then
            observeResponse(scan, false)
            if pending == scan and not scan.reading then
                if scan.changed and whole(rowCount(api)) then scan.loss = true; startRead(scan)
                else finish(scan, "No auction update arrived after 45s. Previous scan kept.") end
            end
        end
    end)
end

function addon.startAuctionScan(input, export, report)
    startAuctionScan(input, export, report, false)
end

local function automaticExport()
    local export = addon.guildPresenceExport and addon.guildPresenceExport()
    if export and export.autoCapture ~= false and export.autoAuction ~= false then return export end
end

local function automaticReport(message) print("Forever Pool: " .. message) end

local function scheduleAutomaticScan(opened, attempts)
    if auctionOpen ~= opened or pending or opened.requested then return end
    local export = automaticExport()
    if not export then return end
    local api = C_AuctionHouse
    if api and api.IsThrottledMessageSystemReady and not api.IsThrottledMessageSystemReady() and attempts < 10 then
        showStatus("waiting", "Waiting for the auction house to become ready.")
        C_Timer.After(2, function() scheduleAutomaticScan(opened, attempts + 1) end)
        return
    end
    startAuctionScan("all", export, automaticReport, false)
end

local frame = CreateFrame("Frame")
for _, event in ipairs({ "AUCTION_HOUSE_SHOW", "AUCTION_HOUSE_CLOSED", "REPLICATE_ITEM_LIST_UPDATE" }) do
    pcall(frame.RegisterEvent, frame, event)
end
frame:SetScript("OnEvent", function(_, event)
    if event == "AUCTION_HOUSE_SHOW" then
        local opened = {}
        auctionOpen = opened
        if C_Timer and C_Timer.After then C_Timer.After(3, function()
            scheduleAutomaticScan(opened, 0)
        end) end
        return
    end
    if event == "AUCTION_HOUSE_CLOSED" then
        auctionOpen = false
        if pending then finish(pending, "Scan stopped when the auction house closed. Previous scan kept.") end
        if not pending and addon.auctionScanStatus and addon.auctionScanStatus.phase == "waiting" then
            showStatus("stopped", "Auction house closed. Previous scan kept.")
        end
        return
    end
    local scan = pending
    if not scan then return end
    if scan.reading then
        -- Reading an uncached row may itself trigger this event. A stable row count allows the read to continue.
        if rowCount(scan.api) ~= scan.data.rowsReported then
            finish(scan, "Auction row count changed during reading. Previous scan kept.")
        end
        return
    end
    observeResponse(scan, true)
    C_Timer.After(SETTLE, function() observeResponse(scan, false) end)
end)

-- Reuse a request initiated by another addon while the auction house is open.
-- A secure post-hook observes requests without replacing the native API.
if hooksecurefunc and C_AuctionHouse and C_AuctionHouse.ReplicateItems then
    pcall(hooksecurefunc, C_AuctionHouse, "ReplicateItems", function()
        if not auctionOpen or pending then return end
        local export = automaticExport()
        if export then startAuctionScan("all", export, automaticReport, true) end
    end)
end
