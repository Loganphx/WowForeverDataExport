local _, addon = ...

local panel, rows, tabs, autoButton, status, character, scanButton, scanStatus, liveButton, moveRelayButton, autoScanButton
local auctionControls, auctionScanButton, auctionScanStatus
local selected = 1
local palette = {
    shell = { 0.071, 0.065, 0.056, 0.98 },
    header = { 0.126, 0.102, 0.072, 1 },
    border = { 0.39, 0.30, 0.17, 1 },
    selected = { 0.25, 0.19, 0.11, 1 },
    idle = { 0.127, 0.117, 0.099, 1 },
    row = { 0.104, 0.096, 0.080, 1 },
    gold = { 0.96, 0.80, 0.49, 1 },
    text = { 0.92, 0.89, 0.81, 1 },
    muted = { 0.66, 0.64, 0.57, 1 },
    positive = { 0.66, 0.84, 0.69, 1 },
    warning = { 0.96, 0.71, 0.54, 1 },
}

local function count(entries, singular, plural)
    local number = #entries
    return number .. " " .. (number == 1 and singular or plural)
end

local function observedList(data, singular, plural)
    return count(data.entries, singular, plural) .. (data.partial and " (partial)" or "")
end

local function itemStacks(data)
    return count(data, "stack", "stacks")
end

local function balance(copper)
    return ("%dg %02ds %02dc"):format(math.floor(copper / 10000), math.floor(copper / 100) % 100, copper % 100)
end

