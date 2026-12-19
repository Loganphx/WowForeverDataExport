# Forever Pool

Forever Pool is a private, opt-in inventory and recipe lookup for WoW Forever. This first slice includes a manual capture addon and a fixture-backed search dashboard. The addon writes per-character SavedVariables. The dashboard reads only data explicitly shared with the authenticated API.

## Run the fixture slice

From the AddOns directory in PowerShell, use .NET 8 and Python 3:

```powershell
d

The command uses the system x64 .NET host. If launching ForeverPool.exe picks up a user-local .NET 9 or 10 installation and reports a missing .NET 8 framework, use this command from the ForeverPool folder. Both Microsoft.NETCore.App and Microsoft.AspNetCore.App 8.x must be installed for x64.

In a second terminal, from ForeverPool:

```powershell
python tests/acceptance.py --seed-only
```

Open http://127.0.0.1:5087/. Use guild `Stood In Fire` and the first fixture token in [roster.json](fixtures/roster.json). Search Materials for `Thorium Bars` or `12359`, then Crafters for `Warder`. Logan's bags contain 12 bars and Logan's observed bank contains zero. The guildmate's bank contains 8 bars and their bags are unknown. The guildmate knows the synthetic Warder recipe. The quantities, recipe and character IDs are synthetic.

Run `python tests/acceptance.py` against a fresh fixture instance for the full suite. It modifies grants and snapshots, including revoking and re-enabling the sample bank. Restart the in-memory instance before running the suite again or seeding for the dashboard.

### PostgreSQL

For a durable local run, use an empty PostgreSQL database with an application role that can create a table and read and write its rows. For example, with a running Docker engine, start a disposable PostgreSQL 16 container on loopback:

```powershell
docker run --name forever-pool-dev -e POSTGRES_USER=pool -e POSTGRES_PASSWORD=pool-local-dev -e POSTGRES_DB=pool -p 127.0.0.1:55432:5432 -d postgres:16
docker exec forever-pool-dev pg_isready -U pool -d pool
$env:ConnectionStrings__Pool = 'Host=127.0.0.1;Port=55432;Database=pool;Username=pool;Password=pool-local-dev'
Remove-Item Env:FixtureMemory -ErrorAction SilentlyContinue
& "$env:ProgramFiles\dotnet\dotnet.exe" run --project api --no-launch-profile -- --urls http://127.0.0.1:5087
```

Startup creates the table. Run the same acceptance script against the empty database. For a restart check, seed a separate empty database with `--seed-only`, restart the app with the same connection string, and repeat the dashboard queries. The public fixture tokens and example database password are for local testing. Real member tokens belong in a separate private roster file. Keep character IDs stable and never reassign a character ID to another owner in an existing database.

## Snapshot v1

The fixture JSON files show the API wire format. Every request under `/api/guilds/{guild}` uses an `Authorization: Bearer …` header. The server resolves guild membership and character ownership using its roster.

- Character identities are scoped to a guild and use a stable ID separate from name and realm labels. For real provisioning, use a namespace that includes the verified region/realm and player GUID. The fixture IDs are stand-ins.
- `GET /characters/{id}/sharing` returns the current generation and grants, relative to the guild API prefix. A character starts with all grants disabled.
- `PUT /characters/{id}/sharing/{category}` takes `{"enabled":true,"generation":0}` with the current generation. Each actual grant change advances the generation. Disabling a grant also removes its stored data. Enabling it again starts with unknown data.
- `PUT /characters/{id}/snapshot` takes a version, the grant generation as captured for that upload, and only the chosen sections. A queued retry must preserve that generation. A conflict means discard the obsolete queued request and check current grants before preparing any new payload.
- Each section has an ISO 8601 `observedAt` and `data`. Bags and bank accept item ID and positive quantity rows, gold accepts a nonnegative copper integer, and recipes accept a name with optional recipe ID, output item ID and reagent rows. Market accepts optional cached prices with their sources and timestamp precision.
- A missing section leaves storage untouched. An empty observed item array means known zero. A granted section with no observation means unknown. A disabled grant means not shared. Equal and older timestamps are ignored independently per section. The server sets `syncedAt` when it accepts a newer observation.
- `GET /materials?itemId=12359` and `GET /crafters?query=Warder` return per-character rows with access state and separate observation and sync times.

## First in-game smoke test

1. Launch the **Forever** client, select **US PvP**, and enable **Forever Pool** on Logan Phx. Log in with the bank and profession windows closed.
2. Record the bag IDs or positions, Thorium Bar stacks and copper-equivalent gold shown in the UI. Run `/fpool capture`, then `/reload`. Open the character's `WTF\Account\<account>\<realm>\<character>\SavedVariables\ForeverPool.lua` in a text editor. The file is data. Compare `guid`, name and realm, `bags.data` slot/quantity rows, and `gold.data`. With no earlier export and no bank visit, `bank` should be absent.
3. Open the character bank. Compare the main-bank and purchased bank-bag slots with the export after `/fpool capture` and `/reload`. Record the bank timestamp. Change a bag stack with the bank closed, wait at least one second, capture and reload again. Confirm the bags timestamp advances and the bank timestamp and rows match the previous export.
4. Open a learned profession window. Make sure the UI shows learned recipes, clear text and material filters and expand all headings. Locate the intended Warder recipe if known. Record the recipe name, linked output and reagent names/counts. Run `/fpool capture` with the window open, reload, and inspect `recipesByProfession`. Compare the full learned list for that window, including any legacy Craft window used by the character.
5. Repeat the bags-only capture with the profession window closed. Confirm the previous profession entry and timestamp match. If testing a second profession, capture it separately and confirm both entries remain.
6. Record the observed client build, which window/API path worked, and every missing or mismatched field. In particular, verify whether links provide reliable recipe IDs, output item IDs and reagent IDs and whether profession filters affect enumeration. Record unsupported fields as unknown. Stop before enabling real sync if a supposedly complete section is partial or misclassified.

The Lua path uses client API names found in installed addons. Actual client behavior, filtered recipe enumeration, and optional recipe IDs/links still need smoke verification. The manual export retains slot coordinates and individually timestamped profession captures. A future uploader needs to preserve that observation provenance when mapping to the API. SavedVariables write on reload or logout, and the exporter performs no network actions.

The fixture dashboard uses plain browser JavaScript served by ASP.NET Core. Recipe sync and crafting shortfall estimates are follow-up increments. Validate the in-game capture before enabling real sync.

## Automatic local capture and companion polling

After checking the manual capture against the client, run `/fpool auto on` once on the chosen character. The addon captures bags and gold once per minute and on logout, with bank capture while the character bank is open. Use `/fpool auto off` to stop it. Normal logout writes the file. Keeping the game session open can leave the file unchanged even when the addon captures a newer observation in memory. API and dashboard timestamps retain the observation time and the separate sync time.

The Windows .NET companion polls immediately, then once per minute. Each invocation selects one SavedVariables file, a verified player GUID, and explicit categories. Bags, bank and gold can be selected independently. Recipe captures remain local while per-profession coverage and timestamp handling are verified.

### Windows desktop app

Guild members can use **Download Windows companion** on the hosted dashboard. The separate x64 installer adds a Start menu shortcut and can start the companion at Windows sign-in. All categories are selected for a new profile. Members can change the selection and must preview and confirm it before the first upload. Existing profiles retain their saved selection. For a signed-in member with saved settings, the automatic launch opens in the tray. Build the installer on Windows with `companion/desktop/Build-Installer.ps1`.

Push a `companion-vX.Y.Z` tag to build and publish a new Windows installer as the latest GitHub release. Manually running **Windows companion release** builds and tests the installer without publishing. The dashboard links to the latest GitHub installer. WoW addon tags use `vX.Y.Z` and trigger the separate CurseForge workflow.

Double-click **Forever Pool Companion.exe** in [companion/desktop/bin/full-guild-roster](companion/desktop/bin/full-guild-roster). Keep the executable and its bundled files together. Use **Auto sync all** for local use without API or token setup.

1. Use the suggested WoW folder or browse to **World of Warcraft** or **_forever_**.
2. Select the categories to include once, then click **Auto sync all**. The app finds all Forever Pool SavedVariables exports and imports existing and new characters on its minute poll. Use **Open local dashboard** to view the data.
3. Minimize to keep sync running in the Windows notification area. The settings are remembered and the next launch resumes sync. **Stop sync** pauses it and disables automatic resume. After stopping, use **Revoke local data** to remove selected categories for the local characters the app has found. Reopening or rescanning does not restore revoked categories.

Local auto mode starts its own private dashboard on 127.0.0.1:5089 and stores data under the current Windows user's LocalAppData directory. It is separate from the authenticated guild API. Local capture happens automatically for characters with the addon enabled. For file-based sync, the first snapshot appears after WoW writes it on logout or reload. **/fpool auto off** disables local capture on that character.

### In-session local updates

With the live-snapshots Windows companion running **Auto sync all**, use **/fpool live on** once on the character. A compact data panel appears in the bottom-right of WoW while sending observations. Open **/fpool** and select **Move relay** to drag it into a gap near that corner. The position is saved on normal logout or UI reload. Use **/fpool live off** to stop it. Update the Windows companion before loading the moved relay.

While WoW is in the foreground, the companion reads the panel for selected Guild Presence and Travel observations. The other categories use SavedVariables. Bag, gold, gear, XP, reputation and quest events trigger local captures. Visit the bank and open a profession window to observe those sections. The recipe list reflects the recipes exposed by that window, including its filters. Market carries the Mastercraft and TSM observations the addon can already read. The character view refreshes automatically while idle. Search uses the latest observations each time you run it.

Only decoded fields go to the local API. SavedVariables provide the fallback when the game is minimized, another window is foreground, or a frame is missed. Hosted guild sync continues to use the saved exports and selected sharing categories.

For the separate authenticated mode, use the API address and access token controls in the same window.

Enter the API access token and click **Load characters**. Browse to your World of Warcraft folder or its _forever_ folder, or paste the path and click **Scan**. The app finds Forever Pool exports under WTF\Account, fills in the Player GUID, and selects a matching character when the match is unambiguous. If needed, choose from the **Saved character** and **Character** dropdowns. Restart an older API before using **Load characters**. Choose the categories to share, then click **Preview**, **Enable sharing**, and **Start sync**. Minimize to leave sync running in the Windows notification area. Use **Stop sync** to pause uploads, **Revoke sharing** to remove shared data, or close the window to exit. The app keeps the token in memory for the current session.

To test the desktop app with fixtures, start the fixture API with the current roster. In a test WoW folder, copy fixtures/savedvariables-sample.lua to _forever_\WTF\Account\Sample\US PvP\Logan-Phx\SavedVariables\ForeverPool.lua. Use guild **Stood In Fire** and the first token in fixtures/roster.json, then scan the test WoW folder.

To rebuild the executable from source, run companion/desktop/Build.ps1 from the ForeverPool folder. The commands below remain available for scripting.

From ForeverPool, start a fresh local fixture API, then in a separate PowerShell window run:

```powershell
$dotnet = "$env:ProgramFiles\dotnet\dotnet.exe"
$env:FOREVER_POOL_TOKEN = 'fixture-logan-public-token-001'
$sourceFile = (Resolve-Path fixtures/savedvariables-sample.lua).Path
$target = @('http://127.0.0.1:5087', 'Stood In Fire', 'us-pvp:sample-a', 'Player-fixture-a', $sourceFile)
& $dotnet run --project companion -- preview @target bags bank
& $dotnet run --project companion -- enable @target bags bank
& $dotnet run --project companion -- sync @target bags bank
```

The preview runs without contacting the API. `enable` shows it again before granting access and waits for you to type `SHARE`. `sync` requires existing grants. The companion uploads changed observations, retries temporary failures at the next poll, and stops if the API rejects the sharing generation. The fixture above lets you verify this flow with synthetic bags and bank.

For real use, start a local API with a private roster, a private uploader token, and the character's stable ID. Replace the fixture token, character ID, player GUID, and path with that character's values. The player GUID is in the export after normal logout. Select only the categories you want shared. Stop polling with **Ctrl+C**, or remove a previously shared category immediately with:

```powershell
& $dotnet run --project companion -- revoke @target bank
```

Stopping leaves previously shared observations visible. Revoking removes the specified category from guild search, and the previous sharing generation cannot upload it again.

If the companion returns HTTP 403, check the guild and character ID against the roster the API loaded. For the fixture, use `Stood In Fire`, `us-pvp:sample-a`, and Logan's fixture token together. The API reads the roster at startup. Restart it after a roster change. Restarting a fixture-memory API clears its uploads and grants, so run `enable` again before `sync`.


### Character inventory

Open the dashboard and choose a character to see Bags, Bank, and Gold. Older snapshots still appear as stacks if slot positions were not uploaded. New captures provide item names when available, container IDs, slots and capacity for containers with captured stacks. The bank keeps its previous observation until captured again while open. Guild search is still available below the inventory.

The bag, bank, and equipped item grids automatically request item IDs from Warcraft DB's Forever catalog to look up names and icon images. Counts, characters, balances and authorization stay with Forever Pool. If a lookup or image is unavailable, the inventory keeps the captured name or item ID.

### Character progress

Select XP, Professions, Equipment, Reputations, and Quests individually in the companion. Existing automatic sync settings stay in effect. Stop sync to change the category selection, then start it again. After a normal logout with the updated addon loaded, the next companion poll can pick up the new sections. Visit the bank while logged in to refresh the separate bank snapshot.

The report includes level and XP, rested XP when available, profession skill ranks, equipped item IDs, permanent enchantment IDs when readable, and effective armor, faction standings, and the active quest journal with ready-to-turn-in status and objectives where available. Recipes and quests previously turned in are outside this report. Collapsed sections or unavailable entries can leave the profession, faction, or quest list partial. The addon does not expand or change the player's UI.

For the client check, compare the XP bar and character sheet, professions, reputation list, and active quest log with the same character's dashboard after a normal logout. Use an expanded reputation list to verify standings hidden by collapsed headers. Check that older observations and unselected categories remain distinct. To exercise the synthetic report after building the desktop bundle, run python tests/report_acceptance.py from the ForeverPool folder.

## Read-only MCP server

The MCP adapter reads the same API as the dashboard.

| Tool | Arguments | Result |
| --- | --- | --- |
| list_characters | None | Characters and stable IDs in the configured guild |
| find_material | itemId | Shared bag and bank quantities, section status, and timestamps |
| find_crafter | query | Learned recipe matches by name or recipe ID |
| get_inventory | characterId | Shared bags, bank, gold, XP, professions, equipped items and armor, reputations, and active quests |
| get_auction_price | itemId, optional market | Shared price observations, their source, market, and age when known |

Use an item ID such as 12359 for Thorium Bar. Use the ID returned by list_characters for inventory.

### Local companion

Start **Auto sync all** in the Windows companion first. The MCP server defaults to the existing local API at http://127.0.0.1:5089/ and the guild **Stood In Fire**. The default needs no token. From ForeverPool, build and run the adapter:

    $dotnet = "$env:ProgramFiles\dotnet\dotnet.exe"
    & $dotnet publish mcp/ForeverPool.Mcp.csproj -c Release -o mcp/bin/publish
    & $dotnet mcp/bin/publish/ForeverPool.Mcp.dll --http

The Streamable HTTP MCP endpoint is **http://127.0.0.1:5090/mcp**. It listens on loopback. For a local client supporting stdio, configure the system dotnet executable as the command and the absolute path to ForeverPool.Mcp.dll as its only argument. The client launches the process. Leave out --http for stdio.

### Private guild API

Set FOREVER_POOL_MCP_API to the HTTPS origin of the private API, FOREVER_POOL_MCP_GUILD to the guild name, and FOREVER_POOL_MCP_READER_TOKEN to a dedicated read-only member token. Local fixture tests can use HTTP on 127.0.0.1. Put a corresponding member entry in the server's private roster with readOnly set to true.

    {"guild":"Stood In Fire","id":"mcp-reader","token":"<separately generated token>","readOnly":true}

The API confirms that credential before serving adapter reads and blocks its mutation requests. Restart a private API running an older build before using the adapter. Keep the token in the process environment or the MCP client's secret store. The API origin, guild and credential come from server configuration. MCP tools cannot select another guild or download SavedVariables directly.

### Verify locally

    $dotnet = "$env:ProgramFiles\dotnet\dotnet.exe"
    & $dotnet build api -o api/obj/mcp-check
    & $dotnet build mcp
    python tests/mcp_acceptance.py

The test starts disposable local services on ports 5090, 5112 and 5113 and uses synthetic data.

### Hosted MCP for ChatGPT

The public Render dashboard serves Streamable HTTP at `https://stood-in-fire-pool.onrender.com/mcp`. In a ChatGPT workspace that allows custom MCP servers, open **Plugins → Add custom MCP server**. Use **Forever Pool** for the name, the endpoint above for the URL, and **No authentication**. The hosted adapter only reads the configured public guild API. It offers auction quotes, listing depth, price history, market alerts, crafting opportunities, learned recipe search, pooled loot, and guild online and roster counts. The private and local adapters above are configured separately.

