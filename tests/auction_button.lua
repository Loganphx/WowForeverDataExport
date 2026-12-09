-- Run from the addon root with Lua 5.1 and simulated auction frames.
local addon = {}
local function noop() end
local frames, deferred = {}, {}
local methods = { SetSize = noop, SetClampedToScreen = noop, ClearAllPoints = noop,
    SetAllPoints = noop, SetColorTexture = noop, SetTextColor = noop, SetJustifyH = noop,
    SetHighlightTexture = noop }
function methods:SetScript(event, handler) self[event] = handler end
function methods:RegisterEvent(event) self.event = event end
function methods:SetPoint(...) self.anchor = { ... } end
function methods:SetText(text) self.text = text end
function methods:IsShown() return self.shown end
function methods:IsVisible() return self.shown and (not self.parent or self.parent:IsVisible()) end
function methods:GetParent() return self.parent end
function methods:SetParent(parent) self.parent = parent end
function methods:Disable() self.disabled = true end
function methods:Enable() self.disabled = false end
local function widget() return setmetatable({}, { __index = methods }) end
methods.CreateTexture, methods.CreateFontString = widget, widget

function CreateFrame(kind, _, parent)
    local frame = widget()
    frame.kind, frame.parent, frame.shown = kind, parent, true
    frames[#frames + 1] = frame
    return frame
end
C_Timer = { After = function(_, callback) deferred[#deferred + 1] = callback end }
local clicks = 0
SlashCmdList = { FOREVERPOOL = function(command)
    assert(command == "scan")
    clicks = clicks + 1
    addon.auctionScanStatus = { phase = "waiting", message = "Waiting for test listings" }
end }

assert(loadfile("Panel.lua"))("ForeverPool", addon)
local listener = frames[1]
assert(listener.event == "AUCTION_HOUSE_SHOW")
listener:OnEvent("AUCTION_HOUSE_SHOW")
assert(#frames == 1)
AuctionHouseFrame = CreateFrame("Frame")
table.remove(deferred, 1)()
local toolbar, button = frames[3], frames[4]
assert(toolbar:GetParent() == AuctionHouseFrame and toolbar.anchor[3] == "TOPLEFT")
assert(button:GetParent() == toolbar and button.caption.text == "Forever Pool: Scan" and not button.disabled)
button:OnClick()
assert(clicks == 1 and button.disabled and button.caption.text == "Scanning...")
addon.auctionScanStatus = { phase = "complete", message = "Scan saved" }
addon.refreshPanel()
assert(not button.disabled and button.caption.text == "Forever Pool: Scan")

AuctionHouseFrame.shown = false
assert(not toolbar:IsVisible())
AuctionFrame = CreateFrame("Frame")
listener:OnEvent("AUCTION_HOUSE_SHOW")
table.remove(deferred, 1)()
assert(toolbar:GetParent() == AuctionFrame and toolbar:IsVisible())
assert(#frames == 5)
print("PASS auction window button attaches, shares scan progress and survives reopening without duplication")
