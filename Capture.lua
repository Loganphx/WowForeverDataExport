local _, addon = ...
local frame = CreateFrame("Frame")
local bankOpen, tradeOpen, craftOpen = false, false, false
local function report(message)
    DEFAULT_CHAT_FRAME:AddMessage("Forever Pool: " .. message)
end

local function captureItems(first, last, baseBank)
    local container = C_Container or _G
    if not container.GetContainerNumSlots or not container.GetContainerItemInfo then return end
    local rows = {}
    local function collect(bag)
        local slots = container.GetContainerNumSlots(bag)
        if type(slots) ~= "number" or (bag == baseBank and slots == 0) then return false end
        for slot = 1, slots do
            local info, count = container.GetContainerItemInfo(bag, slot)
            if info then
                local id, icon
                if type(info) == "table" then
                    id, count, icon = info.itemID, info.stackCount, info.iconFileID
                else
                    icon = info
                    local link = container.GetContainerItemLink(bag, slot)
                    id = link and tonumber(link:match("item:(%d+)"))
                end
                if not id or not count or count < 1 then return false end
                local name = GetItemInfo and GetItemInfo(id)
                rows[#rows + 1] = {
                    bag = bag, slot = slot, capacity = slots, itemId = id, quantity = count, name = name,
                    iconId = type(icon) == "number" and icon > 0 and icon or nil
                }
            end
        end
        return true
    end
    if baseBank and not collect(baseBank) then return end
    for bag = first, last do
        if not collect(bag) then return end
    end
    return rows
end

local function linkId(link, kind)
    return type(link) == "string" and tonumber(link:match(kind .. ":(%d+)")) or nil
end

