local _, addon = ...

local previous, guildKey
local DAY = 86400
local LIMIT = 200

function addon.resetGuildPresence()
    previous, guildKey = nil, nil
end

local function public(value, kind)
    return type(value) == kind and not (issecretvalue and issecretvalue(value))
end

local function requestRoster()
    if not (IsInGuild and IsInGuild()) then return end
    local request = (C_GuildInfo and C_GuildInfo.GuildRoster) or GuildRoster
    if request then pcall(request) end
end

local function observeRoster()
    if not (IsInGuild and IsInGuild() and GetGuildInfo and GetNumGuildMembers and GetGuildRosterInfo) then
        previous, guildKey = nil, nil
        return
    end
    local guild = GetGuildInfo("player")
    local realm = GetRealmName()
    local identity = UnitGUID("player")
    if not public(guild, "string") or not public(realm, "string") or not public(identity, "string") then return end
    local key = identity .. "\n" .. guild .. "\n" .. realm
    if guildKey ~= key then previous, guildKey = nil, key end
    local count = GetNumGuildMembers()
    if not public(count, "number") or count < 1 or count > 1500 then previous = nil; return end
    local roster, online, members = {}, {}, {}
    for index = 1, count do
        local name, _, _, level, class, _, _, _, present = GetGuildRosterInfo(index)
        if not public(name, "string") or name == "" or #name > 120 or not public(present, "boolean") or roster[name] ~= nil then
            previous = nil
            return
        end
        roster[name] = present
        members[#members + 1] = {
            name = name, online = present,
            level = public(level, "number") and level > 0 and level % 1 == 0 and level or nil,
            class = public(class, "string") and class ~= "" and class or nil
        }
        if present then online[#online + 1] = name end
    end
    table.sort(online)
    local export = addon.guildPresenceExport()
    if not export or export.autoCapture == false then previous = nil; return end
    local now = GetServerTime and GetServerTime() or time()
    local saved = export.presence and export.presence.data
    local changes = {}
    if saved and saved.guild == guild and saved.realm == realm then
        for _, change in ipairs(saved.changes) do
            if change.at >= now - DAY and change.at <= now then changes[#changes + 1] = change end
        end
    end
    if previous then
        for name, present in pairs(roster) do
            if previous[name] ~= nil and present ~= previous[name] then
                changes[#changes + 1] = { name = name, online = present, at = now }
            end
        end
    end
    while #changes > LIMIT do table.remove(changes, 1) end
    previous = roster
    export.presence = { observedAtUnix = now, data = {
        guild = guild, realm = realm, online = online, changes = changes, members = members
    } }
    if export.liveEnabled then addon.publishLive(export, { "presence" }) end
    addon.refreshPanel()
end

local events = CreateFrame("Frame")
for _, event in ipairs({ "PLAYER_LOGIN", "PLAYER_GUILD_UPDATE", "GUILD_ROSTER_UPDATE", "PLAYER_LOGOUT" }) do
    pcall(events.RegisterEvent, events, event)
end
events:SetScript("OnEvent", function(_, event)
    if event == "GUILD_ROSTER_UPDATE" then
        observeRoster()
    elseif event == "PLAYER_LOGOUT" then
        previous, guildKey = nil, nil
    else
        previous, guildKey = nil, nil
        requestRoster()
    end
end)

if C_Timer and C_Timer.NewTicker then C_Timer.NewTicker(60, requestRoster) end
