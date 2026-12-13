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
function methods:GetTop() return self.top end
function methods:GetBottom() return self.bottom end
function methods:GetRight() return self.right end
function methods:GetName() return nil end
function methods:GetNumPoints() return self.anchor and 1 or 0 end
function methods:GetPoint() return unpack(self.anchor or {}) end
function methods:EnableMouse(enabled) self.mouseEnabled = enabled end
function methods:IsObjectType(kind) return self.kind == kind end
function methods:GetChildren()
    local children = {}
    for _, frame in ipairs(frames) do if frame.parent == self then children[#children + 1] = frame end end
    return unpack(children)
end
function methods:Disable() self.disabled = true end
function methods:Enable() self.disabled = false end
local function widget() return setmetatable({}, { __index = methods }) end
methods.CreateTexture, methods.CreateFontString = widget, widget

function CreateFrame(kind, _, parent, template)
    local frame = widget()
    frame.kind, frame.parent, frame.shown = kind, parent, true
    frame.template = template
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
AuctionHouseFrame.bottom, AuctionHouseFrame.right = 100, 650
local buy = CreateFrame("Button", nil, AuctionHouseFrame)
buy.top, buy.right = 100, 280
AuctionHouseFrame.Tabs = { buy }
table.remove(deferred, 1)()
local toolbar, button = frames[4], frames[5]
assert(toolbar:GetParent() == AuctionHouseFrame and toolbar.anchor[2] == buy)
assert(button:GetParent() == toolbar and button.template == "PanelTabButtonTemplate" and button.text == "Forever Pool: Scan" and button.mouseEnabled)
local addonTabs = CreateFrame("Frame", nil, AuctionHouseFrame)
local otherTab = CreateFrame("Button", nil, addonTabs)
otherTab.top, otherTab.right = 100, 400
LibStub = { GetLibrary = function()
    return { DoesIDExist = function(_, id) return id == "TSM_AH_TAB" end, GetButton = function() return otherTab end }
end }
local unrelated = CreateFrame("Button", nil, AuctionHouseFrame)
unrelated.top, unrelated.right = 102, 490
unrelated:SetPoint("BOTTOMRIGHT", AuctionHouseFrame, "BOTTOMRIGHT")
table.remove(deferred, 1)()
assert(toolbar.anchor[2] == otherTab)
button:OnClick()
assert(clicks == 1 and not button.mouseEnabled and button.text == "Scanning...")
addon.auctionScanStatus = { phase = "complete", message = "Scan saved" }
addon.refreshPanel()
assert(button.mouseEnabled and button.text == "Forever Pool: Scan")
otherTab.right = 625
listener:OnEvent("AUCTION_HOUSE_SHOW")
table.remove(deferred, 1)()
assert(toolbar.anchor[2] == AuctionHouseFrame and toolbar.anchor[5] == -32)
table.remove(deferred, 1)()

AuctionHouseFrame.shown = false
assert(not toolbar:IsVisible())
AuctionFrame = CreateFrame("Frame")
listener:OnEvent("AUCTION_HOUSE_SHOW")
table.remove(deferred, 1)()
assert(toolbar:GetParent() == AuctionFrame and toolbar:IsVisible())
assert(#frames == 9)
print("PASS auction scan tab follows existing tabs, wraps crowded rows and shares scan progress")
