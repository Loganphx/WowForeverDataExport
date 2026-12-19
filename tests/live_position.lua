local addon = {}
local frame, draw
local function region()
    local value = { scripts = {} }
    function value:SetSize(w, h) self.width, self.height = w, h end
    function value:SetPoint(point, parent, relative, x, y) self.point, self.x, self.y = point, x, y end
    function value:SetColorTexture(r, g, b) self.r, self.g, self.b = r, g, b end
    function value:Show() self.visible = true end
    function value:Hide() self.visible = false end
    function value:EnableMouse(enabled) self.mouse = enabled end
    function value:SetScript(event, callback) self.scripts[event] = callback end
    function value:GetRight() return self.right end
    function value:GetBottom() return self.bottom end
    return setmetatable(value, { __index = function() return function() end end })
end

UIParent = { GetSize = function() return 960, 540 end,
    GetRight = function() return 960 end, GetBottom = function() return 0 end }
function GetPhysicalScreenSize() return 1920, 1080 end
local now = 101
function GetServerTime() return now end
function CreateFrame()
    frame = region()
    frame.textures = {}
    function frame:CreateTexture()
        local texture = region()
        table.insert(self.textures, texture)
        return texture
    end
    frame.CreateFontString = region
    return frame
end
C_Timer = { NewTicker = function(_, callback)
    draw = callback
    return { Cancel = function() end }
end }

assert(loadfile("LiveExport.lua"))("ForeverPool", addon)
ForeverPoolExport = {
    guid = "Player-fixture", name = "Fixture", realm = "Forever",
    gold = { observedAtUnix = 100, data = 5 },
    presence = { observedAtUnix = 100, data = { online = {"Fixture"} } },
    travel = { observedAtUnix = 100, data = {{ mapId = 10, zone = "Fixture Zone", at = 100, x = 5000, y = 4500,
        art = { width = 256 } }} }
}
addon.setLiveExport(true)
assert(frame.point == "BOTTOMRIGHT" and frame.x == -6 and frame.y == 6)
assert(frame.width == 72 and frame.height == 36)
addon.publishLive(ForeverPoolExport, { "gold" })
draw()
assert(not frame.visible)
addon.publishLive(ForeverPoolExport, { "travel", "presence" })
draw()
assert(frame.visible and frame.textures[1].r == 1 and frame.textures[2].r == 0 and frame.textures[49].b == 0.4)
local function readFrame()
    local message = {}
    for index = 49 + 18, 48 * 24 do
        local pixel = frame.textures[index]
        local hi, lo = math.floor(pixel.r * 15 + .5), math.floor(pixel.g * 15 + .5)
        if hi == 0 and lo == 0 then break end
        message[#message + 1] = string.char(hi * 16 + lo)
    end
    local sandbox = {}
    setfenv(assert(loadstring(table.concat(message))), sandbox)()
    return sandbox.ForeverPoolExport
end
assert(readFrame().presence.data.online[1] == "Fixture")
draw()
local points = readFrame().travel.data
assert(#points == 1 and points[1].mapId == 10 and points[1].x == 5000 and points[1].art == nil)
ForeverPoolExport.auction = { observedAtUnix = 100, data = { version = 2, packedTiers = {"3858/100/1/2/"} } }
addon.publishLive(ForeverPoolExport, { "auction", "presence" })
draw()
assert(readFrame().presence)
draw()
assert(readFrame().auction.data.packedTiers[1] == "3858/100/1/2/")
addon.publishLive(ForeverPoolExport, { "auction" })
draw()
assert(not frame.visible)
now = 122
draw()
assert(frame.visible and readFrame().auction.data.packedTiers[1] == "3858/100/1/2/")
addon.moveLiveRelay()
assert(frame.visible and frame.mouse)
frame.right, frame.bottom = 600, 74
frame.scripts.OnDragStop(frame)
assert(not frame.visible and not frame.mouse)
assert(ForeverPoolExport.liveRight == 276 and ForeverPoolExport.liveBottom == 148)
assert(frame.x == -138 and frame.y == 74)
addon.setLiveExport(false)
addon.setLiveExport(true)
assert(frame.x == -138 and frame.y == 74)
print("PASS compact relay placement and drag, guild priority, and lightweight travel")