`get_guild_members_online` returns names, the count at observation, and a stale flag after three minutes. `get_total_guild_members` counts the latest complete shared roster, including offline characters. Both tools can filter by realm. Without a realm filter, each uses the newest applicable report. Counts are unknown when the required report is unavailable.

The hosted MCP also exposes `get_guild_roster`, `get_guild_activity`, `list_characters`, `get_character_progression`, `get_character_appearance`, `get_gear_candidates`, `list_auction_items`, `find_crafters_by_output`, `get_crafting_estimate`, and `list_loot_names`. Character progression is limited to publicly shared XP, professions, recipes and quests. Private bag, bank, gold, equipment and travel reports require separate access and are unavailable through this public connection.

The server answers requests from the client. It does not run background scans or send notifications. Choose the app in a chat or agent that supports custom MCP tools and ask for the current US PvP market alerts. Empty results mean the guild has not shared observations that meet the filter or alert requirements.

Hover over, focus, or tap an item slot for the stack, location, and available Warcraft DB details. Escape or a click outside dismisses the tooltip.


## Guild hosting and Market

The [hosting guide](deploy/HOSTING.md) covers Render, public dashboard access, and the Windows guild package. Reporters choose their WoW folder and review which character data to share. The companion requests and saves an upload token after they confirm.

