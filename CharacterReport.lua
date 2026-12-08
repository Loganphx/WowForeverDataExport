local _, addon = ...

local function experience()
    if not (UnitLevel and UnitXP and UnitXPMax) then return end
    local level, current, maximum = UnitLevel("player"), UnitXP("player"), UnitXPMax("player")
    if type(level) ~= "number" or level < 1 or type(current) ~= "number" or type(maximum) ~= "number" then return end
    return { level = level, current = current, maximum = maximum, rested = GetXPExhaustion and GetXPExhaustion() }
end

local function professions()
    local entries = {}
    if GetProfessions and GetProfessionInfo then
        local indices = { GetProfessions() }
        for slot = 1, 6 do
            if indices[slot] then
                local name, _, rank, maximum = GetProfessionInfo(indices[slot])
                if not name or type(rank) ~= "number" then return end
                entries[#entries + 1] = { name = name, rank = rank, maximum = maximum }
            end
        end
        if #entries > 0 then return { entries = entries, partial = false } end
    end

    local skills = C_SkillInfo
    local count, info
    if skills and skills.GetNumSkillLines and skills.GetSkillLineInfo then
        count, info = skills.GetNumSkillLines, skills.GetSkillLineInfo
    elseif GetNumSkillLines and GetSkillLineInfo then
        count = GetNumSkillLines
        info = function(index)
            local name, header, expanded, rank, _, _, maximum = GetSkillLineInfo(index)
            return { name = name, isHeader = header, isCollapsed = not expanded, rank = rank, maxRank = maximum }
        end
    else
        return
    end

    local partial, inProfessions, found = false, false, false
    local total = count()
    if type(total) ~= "number" or total < 1 then return end
    for index = 1, total do
        local row = info(index)
        if not row then return end
        if row.isHeader then
            inProfessions = row.name == TRADE_SKILLS or row.name == SECONDARY_SKILLS
            if inProfessions then
                found = true
                if row.isCollapsed then partial = true end
            end
        elseif inProfessions and row.name and type(row.rank) == "number" then
            entries[#entries + 1] = { name = row.name, rank = row.rank, maximum = row.maxRank }
        end
    end
    if found then return { entries = entries, partial = partial } end
end

local function equippedEnchant(slot, itemId)
    if not GetInventoryItemLink then return end
    local link = GetInventoryItemLink("player", slot)
    if type(link) ~= "string" or (issecretvalue and issecretvalue(link)) then return end
    local payload = link:match("|H(item:[^|]+)|h") or link
    local linkedId, enchant = payload:match("^item:(%d+):([^:]*)")
    if tonumber(linkedId) ~= itemId then return end
    if enchant == "" then return 0 end
    if enchant and enchant:match("^%d+$") then return tonumber(enchant) end
end

local function equipment()
    if not GetInventoryItemID then return end
    local entries = {}
    for slot = 1, 19 do
        local id = GetInventoryItemID("player", slot)
        if id and id > 0 then
            local name = GetItemInfo and GetItemInfo(id)
            local icon = GetInventoryItemTexture and GetInventoryItemTexture("player", slot)
            entries[#entries + 1] = { slot = slot, itemId = id, name = name,
                iconId = type(icon) == "number" and icon > 0 and icon or nil,
                enchantId = equippedEnchant(slot, id) }
        end
    end
    local effective
    if UnitArmor then
        local _, armor = UnitArmor("player")
        if type(armor) == "number" then effective = armor end
    end
    return { armor = effective, entries = entries }
end

local function reputations()
    local count, info
    local api = C_Reputation
    if api and api.GetNumFactions and api.GetFactionDataByIndex then
        count = api.GetNumFactions
        info = function(index)
            local row = api.GetFactionDataByIndex(index)
            if not row then return end
            return {
                name = row.name, factionId = row.factionID, header = row.isHeader,
                collapsed = row.isCollapsed, hasStanding = row.isHeaderWithRep, standing = row.reaction,
                current = row.currentStanding, minimum = row.currentReactionThreshold, maximum = row.nextReactionThreshold
            }
        end
    elseif GetNumFactions and GetFactionInfo then
        count = GetNumFactions
        info = function(index)
            local name, _, standing, minimum, maximum, current, _, _, header, collapsed, hasStanding, _, _, factionId =
                GetFactionInfo(index)
            if not name then return end
            return {
                name = name, factionId = factionId, header = header, collapsed = collapsed,
                hasStanding = hasStanding, standing = standing, current = current, minimum = minimum, maximum = maximum
            }
        end
    else
        return
    end

    local entries, partial = {}, false
    local total = count()
    if type(total) ~= "number" or total < 1 then return end
    for index = 1, total do
        local row = info(index)
        if not row then return end
        if row.header and row.collapsed then partial = true end
        if (not row.header or row.hasStanding) then
            if not (row.name and type(row.standing) == "number" and row.standing >= 1 and row.standing <= 8
                and type(row.current) == "number" and type(row.minimum) == "number" and type(row.maximum) == "number") then
                partial = true
            else
                entries[#entries + 1] = {
                    name = row.name, factionId = row.factionId and row.factionId > 0 and row.factionId or nil,
                    standing = row.standing, standingName = _G["FACTION_STANDING_LABEL" .. row.standing],
                    current = row.current, minimum = row.minimum, maximum = row.maximum
                }
            end
        end
    end
    return { entries = entries, partial = partial }
end

local function quests()
    local log = C_QuestLog
    if not (log and log.GetNumQuestLogEntries and log.GetInfo) then return end
    local count = log.GetNumQuestLogEntries()
    if type(count) ~= "number" then return end
    local entries, partial = {}, false
    for index = 1, count do
        local info = log.GetInfo(index)
        if not info or (info.isHeader and info.isCollapsed) then partial = true end
        if info and not info.isHeader and info.questID and info.questID > 0 and info.title then
            local quest = { questId = info.questID, title = info.title }
            if log.ReadyForTurnIn then quest.ready = not not log.ReadyForTurnIn(info.questID) end
            local objectives = log.GetQuestObjectives and log.GetQuestObjectives(info.questID)
            if type(objectives) == "table" then
                quest.objectives = {}
                for _, objective in ipairs(objectives) do
                    if type(objective.text) == "string" and objective.text ~= "" then
                        quest.objectives[#quest.objectives + 1] = {
                            text = objective.text, fulfilled = objective.numFulfilled,
                            required = objective.numRequired, complete = objective.finished
                        }
                    end
                end
            end
            entries[#entries + 1] = quest
        end
    end
    return { entries = entries, partial = partial }
end

addon.reportReaders = {
    { "xp", experience }, { "professions", professions }, { "equipment", equipment },
    { "reputations", reputations }, { "quests", quests },
}
