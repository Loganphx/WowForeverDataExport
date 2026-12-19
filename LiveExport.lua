local _, addon = ...
local columns, rows = 48, 24
local payloadSize = columns * (rows - 1) - 18
local maxBytes = 32 * 1024 * 1024
local panel, timer, cells
local moveLabel, moving
local cellPixels, searchWidth, searchHeight = 3, 420, 240
local pending, current = {}, nil
local suspendedAuction, lastAuctionStamp, auctionRepeat, repeatAfter
local sequence = math.random(1, 2000000000)

local function serialize(value, parts)
    if issecretvalue and issecretvalue(value) then error("Protected value") end
    local kind = type(value)
    if kind == "table" then
        parts[#parts + 1] = "{"
        -- Capture tables use either contiguous list indexes or string keys.
        for _, item in ipairs(value) do
            serialize(item, parts)
            parts[#parts + 1] = ","
        end
        for key, item in pairs(value) do
            if type(key) == "string" then
                parts[#parts + 1] = "["
                serialize(key, parts)
                parts[#parts + 1] = "]="
                serialize(item, parts)
                parts[#parts + 1] = ","
            end
        end
        parts[#parts + 1] = "}"
    elseif kind == "string" then
        local escaped = value:gsub('[%z\1-\31\\"]', function(character)
            return string.format("\\%03d", character:byte())
        end)
        parts[#parts + 1] = '"' .. escaped .. '"'
    elseif kind == "boolean" then
        parts[#parts + 1] = tostring(value)
    elseif kind == "number" and value == math.floor(value) and math.abs(value) < 9007199254740992 then
        parts[#parts + 1] = string.format("%.0f", value)
    else
        error("Unsupported export value")
    end
end

local function checksum(text)
    local a, b = 1, 0
    for i = 1, #text do
        a = (a + text:byte(i)) % 65521
        b = (b + a) % 65521
    end
    return b * 65536 + a
end

local function encode(export, category)
    local parts = {"ForeverPoolExport = "}
    local observation = export[category]
    if category == "travel" then
        local points = {}
        for index = math.max(1, #observation.data - 15), #observation.data do
            local point = observation.data[index]
            points[#points + 1] = { mapId = point.mapId, at = point.at, zone = point.zone, x = point.x, y = point.y }
        end
        observation = { observedAtUnix = observation.observedAtUnix, data = points }
    end
    serialize({
        version = 1, guid = export.guid, name = export.name, realm = export.realm,
        [category] = observation
    }, parts)
    local text = table.concat(parts)
    if C_EncodingUtil and C_EncodingUtil.CompressString then
        local ok, compressed = pcall(C_EncodingUtil.CompressString, text)
        if ok and type(compressed) == "string" and #compressed + 4 < #text then text = "FPZ1" .. compressed end
    end
    if #text > maxBytes then return end
    sequence = (sequence + 1) % 2147483648
    return { category = category, text = text, checksum = checksum(text), id = sequence + 2147483648, page = 0 }
end

local function bytes(value, count)
    local parts = {}
    for i = 1, count do
        parts[i] = string.char(value % 256)
        value = math.floor(value / 256)
    end
    return table.concat(parts)
end

local function placePanel(dragged)
    local screenWidth, screenHeight = GetPhysicalScreenSize()
    local width, height = UIParent:GetSize()
    if screenWidth <= 0 or screenHeight <= 0 or width <= 0 or height <= 0 then return end
    local unitX, unitY = width / screenWidth, height / screenHeight
    local export = ForeverPoolExport
    local x = export and export.liveRight or 12
    local y = export and export.liveBottom or 12
    if dragged then
        x = (UIParent:GetRight() - panel:GetRight()) / unitX
        y = (panel:GetBottom() - UIParent:GetBottom()) / unitY
    end
    x = math.max(0, math.min(math.min(screenWidth, searchWidth) - columns * cellPixels, math.floor(x + 0.5)))
    y = math.max(0, math.min(math.min(screenHeight, searchHeight) - rows * cellPixels, math.floor(y + 0.5)))
    if dragged and export then export.liveRight, export.liveBottom = x, y end
    local cellWidth, cellHeight = unitX * cellPixels, unitY * cellPixels
    panel:ClearAllPoints()
    panel:SetPoint("BOTTOMRIGHT", UIParent, "BOTTOMRIGHT", -x * unitX, y * unitY)
    panel:SetSize(columns * cellWidth, rows * cellHeight)
    for index, cell in ipairs(cells) do
        local column, row = (index - 1) % columns, math.floor((index - 1) / columns) + 1
        cell:ClearAllPoints()
        cell:SetSize(cellWidth, cellHeight)
        cell:SetPoint("TOPLEFT", panel, "TOPLEFT", column * cellWidth, -row * cellHeight)
    end
end

local function draw()
    if moving then return end
    local now = GetServerTime and GetServerTime() or time()
    if auctionRepeat and now > auctionRepeat.expires then auctionRepeat, repeatAfter = nil, nil end
    if auctionRepeat and repeatAfter and now >= repeatAfter and not pending.auction and not suspendedAuction
        and not (current and current.category == "auction") then
        pending.auction, repeatAfter = auctionRepeat, nil
    end
    if current and current.category == "auction" and (pending.presence or pending.travel) then
        suspendedAuction, current = current, nil
    end
    if not current then
        current = pending.presence or pending.travel or suspendedAuction or pending.auction
        if not current then panel:Hide(); return end
        if current == suspendedAuction then suspendedAuction = nil
        else pending[current.category] = nil end
    end
    local message = current
    local first = message.page * payloadSize + 1
    local chunk = message.text:sub(first, first + payloadSize - 1)
    local packet = bytes(message.id, 4) .. bytes(message.page, 2) ..
        bytes(math.ceil(#message.text / payloadSize), 2) .. bytes(#chunk, 2) ..
        bytes(message.checksum, 4) .. bytes(checksum(chunk), 4) .. chunk
    for index = 1, #cells - columns do
        local cell = cells[index + columns]
        local value = packet:byte(index) or 0
        cell:SetColorTexture(math.floor(value / 16) / 15, (value % 16) / 15, 0.4, 1)
    end
    panel:Show()
    message.page = message.page + 1
    if first + #chunk > #message.text then
        current = nil
        if message.category == "auction" and message == auctionRepeat then
            message.page = 0
            repeatAfter = now + 20
        end
    end
end

local function finishMove()
    moving = nil
    moveLabel:Hide()
    panel.moveBackground:Hide()
    panel:EnableMouse(false)
    panel:Hide()
end

function addon.setLiveExport(enabled)
    if not enabled then
        if timer then timer:Cancel(); timer = nil end
        if panel then
            if moving then panel:StopMovingOrSizing() end
            finishMove()
        end
        pending, current, suspendedAuction = {}, nil, nil
        lastAuctionStamp, auctionRepeat, repeatAfter = nil, nil, nil
        return
    end
    if timer then return end
    if not panel then
        panel = CreateFrame("Frame", nil, UIParent)
        panel:SetFrameStrata("TOOLTIP")
        panel:SetFrameLevel(20)
        panel:SetMovable(true)
        panel:SetClampedToScreen(true)
        panel:EnableMouse(false)
        panel:RegisterForDrag("LeftButton")
        panel:SetScript("OnDragStart", function(self)
            if moving then self:StartMoving() end
        end)
        panel:SetScript("OnDragStop", function(self)
            if not moving then return end
            self:StopMovingOrSizing()
            placePanel(true)
            finishMove()
        end)
        for _, event in ipairs({ "UI_SCALE_CHANGED", "DISPLAY_SIZE_CHANGED" }) do
            pcall(panel.RegisterEvent, panel, event)
        end
        panel:SetScript("OnEvent", function()
            if not moving then placePanel(false) end
        end)
        panel:Hide()
        cells = {}
        for row = 1, rows do
            for column = 1, columns do
                local cell = panel:CreateTexture(nil, "ARTWORK")
                cells[#cells + 1] = cell
                if row == 1 then
                    local shade = column % 2
                    cell:SetColorTexture(shade, shade, shade, 1)
                end
            end
        end
        local background = panel:CreateTexture(nil, "OVERLAY")
        background:SetColorTexture(0.18, 0.11, 0.05, 0.97)
        background:SetAllPoints()
        moveLabel = panel:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
        moveLabel:SetPoint("CENTER")
        moveLabel:SetText("Drag relay")
        moveLabel:Hide()
        background:Hide()
        panel.moveBackground = background
    end
    placePanel(false)
    timer = C_Timer.NewTicker(0.22, draw)
end

function addon.moveLiveRelay()
    if not timer then return end
    if moving then
        finishMove()
        return
    end
    moving = true
    panel:EnableMouse(true)
    panel.moveBackground:Show()
    moveLabel:Show()
    panel:Show()
end

function addon.publishLive(export, categories)
    if not timer then return end
    for _, category in ipairs(categories) do
        if (category == "presence" or (category == "travel" and not export.travelDisabled)) and export[category] then
            local ok, message = pcall(encode, export, category)
            if ok and message then pending[category] = message end
        elseif category == "auction" and export.auction then
            local observed = export.auction.observedAtUnix
            local now = GetServerTime and GetServerTime() or time()
            if observed and now - observed <= 3600 and lastAuctionStamp ~= observed then
                local ok, message = pcall(encode, export, category)
                if ok and message then
                    if suspendedAuction then suspendedAuction = nil end
                    if current and current.category == "auction" then current = nil end
                    pending.auction, auctionRepeat, lastAuctionStamp, repeatAfter = message, message, observed, nil
                    message.expires = observed + 3600
                    print(("Forever Pool: Auction live relay queued (%d pages, %d bytes). Keep WoW visible for sync."):format(
                        math.ceil(#message.text / payloadSize), #message.text))
                else
                    print("Forever Pool: Auction scan saved, but live relay could not encode it.")
                end
            end
        end
    end
end

function addon.dropLiveTravel()
    pending.travel = nil
    if current and current.category == "travel" then current = nil end
    if panel and not moving then panel:Hide() end
end
