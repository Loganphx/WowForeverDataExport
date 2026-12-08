local _, addon = ...
local maps = {}

local function mapArt(mapId)
    if maps[mapId] then return maps[mapId] end
    if not (C_Map.GetMapArtLayers and C_Map.GetMapArtLayerTextures) then return end
    local layers = C_Map.GetMapArtLayers(mapId)
    local layer = layers and layers[1]
    if not layer or layer.tileWidth < 1 or layer.tileHeight < 1 then return end
    local tiles = C_Map.GetMapArtLayerTextures(mapId, 1)
    local count = math.ceil(layer.layerWidth / layer.tileWidth) * math.ceil(layer.layerHeight / layer.tileHeight)
    if not tiles or count < 1 or count > 64 or #tiles ~= count then return end
    for _, id in ipairs(tiles) do
        if type(id) ~= "number" or id <= 0 then return end
    end
    local art = {
        width = layer.layerWidth, height = layer.layerHeight, tileWidth = layer.tileWidth,
        tileHeight = layer.tileHeight, tiles = tiles
    }
    maps[mapId] = art
    return art
end

local function exploredTiles(mapId, art)
    local api = C_MapExplorationInfo
    if not (art and api and api.GetExploredMapTextures) then return end
    local definitions = api.GetExploredMapTextures(mapId)
    if type(definitions) ~= "table" then return end
    local tiles = {}
    for _, overlay in ipairs(definitions) do
        local columns = math.ceil(overlay.textureWidth / art.tileWidth)
        for index, id in ipairs(overlay.fileDataIDs or {}) do
            if #tiles >= 256 then return tiles end
            if columns > 0 and type(id) == "number" and id > 0 then
                local left = (index - 1) % columns * art.tileWidth
                local top = math.floor((index - 1) / columns) * art.tileHeight
                local width = math.min(art.tileWidth, overlay.textureWidth - left)
                local height = math.min(art.tileHeight, overlay.textureHeight - top)
                if width > 0 and height > 0 then
                    tiles[#tiles + 1] = { id = id, x = overlay.offsetX + left, y = overlay.offsetY + top,
                        width = width, height = height }
                end
            end
        end
    end
    return tiles
end

local function mapLandmarks(mapId)
    local api = C_AreaPoiInfo
    if not (api and api.GetAreaPOIForMap and api.GetAreaPOIInfo) then return end
    local identifiers = api.GetAreaPOIForMap(mapId)
    if type(identifiers) ~= "table" then return end
    local points = {}
    for _, id in ipairs(identifiers) do
        if #points >= 100 then break end
        local marker = api.GetAreaPOIInfo(mapId, id)
        if marker and marker.name and marker.name ~= "" and marker.position then
            local x, y = marker.position:GetXY()
            if type(x) == "number" and type(y) == "number" and x >= 0 and x <= 1 and y >= 0 and y <= 1 then
                points[#points + 1] = { name = marker.name, x = math.floor(x * 10000 + .5), y = math.floor(y * 10000 + .5) }
            end
        end
    end
    return points
end

function addon.captureTravel(export, now)
    if export.travelDisabled or not C_Map or not C_Map.GetBestMapForUnit then return end
    local mapId = C_Map.GetBestMapForUnit("player")
    if type(mapId) ~= "number" or mapId < 1 then return end

    local data = export.travel and export.travel.data or {}
    local rows = {}
    for index = math.max(1, #data - 999), #data do
        if data[index].at >= now - 7 * 86400 then rows[#rows + 1] = data[index] end
    end
    local last = rows[#rows]
    if last and last.mapId == mapId and now - last.at < 60 then return end

    local info = C_Map.GetMapInfo and C_Map.GetMapInfo(mapId)
    local zone = info and info.name or (GetRealZoneText and GetRealZoneText())
    local position = C_Map.GetPlayerMapPosition and C_Map.GetPlayerMapPosition(mapId, "player")
    local x, y
    if position and position.GetXY then
        x, y = position:GetXY()
    end
    local row = { mapId = mapId, zone = zone ~= "" and zone or nil, at = now }
    if type(x) == "number" and type(y) == "number" and x >= 0 and x <= 1 and y >= 0 and y <= 1 and (x ~= 0 or y ~= 0) then
        row.x = math.floor(x * 10000 + 0.5)
        row.y = math.floor(y * 10000 + 0.5)
    end
    local ok, art = pcall(mapArt, mapId)
    if ok then row.art = art end
    local exploredOK, explored = pcall(exploredTiles, mapId, row.art)
    local landmarksOK, landmarks = pcall(mapLandmarks, mapId)
    if exploredOK then row.explored = explored end
    if landmarksOK then row.landmarks = landmarks end
    for _, old in ipairs(rows) do
        if old.mapId == mapId then
            if row.explored then old.explored = nil end
            if row.landmarks then old.landmarks = nil end
        end
    end
    rows[#rows + 1] = row
    return rows
end