Market is a separate checkbox. In **Auction prices**, select a shared item from the dropdown. The **Listings** view has a separate dropdown for items included in Forever Pool scans. When a name is unavailable, the dropdown displays the item ID. Market results include Mastercraft's saved listings with original timestamps and TSM's cached minimum buyouts and market averages. TSM quote age is unknown. Coverage includes recent Mastercraft records and a limited set of TSM queries, so a missing quote does not indicate item availability. The import never starts an auction scan or writes to the auction house.

The dashboard opens on **Gear and progression**. It shows Blizzard's public Armory render for the selected character beside the equipped gear report. The render follows Blizzard's own refresh schedule. The gear report shows its separate observation and sync times. The server looks up the configured Armory region (`ArmoryRegion`, default `us`).

Select one of your characters with shared equipment, pick a worn slot and choose a stat to improve. **Find upgrades for this slot** checks up to 36 recently quoted item IDs and 24 learned recipe outputs against the equipped item's base stats. Open a suggestion or enter an item ID to see base armor and primary stat changes, known level requirements, shared price quotes and any matching learned recipe. Its item details come from Warcraft DB. The shortlist uses the selected stat and the observed level. Verify class, weapon skill, special effects and other requirements in game. Guildmate pages show level and XP, professions, learned recipes and active quests.

