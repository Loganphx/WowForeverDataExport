local _, addon = ...

local recent = {}
local nextPrune = 0
local panel, search, results, content

local function readable(value)
    return not issecretvalue or not issecretvalue(value)
end

local function creatureId(guid)
    if not readable(guid) or type(guid) ~= "string" then return end
    return tonumber(guid:match("^Creature%-%d+%-%d+%-%d+%-%d+%-(%d+)%-"))
end

local function recordKill(...)
    local _, event, _, source, _, _, _, dest, name = ...
    if not readable(event) or event ~= "PARTY_KILL" or not readable(source) or not source then return end
    if source ~= UnitGUID("player") and source ~= UnitGUID("pet") then return end
    local id = creatureId(dest)
    if not id then return end
    local now = GetTime()
    if now >= nextPrune then
        for guid, kill in pairs(recent) do
            if kill.expires <= now then recent[guid] = nil end
        end
        nextPrune = now + 60
    end
    if recent[dest] then return end
    if type(ForeverPoolLoot) ~= "table" then ForeverPoolLoot = {} end
    local mob = ForeverPoolLoot[id]
    if not mob then
        mob = { kills = 0, inspected = 0, items = {} }
        ForeverPoolLoot[id] = mob
    end
    if readable(name) and type(name) == "string" and name ~= "" then mob.name = name end
    mob.kills = mob.kills + 1
    recent[dest] = { mob = mob, expires = now + 1800 }
    return true
end

local function recordLoot()
    local observations = {}
    local now = GetTime()
    for slot = 1, GetNumLootItems() do
        local link = GetLootSlotLink(slot)
        local itemId = readable(link) and type(link) == "string" and tonumber(link:match("|Hitem:(%d+)"))
        local sources = { GetLootSourceInfo(slot) }
        for i = 1, #sources, 2 do
            local guid, quantity = sources[i], sources[i + 1]
            local kill = readable(guid) and type(guid) == "string" and recent[guid]
            if kill and not kill.inspected and kill.expires > now then
                local observation = observations[guid] or { items = {} }
                observations[guid] = observation
                local validQuantity = readable(quantity) and type(quantity) == "number" and quantity > 0
                if itemId and validQuantity then
                    local drop = observation.items[itemId] or { quantity = 0 }
                    observation.items[itemId] = drop
                    drop.quantity = drop.quantity + quantity
                    drop.name = link:match("%[(.-)%]")
                elseif itemId or not readable(link) or (GetLootSlotType and Enum and Enum.LootSlotType and
                    GetLootSlotType(slot) == Enum.LootSlotType.Item) then
                    observation.incomplete = true
                end
            end
        end
    end
    local changed = false
    for guid, observation in pairs(observations) do
        if not observation.incomplete then
            changed = true
            local kill = recent[guid]
            kill.inspected = true
            local mob = kill.mob
            mob.inspected = mob.inspected + 1
            for id, observed in pairs(observation.items) do
                local drop = mob.items[id] or { corpses = 0, quantity = 0 }
                mob.items[id] = drop
                drop.name = observed.name or drop.name
                drop.corpses = drop.corpses + 1
                drop.quantity = drop.quantity + observed.quantity
            end
        end
    end
    return changed
end

