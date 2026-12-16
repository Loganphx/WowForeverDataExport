ForeverPoolExport = {
    ["version"] = 1,
    ["guid"] = "Player-fixture-guild",
    ["name"] = "Fixture Guild Reporter",
    ["realm"] = "US PvP",
    ["presence"] = { ["observedAtUnix"] = 1735819200, ["data"] = {
        ["guild"] = "Stood In Fire", ["realm"] = "US PvP", ["online"] = { "Friend-Realm" },
        ["members"] = {
            { ["name"] = "Friend-Realm", ["level"] = 60, ["class"] = "Paladin", ["online"] = true },
            { ["name"] = "Other-Realm", ["level"] = 31, ["class"] = "Hunter", ["online"] = false },
        },
        ["changes"] = { { ["name"] = "Friend-Realm", ["at"] = 1735819190, ["online"] = true } }
    }},
    ["auction"] = { ["observedAtUnix"] = 1735819200, ["data"] = {
        ["version"] = 1, ["market"] = "US PvP / Region 1 / Alliance", ["startedAtUnix"] = 1735819190,
        ["partial"] = false, ["rowsReported"] = 135, ["rowsRead"] = 135,
        ["requestedItems"] = { 3858, 3860, 12359 }, ["tiers"] = {
            { ["itemId"] = 3858, ["stackCopper"] = 3500, ["stackSize"] = 20, ["listingCount"] = 1 },
            { ["itemId"] = 3858, ["stackCopper"] = 1000, ["stackSize"] = 5, ["listingCount"] = 4 },
            { ["itemId"] = 3860, ["variant"] = "item:3860:0:1", ["stackCopper"] = 300, ["stackSize"] = 1, ["listingCount"] = 2 },
            { ["itemId"] = 3860, ["variant"] = "item:3860:0:2", ["stackCopper"] = 600, ["stackSize"] = 1, ["listingCount"] = 2 },
        }
    }},
    ["auctionBacklog"] = { { ["observedAtUnix"] = 1735815600, ["data"] = {
        ["version"] = 1, ["market"] = "US PvP / Region 1 / Alliance", ["startedAtUnix"] = 1735815590,
        ["partial"] = true, ["rowsReported"] = 100, ["rowsRead"] = 90,
        ["requestedItems"] = { 3858 }, ["tiers"] = {
            { ["itemId"] = 3858, ["stackCopper"] = 2000, ["stackSize"] = 20, ["listingCount"] = 1 },
        }
    }} },
    ["bags"] = { ["observedAtUnix"] = 1735819200, ["data"] = {
        { ["itemId"] = 12359, ["quantity"] = 12, ["name"] = "Thorium Bar", ["bag"] = 0, ["slot"] = 4 },
    }},
    ["market"] = { ["observedAtUnix"] = 1735819200, ["data"] = {
        { ["itemId"] = 12359, ["copper"] = 4200, ["market"] = "us-pvp-Alliance",
          ["source"] = "Mastercraft", ["kind"] = "lowest-listing", ["priceObservedAtUnix"] = 1735815600 },
        { ["itemId"] = 12359, ["copper"] = 4000, ["market"] = "TSM realm: US PvP",
          ["source"] = "TSM", ["kind"] = "lowest-listing" },
        { ["itemId"] = 12359, ["copper"] = 5100, ["market"] = "TSM realm: US PvP",
          ["source"] = "TSM", ["kind"] = "market-average" },
    }},
}