Use **Auction price history** to look up an item by name or ID, or click **History** next to a quote. The chart keeps markets, sources and quote types separate. It shows only reported samples, including the current snapshot already on the API. Repeated Mastercraft observations collapse to one point. Distinct cached TSM values are sampled once per UTC export day, with the underlying price age labeled unknown. The API keeps up to 12,000 historical samples per reporting character and returns up to 2,000 per search. Revoking market sharing removes that character's contributed samples. Earlier overwritten snapshots cannot be recovered.

### Guild presence

The **Presence** export also includes the full observed guild roster, including offline characters. The dashboard shows each character's name, level, class, and status at the roster check. Unavailable level or class values are shown as unknown. Existing presence-only snapshots still show online names and activity until an updated addon shares a full roster.

The addon reads the in-game guild roster while a reporting character is logged in. **Activity → Guild online** shows the last observed online count and latest change. Hover over that row for names. Click **Turn live on** in the Forever Pool panel to sync **Presence** and, when selected, **Travel** while WoW is in the foreground. The companion recognizes hosted characters from SavedVariables. The dashboard checks for roster changes every 10 seconds while visible. It shows the last observed and synced times and the previous 24 hours of observed logons and logoffs. It uses the first roster as a baseline and skips transitions across incomplete rosters or gaps. SavedVariables provide the other categories after reload or normal logout.