local views = {
    { name = "Inventory", entries = {
        { "bags", "Bags", itemStacks },
        { "bank", "Bank", itemStacks, "Open your bank to observe it" },
        { "gold", "Gold", balance },
        { "equipment", "Equipment", function(data) return count(data.entries, "item", "items") end },
    } },
    { name = "Progress", entries = {
        { "xp", "Experience", function(data)
            local xp = data.maximum > 0 and ("%d / %d XP"):format(data.current, data.maximum) or "No XP target"
            return "Level " .. data.level .. " | " .. xp
        end },
        { "professions", "Professions", function(data) return observedList(data, "profession", "professions") end },
        { "reputations", "Reputations", function(data) return observedList(data, "faction", "factions") end },
        { "quests", "Quest log", function(data) return observedList(data, "quest", "quests") end },
        { "recipes", "Recipes", function(data) return count(data, "recipe", "recipes") end, "Open a profession window" },
    } },
    { name = "Activity", entries = {
        { "presence", "Guild online", function(data)
            local last = data.changes[#data.changes]
            return count(data.online, "online", "online") .. (last and (" | " .. last.name .. (last.online and " logged on" or " logged off")) or "")
        end },
        { "auction", "Auction scan", function(data) return data.tierCount and (data.tierCount .. " price tiers")
            or count(data.packedTiers or data.tiers, "price tier", "price tiers") end },
        { "market", "Auction prices", function(data) return count(data, "quote", "quotes") end },
        { "travel", "Travel", function(data) return count(data, "observation", "observations") end },
    } },
}

local function fill(owner, layer, color)
    local texture = owner:CreateTexture(nil, layer)
    texture:SetAllPoints()
    texture:SetColorTexture(unpack(color))
    return texture
end

local function label(owner, template, color)
    local font = owner:CreateFontString(nil, "OVERLAY", template)
    font:SetTextColor(unpack(color))
    font:SetJustifyH("LEFT")
    return font
end

local function button(owner, title, width, action)
    local control = CreateFrame("Button", nil, owner)
    control:SetSize(width, 27)
    control.background = fill(control, "BACKGROUND", palette.idle)
    local highlight = control:CreateTexture(nil, "HIGHLIGHT")
    highlight:SetAllPoints()
    highlight:SetColorTexture(0.86, 0.69, 0.40, 0.15)
    control:SetHighlightTexture(highlight)
    control.caption = label(control, "GameFontNormalSmall", palette.text)
    control.caption:SetPoint("CENTER")
    control.caption:SetText(title)
    control:SetScript("OnClick", action)
    return control
end

local function run(command)
    SlashCmdList.FOREVERPOOL(command)
    addon.refreshPanel()
end

local function renderScanControls(control, caption, idleLabel)
    local scan = addon.auctionScanStatus
    local phase = scan and scan.phase
    local busy = phase == "waiting" or phase == "reading"
    local textControl = control.caption or control
    caption:SetText(scan and scan.message or "")
    caption:SetTextColor(unpack(phase == "complete" and palette.positive or phase == "stopped" and palette.warning or palette.gold))
    textControl:SetText(busy and "Scanning..." or idleLabel)
    if control.nativeScanTab then
        control:EnableMouse(not busy)
    elseif busy then control:Disable() else control:Enable() end
end

function addon.refreshPanel()
    if auctionControls and auctionControls:IsVisible() then
        renderScanControls(auctionScanButton, auctionScanStatus, "Forever Pool: Scan")
    end
    if not panel or not panel:IsShown() then return end
    local export = ForeverPoolExport or {}
    local name = export.name or UnitName("player") or "Current character"
    local realm = export.realm
    character:SetText(type(realm) == "string" and realm ~= "" and name .. " / " .. realm or name)
    local automatic = export.autoCapture ~= false
    local relay = export.liveEnabled and automatic
    status:SetText(("Auto capture %s  /  Live relay %s"):format(automatic and "on" or "off", relay and "on" or "off"))
    status:SetTextColor(unpack(automatic and palette.positive or palette.muted))
    autoButton.caption:SetText(automatic and "Pause auto capture" or "Resume auto capture")
    liveButton.caption:SetText(export.liveEnabled and "Turn live off" or "Turn live on")
    autoScanButton.caption:SetText(export.autoAuction == false and "Auto scan off" or "Auto scan on")
    if relay then moveRelayButton:Enable() else moveRelayButton:Disable() end
    renderScanControls(scanButton, scanStatus, "Scan auction house")

    for index, tab in ipairs(tabs) do
        tab.background:SetColorTexture(unpack(index == selected and palette.selected or palette.idle))
        tab.caption:SetTextColor(unpack(index == selected and palette.gold or palette.text))
    end

    local entries = views[selected].entries
    for index, row in ipairs(rows) do
        local view = entries[index]
        if view then
            row.presenceRow = view[1] == "presence"
            row:EnableMouse(row.presenceRow)
            local saved = export[view[1]]
            local shown = saved and saved.data ~= nil and type(saved.observedAtUnix) == "number"
            row.title:SetText(view[2])
            row.summary:SetText(shown and view[3](saved.data) or view[4] or "No observation yet")
            row.summary:SetTextColor(unpack(shown and palette.text or palette.muted))
            row.timestamp:SetText(shown and date("%b %d, %H:%M", saved.observedAtUnix) or "")
            row:Show()
        else
            row:Hide()
        end
    end
end

local function buildPanel()
    panel = CreateFrame("Frame", "ForeverPoolPanel", UIParent)
    panel:Hide()
    panel:SetSize(560, 400)
    panel:SetPoint("CENTER")
    panel:SetFrameStrata("DIALOG")
    panel:EnableMouse(true)
    panel:SetMovable(true)
    panel:SetClampedToScreen(true)
    fill(panel, "BACKGROUND", palette.shell)
    local line = panel:CreateTexture(nil, "BORDER")
    line:SetPoint("TOPLEFT")
    line:SetPoint("TOPRIGHT")
    line:SetHeight(2)
    line:SetColorTexture(unpack(palette.border))

    local header = CreateFrame("Frame", nil, panel)
    header:SetPoint("TOPLEFT", 0, -2)
    header:SetPoint("TOPRIGHT", 0, -2)
    header:SetHeight(58)
    fill(header, "BACKGROUND", palette.header)
    header:EnableMouse(true)
    header:RegisterForDrag("LeftButton")
    header:SetScript("OnDragStart", function() panel:StartMoving() end)
    header:SetScript("OnDragStop", function() panel:StopMovingOrSizing() end)
    local title = label(header, "GameFontNormalLarge", palette.gold)
    title:SetPoint("TOPLEFT", 16, -10)
    title:SetText("Forever Pool")
    character = label(header, "GameFontHighlightSmall", palette.muted)
    character:SetPoint("BOTTOMLEFT", 16, 10)
    local close = CreateFrame("Button", nil, header, "UIPanelCloseButton")
    close:SetPoint("TOPRIGHT", -4, -3)
    close:SetScript("OnClick", function() panel:Hide() end)

    tabs = {}
    for index, view in ipairs(views) do
        local key = index
        local tab = button(panel, view.name, 111, function()
            selected = key
            addon.refreshPanel()
        end)
        tab:SetPoint("TOPLEFT", 16 + (index - 1) * 118, -70)
        tabs[index] = tab
    end
    local loot = button(panel, "Drop tables", 111, addon.toggleLootPanel)
    loot:SetPoint("TOPLEFT", 16 + #views * 118, -70)

    local timestampLabel = label(panel, "GameFontNormalSmall", palette.muted)
    timestampLabel:SetPoint("TOPRIGHT", -24, -105)
    timestampLabel:SetText("Last observed")
    rows = {}
    for index = 1, 5 do
        local row = CreateFrame("Frame", nil, panel)
        row:SetPoint("TOPLEFT", 16, -123 - (index - 1) * 30)
        row:SetPoint("TOPRIGHT", -16, -123 - (index - 1) * 30)
        row:SetHeight(28)
        fill(row, "BACKGROUND", palette.row)
        row.title = label(row, "GameFontNormalSmall", palette.gold)
        row.title:SetPoint("LEFT", 8, 0)
        row.summary = label(row, "GameFontHighlightSmall", palette.text)
        row.summary:SetPoint("LEFT", 126, 0)
        row.timestamp = label(row, "GameFontHighlightSmall", palette.muted)
        row.timestamp:SetPoint("RIGHT", -8, 0)
        row:SetScript("OnEnter", function(self)
            local presence = ForeverPoolExport and ForeverPoolExport.presence
            if not (self.presenceRow and presence and GameTooltip) then return end
            GameTooltip:SetOwner(self, "ANCHOR_RIGHT")
            GameTooltip:AddLine("Online at last observation")
            for index = 1, math.min(30, #presence.data.online) do GameTooltip:AddLine(presence.data.online[index], 1, 1, 1) end
            if #presence.data.online > 30 then GameTooltip:AddLine("See the dashboard for the full list.") end
            GameTooltip:Show()
        end)
        row:SetScript("OnLeave", function(self)
            if GameTooltip and GameTooltip:IsOwned(self) then GameTooltip:Hide() end
        end)
        rows[index] = row
    end

    status = label(panel, "GameFontHighlightSmall", palette.positive)
    status:SetPoint("TOPLEFT", 16, -282)
    moveRelayButton = button(panel, "Move relay", 110, addon.moveLiveRelay)
    moveRelayButton:SetPoint("TOPRIGHT", -16, -275)
    autoScanButton = button(panel, "Auto scan on", 110, function()
        run(ForeverPoolExport and ForeverPoolExport.autoAuction == false and "autoscan on" or "autoscan off")
    end)
    autoScanButton:SetPoint("RIGHT", moveRelayButton, "LEFT", -8, 0)
    scanStatus = label(panel, "GameFontHighlightSmall", palette.gold)
    scanStatus:SetPoint("TOPLEFT", 16, -305)
    scanStatus:SetPoint("TOPRIGHT", -16, -305)
    local capture = button(panel, "Capture now", 110, function() run("capture") end)
    capture:SetPoint("BOTTOMLEFT", 16, 37)
    autoButton = button(panel, "", 145, function()
        local paused = ForeverPoolExport and ForeverPoolExport.autoCapture == false
        run(paused and "auto on" or "auto off")
    end)
    autoButton:SetPoint("LEFT", capture, "RIGHT", 8, 0)
    scanButton = button(panel, "Scan auction house", 138, function() run("scan") end)
    scanButton:SetPoint("LEFT", autoButton, "RIGHT", 8, 0)
    liveButton = button(panel, "Turn live on", 100, function()
        run(ForeverPoolExport and ForeverPoolExport.liveEnabled and "live off" or "live on")
    end)
    liveButton:SetPoint("LEFT", scanButton, "RIGHT", 8, 0)
    local note = label(panel, "GameFontHighlightSmall", palette.muted)
    note:SetPoint("BOTTOMLEFT", 16, 14)
    note:SetText("Local observations. Guild sharing is managed by the companion.")
    panel:SetScript("OnShow", addon.refreshPanel)
    if UISpecialFrames then table.insert(UISpecialFrames, panel:GetName()) end
end

function addon.togglePanel()
    if not panel then buildPanel() end
    if panel:IsShown() then panel:Hide() else panel:Show() end
end

local function attachAuctionControls()
    local parent = AuctionHouseFrame
    if not (parent and parent:IsShown()) then parent = AuctionFrame end
    if not (parent and parent:IsShown()) then return end
    if not auctionControls then
        auctionControls = CreateFrame("Frame", nil, parent)
        auctionControls:SetSize(142, 27)
        auctionControls:SetClampedToScreen(true)
        local ok, tab = pcall(CreateFrame, "Button", nil, auctionControls, "PanelTabButtonTemplate")
        if ok and tab then
            auctionScanButton = tab
            tab.nativeScanTab = true
            if PanelTemplates_DeselectTab then PanelTemplates_DeselectTab(tab) end
            auctionScanButton:SetSize(142, 27)
            auctionScanButton:SetScript("OnClick", function() run("scan") end)
        else
            auctionScanButton = button(auctionControls, "Forever Pool: Scan", 142, function() run("scan") end)
        end
        auctionScanButton:SetPoint("LEFT")
        auctionScanStatus = label(auctionControls, "GameFontHighlightSmall", palette.gold)
        auctionScanStatus:SetPoint("TOPRIGHT", auctionControls, "BOTTOMRIGHT", 0, -3)
        auctionControls:SetScript("OnShow", addon.refreshPanel)
    elseif auctionControls:GetParent() ~= parent then
        auctionControls:SetParent(parent)
    end

    local bottom = parent:GetBottom()
    local lastTab, rightmost, tabs = nil, nil, {}
    local function consider(tab)
        if not tab or tabs[tab] or not tab:IsVisible() then return false end
        local top, right = tab:GetTop(), tab:GetRight()
        if not (top and right and top >= bottom - 12 and top <= bottom + 12) then return false end
        tabs[tab] = true
        if not rightmost or right > rightmost then lastTab, rightmost = tab, right end
        return true
    end
    local function findTabs(frame, depth)
        for _, child in ipairs({ frame:GetChildren() }) do
            if child ~= auctionControls and child:IsShown() and not tabs[child] then
                if child:IsObjectType("Button") then
                    for index = 1, child:GetNumPoints() do
                        local point, relative, edge = child:GetPoint(index)
                        if tabs[relative] and (point == "LEFT" or point == "TOPLEFT") and
                            (edge == "RIGHT" or edge == "TOPRIGHT") and consider(child) then break end
                    end
                elseif depth > 0 then
                    findTabs(child, depth - 1)
                end
            end
        end
    end
    if bottom then
        for _, tab in ipairs(parent.Tabs or {}) do consider(tab) end
        local parentName = parent:GetName()
        if parentName then
            for index = 1, parent.numTabs or 3 do consider(_G[parentName .. "Tab" .. index]) end
        end
        local tabLibrary = LibStub and LibStub:GetLibrary("LibAHTab-1-0", true)
        if parent == AuctionHouseFrame and tabLibrary and tabLibrary.GetButton and tabLibrary.DoesIDExist
            and tabLibrary:DoesIDExist("TSM_AH_TAB") then
            consider(tabLibrary:GetButton("TSM_AH_TAB"))
        end
        findTabs(parent, 2)
    end
    auctionControls:ClearAllPoints()
    if lastTab and parent:GetRight() and rightmost + 146 <= parent:GetRight() then
        auctionControls:SetPoint("TOPLEFT", lastTab, "TOPRIGHT", 4, 0)
    else
        auctionControls:SetPoint("TOPLEFT", parent, "BOTTOMLEFT", 12, lastTab and -32 or -2)
    end
    addon.refreshPanel()
end

local auctionEvents = CreateFrame("Frame")
auctionEvents:RegisterEvent("AUCTION_HOUSE_SHOW")
auctionEvents:SetScript("OnEvent", function()
    -- The auction UI is loaded on demand and may finish showing after the event.
    if C_Timer and C_Timer.After then
        C_Timer.After(0, attachAuctionControls)
        C_Timer.After(0.25, attachAuctionControls)
    else attachAuctionControls() end
end)
