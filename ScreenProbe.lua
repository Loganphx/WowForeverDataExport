local _, addon = ...
local panel, cells, timer
local function update()
    local now = GetServerTime and GetServerTime() or time()
    local gold = GetMoney()
    local map, x, y = 0, 0, 0
    local export = ForeverPoolExport
    if not (export and export.travelDisabled) and C_Map then
        local ok, id, px, py = pcall(function()
            local id = C_Map.GetBestMapForUnit("player")
            local position = id and C_Map.GetPlayerMapPosition(id, "player")
            if not position then return end
            local px, py = position:GetXY()
            if px >= 0 and px <= 1 and py >= 0 and py <= 1 and (px ~= 0 or py ~= 0) then
                return id, math.floor(px * 10000 + .5), math.floor(py * 10000 + .5)
            end
        end)
        if ok and id then map, x, y = id, px, py end
    end
    local bytes = {170, 85, 1}
    local function append(value, size)
        for _ = 1, size do
            bytes[#bytes + 1] = value % 256
            value = math.floor(value / 256)
        end
    end
    append(now, 4)
    append(gold, 6)
    append(map, 4)
    append(x, 2)
    append(y, 2)
    local checksum = 0
    for i, byte in ipairs(bytes) do checksum = (checksum + i * byte) % 256 end
    append(checksum, 1)
    for row, byte in ipairs(bytes) do
        for column = 1, 8 do
            local shade = math.floor(byte / 2 ^ (8 - column)) % 2
            cells[row][column]:SetColorTexture(shade, shade, shade, 1)
        end
    end
end

function addon.setScreenProbe(enabled)
    if not enabled then
        if timer then timer:Cancel(); timer = nil end
        if panel then panel:Hide() end
        return
    end
    if not panel then
        panel = CreateFrame("Frame", nil, UIParent)
        panel:SetPoint("TOPLEFT")
        panel:SetFrameStrata("TOOLTIP")
        panel:SetSize(48, 132)
        cells = {}
        for row = 1, 22 do
            cells[row] = {}
            for column = 1, 8 do
                local cell = panel:CreateTexture(nil, "ARTWORK")
                cell:SetSize(6, 6)
                cell:SetPoint("TOPLEFT", panel, "TOPLEFT", (column - 1) * 6, -(row - 1) * 6)
                cells[row][column] = cell
            end
        end
    end
    update()
    panel:Show()
    if not timer then timer = C_Timer.NewTicker(1, update) end
end