### Forever Pool auction scans

Opening the auction house starts a full scan when automatic capture and auto scan are enabled and the 15-minute cooldown has elapsed. The **Forever Pool: Scan** button or the Forever Pool panel can request a full scan manually. Use **Auto scan on/off** in the panel to change automatic scanning. `/fpool scan 3858 3860 12359` still supports a targeted scan of up to 12 item IDs. The addon records every readable buyout price, stack size and listing count from the client's replicated response, with item-link variants where available. Full scans use native lossless DEFLATE compression in bounded 256 KiB blocks. Every readable price tier is retained, including scans exceeding the former 60,000-tier or 1 MB limits. The client still checks the reported row count and marks unreadable rows or unsupported item IDs partial. The addon keeps the latest three completed scans in SavedVariables; the companion uploads these in chronological order. With live relay enabled, the companion can also receive the full scan in-session while WoW is in the foreground. Shared presence and travel are prioritized during long transfers. The relay verifies each page and accumulates received pages over repeated transmissions, so a brief obstruction or focus change does not discard the entire scan. The companion logs receiving progress and reports the upload result. **Auction** sharing must be selected. Third-party **Market** quotes remain separate.

The scanner waits for the replicated response to settle and checks the replicated row count for up to 45 seconds, including when the client does not deliver an update event. An unchanged cached buffer alone cannot produce a new scan. The addon can also observe a replicated request from another addon via a secure hook while automatic scanning is enabled. Mastercraft and TSM are optional.