local function captureRecipes(prefix)
    local count = prefix == "TradeSkill" and GetNumTradeSkills or prefix == "Craft" and GetNumCrafts
    local info = _G["Get" .. prefix .. "Info"]
    local reagentCount = _G["Get" .. prefix .. "NumReagents"]
    local reagentInfo = _G["Get" .. prefix .. "ReagentInfo"]
    local reagentLink = _G["Get" .. prefix .. "ReagentItemLink"]
    local outputLink = _G["Get" .. prefix .. "ItemLink"]
    local recipeLink = _G["Get" .. prefix .. "RecipeLink"]
    local profession = prefix == "TradeSkill" and GetTradeSkillLine and GetTradeSkillLine()
        or prefix == "Craft" and GetCraftDisplaySkillLine and GetCraftDisplaySkillLine()
    if not count or not info or type(profession) ~= "string" or profession == "" or count() < 1 then return end
    local rows = {}
    for index = 1, count() do
        local name, second, third = info(index)
        local kind = second
        if prefix == "Craft" then kind = third end
        if not name or not kind then return end
        if kind ~= "header" and kind ~= "subheader" and kind ~= "unavailable" then
            local row = { name = name }
            row.recipeId = recipeLink and linkId(recipeLink(index), "enchant")
            row.outputItemId = outputLink and linkId(outputLink(index), "item")
            local total = reagentCount and reagentCount(index)
            if total and reagentInfo and reagentLink then
                row.reagents = {}
                for reagent = 1, total do
                    local _, _, quantity = reagentInfo(index, reagent)
                    local id = linkId(reagentLink(index, reagent), "item")
                    if not id or not quantity or quantity < 1 then
                        row.reagents = nil
                        break
                    end
                    row.reagents[#row.reagents + 1] = { itemId = id, quantity = quantity }
                end
            end
            rows[#rows + 1] = row
        end
    end
    if #rows == 0 then return end
    return profession, rows
end

local function currentExport()
    local guid = UnitGUID("player")
    if not guid then return end
    local export = ForeverPoolExport
    if not export or export.version ~= 1 or export.guid ~= guid then
        export = { version = 1, guid = guid, recipesByProfession = {} }
        ForeverPoolExport = export
    end
    return export
end

function addon.guildPresenceExport()
    local export = currentExport()
    if export then export.name, export.realm = UnitName("player"), GetRealmName() end
    return export
end

local function capture(automatic, only)
    local export = currentExport()
    if not export then report("Character GUID unavailable."); return end
    export.name, export.realm = UnitName("player"), GetRealmName()
    local now = GetServerTime and GetServerTime() or time()
    local captured = {}
    local function save(category, data)
        if data == nil then return end
        export[category] = { observedAtUnix = now, data = data }
        captured[#captured + 1] = category
    end
    if NUM_BAG_SLOTS then
        if not only or only.bags then save("bags", captureItems(0, NUM_BAG_SLOTS)) end
        if (not only or only.bank) and bankOpen and BANK_CONTAINER and NUM_BANKBAGSLOTS then
            save("bank", captureItems(NUM_BAG_SLOTS + 1, NUM_BAG_SLOTS + NUM_BANKBAGSLOTS, BANK_CONTAINER))
        end
    end
    if not only or only.gold then save("gold", GetMoney()) end
    if not only or only.travel then
        local travelOK, travel = pcall(addon.captureTravel, export, now)
        if travelOK then save("travel", travel) end
    end
    for _, reader in ipairs(addon.reportReaders) do
        if not only or only[reader[1]] then
            local ok, data = pcall(reader[2])
            if ok then save(reader[1], data) end
        end
    end
    local profession, recipes
    local recipeWindow = tradeOpen and "TradeSkill" or craftOpen and "Craft"
    if recipeWindow and (not only or only.recipes) then
        local ok, observedProfession, observedRecipes = pcall(captureRecipes, recipeWindow)
        if ok then profession, recipes = observedProfession, observedRecipes end
    end
    if profession then
        export.recipesByProfession[profession] = { observedAtUnix = now, data = recipes }
        local allRecipes = {}
        for _, observation in pairs(export.recipesByProfession) do
            for _, recipe in ipairs(observation.data) do
                allRecipes[#allRecipes + 1] = { name = recipe.name, recipeId = recipe.recipeId,
                    outputItemId = recipe.outputItemId, reagents = recipe.reagents,
                    observedAtUnix = observation.observedAtUnix }
            end
        end
        save("recipes", allRecipes)
    end
    if not only or only.market then
        local marketOk, market = pcall(addon.marketRows, export)
        if marketOk then save("market", market) end
    end
    if not only and export.liveEnabled then
        -- Resend last observations so a missed screen frame can recover without changing timestamps.
        addon.publishLive(export, { "presence", "travel", "auction" })
    else
        addon.publishLive(export, captured)
    end
    addon.refreshPanel()
    if not automatic then
        report("Captured " .. table.concat(captured, ", ") .. ". WoW writes the file on reload or logout.")
    end
end

local unsupportedEvents = {}
SLASH_FOREVERPOOL1 = "/fpool"
SlashCmdList.FOREVERPOOL = function(command)
    command = command:match("^%s*(.-)%s*$"):lower()
    if command == "" or command == "ui" then
        addon.togglePanel()
        return
    end
    if command == "scan" or command:match("^scan%s") then
        local export = currentExport()
        if not export then report("Character GUID unavailable."); return end
        export.name, export.realm = UnitName("player"), GetRealmName()
        addon.startAuctionScan(command:match("^scan%s+(.+)$"), export, report)
        return
    end
    if command == "autoscan on" or command == "autoscan off" then
        local export = currentExport()
        if not export then report("Character GUID unavailable."); return end
        export.autoAuction = command == "autoscan on"
        addon.refreshPanel()
        report(export.autoAuction and "Automatic auction scans enabled." or "Automatic auction scans disabled.")
        return
    end
    if command == "live on" or command == "live off" then
        local enabled = command == "live on"
        if enabled then addon.setScreenProbe(false) end
        addon.setLiveExport(enabled)
        if enabled and not ForeverPoolExport then capture(true) end
        if ForeverPoolExport then ForeverPoolExport.liveEnabled = enabled end
        if enabled then capture(true) else addon.refreshPanel() end
        report(enabled and "Live export enabled for this character." or "Live export disabled.")
        return
    end
    if command == "screen on" or command == "screen off" then
        addon.setScreenProbe(command == "screen on")
        return
    end
    if command == "testsave" then
        local saveAddOns = (C_AddOns and C_AddOns.SaveAddOns) or SaveAddOns
        if not saveAddOns then
            report("This client has no SaveAddOns function.")
            return
        end
        local ok, message = pcall(capture, true)
        if not ok or not ForeverPoolExport then
            report("Could not prepare the test snapshot: " .. tostring(message))
            return
        end
        local marker = (GetServerTime and GetServerTime() or time()) .. "-" .. math.random(100000, 999999)
        ForeverPoolExport.saveTestMarker = marker
        ok, message = pcall(saveAddOns)
        if ok then
            report("SaveAddOns returned. Check the SavedVariables file for " .. marker .. " before reloading or logging out.")
        else
            report("SaveAddOns failed: " .. tostring(message))
        end
        return
    end
    if command == "travel off" or command == "travel on" then
        if not ForeverPoolExport then capture(true) end
        if ForeverPoolExport then ForeverPoolExport.travelDisabled = command == "travel off" end
        if command == "travel off" then addon.dropLiveTravel() end
        report(command == "travel off" and "Travel capture disabled." or "Travel capture enabled.")
        return
    end
    if command == "auto off" then
        local export = currentExport()
        if not export then report("Character GUID unavailable."); return end
        export.autoCapture = false
        addon.resetGuildPresence()
        addon.setLiveExport(false)
        addon.refreshPanel()
        report("Automatic local capture disabled.")
        return
    end
    if command == "auto on" then
        local ok, message = pcall(capture, true)
        if ok and ForeverPoolExport then
            ForeverPoolExport.autoCapture = true
            addon.refreshPanel()
            if ForeverPoolExport.liveEnabled then addon.setLiveExport(true) end
            report("Automatic local capture enabled. WoW writes the file on reload or logout.")
        else
            report("Capture stopped: " .. tostring(message))
        end
        return
    end
    if command ~= "capture" then
        report("Use /fpool to open the panel, /fpool capture to refresh, or /fpool scan [item IDs] at the auction house.")
        for event, unsupported in pairs(unsupportedEvents) do
            if unsupported then report("Client event unavailable: " .. event) end
        end
        return
    end
    local ok, message = pcall(capture)
    if not ok then report("Capture stopped: " .. tostring(message)) end
end

local function autoCapture(only)
    if ForeverPoolExport and ForeverPoolExport.autoCapture == false then return end
    local ok, message = pcall(capture, true, only)
    if not ok then
        if ForeverPoolExport then ForeverPoolExport.autoCapture = false end
        addon.refreshPanel()
        report("Automatic capture stopped: " .. tostring(message))
    end
end

if C_Timer and C_Timer.NewTicker then C_Timer.NewTicker(60, function() autoCapture() end) end

local quickEvents = {
    BAG_UPDATE_DELAYED = {"bags", "bank"}, PLAYERBANKSLOTS_CHANGED = {"bank"},
    PLAYER_MONEY = {"gold"}, PLAYER_EQUIPMENT_CHANGED = {"equipment"},
    PLAYER_XP_UPDATE = {"xp"}, UPDATE_EXHAUSTION = {"xp"}, UPDATE_FACTION = {"reputations"},
    QUEST_LOG_UPDATE = {"quests"}
}
local queued
local function queueCapture(categories)
    if not ForeverPoolExport or not ForeverPoolExport.liveEnabled or not C_Timer or not C_Timer.After then return end
    if not queued then
        queued = {}
        C_Timer.After(2, function()
            local observed = queued
            queued = nil
            autoCapture(observed)
        end)
    end
    for _, category in ipairs(categories) do queued[category] = true end
end
for event in pairs(quickEvents) do
    unsupportedEvents[event] = not pcall(frame.RegisterEvent, frame, event)
end

for _, event in ipairs({ "BANKFRAME_OPENED", "BANKFRAME_CLOSED", "TRADE_SKILL_SHOW",
    "TRADE_SKILL_CLOSE", "CRAFT_SHOW", "CRAFT_CLOSE", "PLAYER_ENTERING_WORLD", "ZONE_CHANGED_NEW_AREA", "PLAYER_LOGOUT" }) do
    unsupportedEvents[event] = not pcall(frame.RegisterEvent, frame, event)
end
frame:SetScript("OnEvent", function(_, event)
    if quickEvents[event] then
        queueCapture(quickEvents[event])
    elseif event == "PLAYER_ENTERING_WORLD" then
        if ForeverPoolExport and ForeverPoolExport.liveEnabled and ForeverPoolExport.autoCapture ~= false then
            addon.setLiveExport(true)
        end
        if C_Timer and C_Timer.After then C_Timer.After(2, function() autoCapture() end) end
    elseif event == "ZONE_CHANGED_NEW_AREA" or event == "PLAYER_LOGOUT" then
        autoCapture()
    elseif event == "BANKFRAME_OPENED" or event == "BANKFRAME_CLOSED" then
        bankOpen = event == "BANKFRAME_OPENED"
        if bankOpen and C_Timer and C_Timer.After then
            C_Timer.After(0.5, function()
                if bankOpen then autoCapture() end
            end)
        end
    elseif event == "TRADE_SKILL_SHOW" or event == "TRADE_SKILL_CLOSE" then
        tradeOpen = event == "TRADE_SKILL_SHOW"
        if tradeOpen then queueCapture({"recipes", "professions"}) end
    else
        craftOpen = event == "CRAFT_SHOW"
        if craftOpen then queueCapture({"recipes", "professions"}) end
    end
end)