local function refresh()
    if not panel or not panel:IsShown() then return end
    local query = search:GetText():lower():match("^%s*(.-)%s*$")
    local mobs = {}
    for id, mob in pairs(ForeverPoolLoot or {}) do
        local name = mob.name or ("NPC #" .. id)
        if name:lower():find(query, 1, true) or tostring(id) == query then
            mobs[#mobs + 1] = { id = id, name = name, mob = mob }
        end
    end
    table.sort(mobs, function(a, b)
        if a.name ~= b.name then return a.name < b.name end
        return a.id < b.id
    end)
    local lines = {}
    if #mobs == 0 then lines[1] = "No recorded mobs match this search." end
    for index = 1, math.min(#mobs, 25) do
        local row = mobs[index]
        local mob = row.mob
        lines[#lines + 1] = ("|cffffd58a%s|r  •  NPC %d"):format(row.name, row.id)
        lines[#lines + 1] = ("%d kills recorded  •  %d corpses with readable loot sources"):format(mob.kills, mob.inspected)
        local items = {}
        for id, drop in pairs(mob.items) do items[#items + 1] = { id = id, drop = drop } end
        table.sort(items, function(a, b)
            if a.drop.corpses ~= b.drop.corpses then return a.drop.corpses > b.drop.corpses end
            return a.id < b.id
        end)
        if #items == 0 then lines[#lines + 1] = "  No item drops recorded." end
        for _, item in ipairs(items) do
            local drop = item.drop
            lines[#lines + 1] = ("  %s  •  %d units  •  seen on %d/%d corpses (%.1f%%)"):format(
                drop.name or ("Item #" .. item.id), drop.quantity, drop.corpses, mob.inspected,
                100 * drop.corpses / mob.inspected)
        end
        lines[#lines + 1] = ""
    end
    if #mobs > 25 then lines[#lines + 1] = "Showing 25 mobs. Search by name or NPC ID to narrow the list." end
    results:SetText(table.concat(lines, "\n"))
    content:SetHeight(math.max(1, results:GetStringHeight() + 12))
end

function addon.toggleLootPanel()
    if not panel then
        panel = CreateFrame("Frame", "ForeverPoolLootPanel", UIParent, "BasicFrameTemplateWithInset")
        panel:SetSize(540, 450)
        panel:SetPoint("CENTER")
        panel:SetFrameStrata("DIALOG")
        panel:SetClampedToScreen(true)
        if panel.TitleText then panel.TitleText:SetText("Forever Pool • Drop tables") end
        local hint = panel:CreateFontString(nil, "OVERLAY", "GameFontHighlightSmall")
        hint:SetPoint("TOPLEFT", 16, -38)
        hint:SetPoint("RIGHT", -16, 0)
        hint:SetJustifyH("LEFT")
        hint:SetText("Search by mob name or NPC ID. Percentages use corpses with readable loot sources.")
        search = CreateFrame("EditBox", nil, panel, "InputBoxTemplate")
        search:SetSize(235, 24)
        search:SetPoint("TOPLEFT", 22, -55)
        search:SetAutoFocus(false)
        local scroll = CreateFrame("ScrollFrame", nil, panel, "UIPanelScrollFrameTemplate")
        scroll:SetPoint("TOPLEFT", 16, -95)
        scroll:SetPoint("BOTTOMRIGHT", -32, 14)
        content = CreateFrame("Frame", nil, scroll)
        content:SetSize(486, 1)
        scroll:SetScrollChild(content)
        results = content:CreateFontString(nil, "OVERLAY", "GameFontHighlight")
        results:SetPoint("TOPLEFT")
        results:SetPoint("TOPRIGHT")
        results:SetJustifyH("LEFT")
        search:SetScript("OnTextChanged", function()
            scroll:SetVerticalScroll(0)
            refresh()
        end)
        search:SetScript("OnEscapePressed", function(self) self:ClearFocus() end)
        panel:SetScript("OnShow", refresh)
        panel:Hide()
        if UISpecialFrames then table.insert(UISpecialFrames, panel:GetName()) end
    end
    if panel:IsShown() then panel:Hide() else panel:Show() end
end

local events = CreateFrame("Frame")
if CombatLogGetCurrentEventInfo then pcall(events.RegisterEvent, events, "COMBAT_LOG_EVENT_UNFILTERED") end
if GetLootSourceInfo and GetLootSlotLink and GetNumLootItems then events:RegisterEvent("LOOT_OPENED") end
events:SetScript("OnEvent", function(_, event, _, fromItem)
    local changed
    if event == "COMBAT_LOG_EVENT_UNFILTERED" then
        changed = recordKill(CombatLogGetCurrentEventInfo())
    elseif readable(fromItem) and not fromItem then
        changed = recordLoot()
    end
    if changed then refresh() end
end)