Hover over an item in-game to see **Forever Pool** auction values: the observed lowest and highest unit buyout, available units and listings, observation age, and the median observed low across prior scans in the same market. Unit prices are rounded up to whole copper. The tooltip combines item-link variants and labels partial observations. It uses the account's local first-party scan summaries (up to 12 observations and 100,000 item summaries), including recoverable scans from the character's existing SavedVariables. Missing observations are displayed as unknown. The tooltip works offline with Mastercraft and TSM disabled. The dashboard independently retains uploaded first-party history from sharing characters.

In **Forever Pool auction scans**, select a market and observation. Compare whole-stack buyout totals and observed price tiers, then enter the number of units to price. The estimate takes the lowest unit-price stacks first, can buy extra units to finish a whole stack, and reports units without a price. The scan history shows the price range and units observed per variant. Its scope is the response for the selected IDs. Unreadable rows or truncated tiers are marked partial. A missing item is shown as unobserved. Prices are listing observations. The API retains up to 24 scans per reporting character and rejects replayed exports from before a revocation.

In a gear comparison, select **Estimate reagent cost** when there is a learned recipe. This prices the full reagent list using the latest scan for each input in the selected market. Partial scans, observation timestamps, missing quantities and ambiguous variants stay visible. To estimate a smaller purchase for a reagent you already have, open its scan estimate and enter the remaining quantity.

