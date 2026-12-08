local _, addon = ...
local columns, rows = 48, 24
local payloadSize = columns * (rows - 1) - 14
local maxBytes = 2 * 1024 * 1024
local panel, timer, cells
local pending, current = {}, nil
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

local function encode(export, category)
    local parts = {"ForeverPoolExport = "}
    serialize({
        version = 1, guid = export.guid, name = export.name, realm = export.realm,
        [category] = export[category]
    }, parts)
    local text = table.concat(parts)
    if #text > maxBytes then return end
    local a, b = 1, 0
    for i = 1, #text do
        a = (a + text:byte(i)) % 65521
        b = (b + a) % 65521
    end
    sequence = (sequence + 1) % 4294967296
    return { category = category, text = text, checksum = b * 65536 + a, id = sequence, page = 0 }
end

local function bytes(value, count)
    local parts = {}
    for i = 1, count do
        parts[i] = string.char(value % 256)
        value = math.floor(value / 256)
    end
    return table.concat(parts)
end

local function draw()
    if not current then
        for _, message in pairs(pending) do
            if not current or #message.text < #current.text then current = message end
        end
        if not current then panel:Hide(); return end
        pending[current.category] = nil
    end
    local message = current
    local first = message.page * payloadSize + 1
    local chunk = message.text:sub(first, first + payloadSize - 1)
    local packet = bytes(message.id, 4) .. bytes(message.page, 2) ..
        bytes(math.ceil(#message.text / payloadSize), 2) .. bytes(#chunk, 2) ..
        bytes(message.checksum, 4) .. chunk
    for index, cell in ipairs(cells) do
        local value = packet:byte(index) or 0
        cell:SetColorTexture(math.floor(value / 16) / 15, (value % 16) / 15, 0.4, 1)
    end
    panel:Show()
    message.page = message.page + 1
    if first + #chunk > #message.text then current = nil end
end

function addon.setLiveExport(enabled)
    if not enabled then
        if timer then timer:Cancel(); timer = nil end
        if panel then panel:Hide() end
        pending, current = {}, nil
        return
    end
    if timer then return end
    if not panel then
        panel = CreateFrame("Frame", nil, UIParent)
        panel:SetPoint("TOPLEFT")
        panel:SetFrameStrata("TOOLTIP")
        panel:SetFrameLevel(20)
        panel:SetSize(columns * 4, rows * 4)
        panel:Hide()
        cells = {}
        for row = 1, rows do
            for column = 1, columns do
                local cell = panel:CreateTexture(nil, "ARTWORK")
                cell:SetSize(4, 4)
                cell:SetPoint("TOPLEFT", panel, "TOPLEFT", (column - 1) * 4, -(row - 1) * 4)
                if row == 1 then
                    local shade = column % 2
                    cell:SetColorTexture(shade, shade, shade, 1)
                else
                    cells[#cells + 1] = cell
                end
            end
        end
    end
    timer = C_Timer.NewTicker(0.22, draw)
end

function addon.publishLive(export, categories)
    if not timer then return end
    for _, category in ipairs(categories) do
        if export[category] then
            local ok, message = pcall(encode, export, category)
            if ok and message then pending[category] = message end
        end
    end
end

function addon.dropLiveTravel()
    pending.travel = nil
    if current and current.category == "travel" then current = nil end
    if panel then panel:Hide() end
end
