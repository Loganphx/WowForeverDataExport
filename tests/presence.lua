local addon, export, now = {}, {}, 1735819200
local update, requested, relayed = nil, 0, 0
local roster = { { "Observer-Realm", true, 60, "Paladin" }, { "Friend-Realm", true, 57, "Mage" },
    { "Other-Realm", false, 31, "Hunter" } }
function CreateFrame() return { RegisterEvent = function() end, SetScript = function(_, _, callback) update = callback end } end
function IsInGuild() return true end
function GetGuildInfo() return "Stood In Fire" end
function GetRealmName() return "US PvP" end
function UnitGUID() return "Player-fixture" end
function GetServerTime() return now end
function GetNumGuildMembers() return 3 end
function GetGuildRosterInfo(index)
    local row = roster[index]
    if row then return row[1], nil, nil, row[3], row[4], nil, nil, nil, row[2] end
end
C_GuildInfo = { GuildRoster = function() requested = requested + 1 end }
function addon.guildPresenceExport() return export end
function addon.refreshPanel() end
function addon.publishLive(value, categories)
    assert(value == export and #categories == 1 and categories[1] == "presence")
    relayed = relayed + 1
end

assert(loadfile("GuildPresence.lua"))("ForeverPool", addon)
update(nil, "PLAYER_LOGIN")
assert(requested == 1)
update(nil, "GUILD_ROSTER_UPDATE")
assert(#export.presence.data.online == 2 and #export.presence.data.changes == 0)
assert(relayed == 0)
local offline = export.presence.data.members[3]
assert(offline.name == "Other-Realm" and offline.level == 31 and offline.class == "Hunter" and offline.online == false)
now = now + 10
export.liveEnabled = true
roster[2][2], roster[3][2] = false, true
update(nil, "GUILD_ROSTER_UPDATE")
local changes = export.presence.data.changes
assert(#changes == 2)
assert(relayed == 1)
local states = {}
for _, change in ipairs(changes) do states[change.name] = change.online; assert(change.at == now) end
assert(states["Friend-Realm"] == false and states["Other-Realm"] == true)
local prior = export.presence
roster[2] = nil
update(nil, "GUILD_ROSTER_UPDATE")
assert(export.presence == prior)
assert(relayed == 1)
roster[2] = { "New-Realm", true }
update(nil, "GUILD_ROSTER_UPDATE")
assert(#export.presence.data.changes == 2)
assert(export.presence.data.members[2].level == nil and export.presence.data.members[2].class == nil)
update(nil, "PLAYER_LOGOUT")
roster[1][2] = true
update(nil, "GUILD_ROSTER_UPDATE")
assert(#export.presence.data.changes == 2)
now = now + 86401
update(nil, "GUILD_ROSTER_UPDATE")
assert(#export.presence.data.changes == 0)
print("PASS guild presence baseline, transitions, incomplete roster, observation gap and retention")