Open **Market opportunities** and choose a market. Price alerts compare the latest complete observation from the last 24 hours against the median of at least three earlier hourly lows within seven days for the same item variant. The page flags moves of 20% or more and shows the units observed at alert prices. An item without a recent usable scan or enough history has no alert.

Choose a character with shared recipes to rank their estimated crafting profit per craft. In **Listings and inputs**, copy the scan command to scan the output and reagents at the same auction house. The model uses the lowest output asking price, buys reagent stacks in order of unit price, and subtracts the modeled auction cut. Set the units per craft and auction cut to match the craft and market. The initial assumptions are one unit and a 5% cut. Deposits are excluded. Missing, stale, partial, or ambiguous input and output prices are shown in **Listings and inputs** and leave the recipe unranked.

#### First auction scan in-game smoke test

1. Log into Forever **US PvP** as Logan Phx, open the auction house and browse **Mithril Ore**. Write down buyout price and size for two visible stacks.
2. Verify a scan starts automatically when the auction house opens. The status below the tab shows when it is waiting and how many rows it has processed. Keep the auction house open until the scan reports completion, then verify the Forever Pool panel's Activity tab shows the scan. With live relay enabled, stay in WoW until the companion reports a live auction upload. Log out normally or reload once to verify the SavedVariables fallback.
3. Open the updated companion with **Auction** selected and use local sync. Open **Forever Pool auction scans**, select **Mithril Ore**, set **Units to buy** to `40`, and compare the listed prices and sizes against the game. Confirm market context, observed and synced times, any missing units, and the estimate's whole-stack total. Verify multiple item IDs beyond the default targeted list.
4. After the cooldown, repeat a scan and confirm both observations remain available. If an attempt is interrupted or produces no response, confirm the previous observation remains available.
5. Open your crafting window and capture the actual Warder recipe. Compare the Warder item against the equipped slot, then select **Estimate reagent cost**. Record any unreadable variant, missing input or inconsistent quantity in the client test notes.
6. Disable Mastercraft and TradeSkillMaster in WoW's addon list and reload. Hover over a previously scanned item in your bags and link it in chat to verify the Forever Pool tooltip on both item tooltips. Compare its lowest unit buyout and observation age with the latest own scan, then check the typical low after at least two observations. Hover over an unobserved item to confirm it has no price.

### Sync timing diagnostics

The companion displays timing and payload-size traces for disk discovery, SavedVariables parsing, Mastercraft cache parsing, section transformation, live relay transfer and parsing, dashboard requests, and snapshot serialization/upload. The server returns validation and storage timings in `Server-Timing` when it processes a snapshot. The Windows desktop companion writes these diagnostics to `%LOCALAPPDATA%\ForeverPool\sync-trace.log` and bounds the log to roughly 1 MB. The log records durations, counts, payload sizes, and HTTP statuses without tokens or snapshot contents. The in-game scan reports elapsed time and row, item, and tier counts. Compare the phase timings before attributing a slowdown to network, game export, or storage.

Before enabling guild sync, the Windows companion displays a compact character and category summary with observation timestamps. Choose **View full export** in the confirmation dialog to inspect the complete locally generated payload. The temporary preview file is removed after confirmation or cancellation when it is available for deletion. The preview records parsing, transformation and serialization timings in the local diagnostics log.

### Travel map

Local travel is on by default. The addon records a waypoint about once a minute and on zone changes, with map ID and coordinates to two decimal places when available. The live relay sends recent waypoints without map artwork. The API merges new points into previous observations and returns up to 1,001 points from the past seven days. In **Characters**, the reporting member can see their character's Location card using their upload token. WoW writes the full local trail on normal logout or reload.

Map art uses the Forever client's tile IDs and the same public Warcraft DB image service as item icons. The browser requests tile IDs only. A coordinate grid remains available when art cannot load. **Share exact travel with guild** is preselected for a new companion profile. Uncheck it before confirming guild sync to keep new waypoints local. Use **/fpool travel off** to stop taking new points, or select exact travel and revoke the category to remove the previously synced trail.

New captures include the explored map tiles and available landmarks for the captured zone. Older zones get these layers the next time that character visits and captures them.

## In-game panel

Type /fpool in WoW to open the character snapshot panel. Inventory, Progress, and Activity show the latest observation for each locally captured section. Use Capture now to take a snapshot, or Pause auto capture and Resume auto capture to change automatic collection for this character. Bank and recipe data still depend on opening the corresponding game window. Press Escape or use the close button to dismiss the panel. Guild sharing is managed in the companion.

Select **Drop tables** in the in-game panel to search your character's loot history by mob name or NPC ID. The tracker counts creature kills credited to you or your active pet and records items when the loot window links them to those corpses. Kills whose loot could not be read stay in the kill count without adding a zero to the drop-rate sample.

Select **Loot** in the Windows companion and confirm the preview to contribute these counts. The companion uploads the saved table after a normal logout or UI reload. In the dashboard’s **Drop tables** view, pick **Mob** or **Item**, then choose an observed name. An item selection shows which mobs dropped it and the observed rate for each mob. A public dashboard shows aggregate counts without listing the contributors. Revoking **Loot** removes your contribution.

## CurseForge addon releases

GitHub Actions packages the addon on pushes to main, version tag pushes, and manual runs. The workflow attaches an addon-only ZIP to each run. Only a pushed version tag also uploads to CurseForge.

1. Create or open the Forever Pool project in the CurseForge author dashboard and copy its numeric project ID.
2. In the GitHub repository's **Settings → Secrets and variables → Actions**, create a repository variable named CURSEFORGE_PROJECT_ID with that ID. Create an author upload token in [the CurseForge author dashboard](https://authors.curseforge.com/) and save it as the GitHub Actions secret CURSEFORGE_API_TOKEN.
3. Set the version in ForeverPool.toc, commit and push the source, then create and push the matching tag. For example:

       git tag v0.3.2
       git push origin v0.3.2

4. Check the workflow run for the CurseForge file ID. Check the CurseForge project for its review and release status.

The workflow resolves the supported WoW patch from the TOC interface number using the CurseForge game-version API. If more than one version ID matches, set the repository variable CURSEFORGE_GAME_VERSION_ID to the correct ID from CurseForge. The ZIP contains only ForeverPool.toc and its Lua files under the ForeverPool folder. [CurseForge upload documentation](https://support.curseforge.com/support/solutions/articles/9000197321-curseforge-upload-api)

### Automated tests

The Tests workflow runs on pushes to main and on pull requests. It builds the API, companion engine, and MCP adapter, checks addon and dashboard syntax, and runs the acceptance suites against synthetic data. The guild suite uses an isolated PostgreSQL service and checks that data and revocation survive an API restart.

Run the acceptance suites locally from the ForeverPool folder with Python and the .NET 8 SDK.

    python tests/run_ci.py

For the PostgreSQL restart check, set FOREVER_POOL_TEST_POSTGRES to a connection string for an empty disposable test database. Without that setting, the local runner uses in-memory storage for guild tests.
