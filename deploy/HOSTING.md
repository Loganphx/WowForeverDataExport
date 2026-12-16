# Host Stood In Fire on Render

The Blueprint uses a Render Starter web service and Basic-256mb PostgreSQL in Oregon, with 1 GB database storage. Render supplies an HTTPS onrender.com address. Its published estimate is about $13/month before storage and bandwidth. Confirm the total before deployment. [Render cost guide](https://render.com/articles/how-much-does-cloud-application-hosting-cost-for-small-businesses)

1. Connect the Forever Pool GitHub repository and select `main` in Render. Keep `render.yaml` at the repository root.
2. Use `python deploy/roster.py add logan-phx` to create a bootstrap uploader, or set `RosterJson` to `{"members":[],"characters":[]}` to start with self-service tokens only. Keep any bootstrap roster file private.
3. In Render, choose **New → Blueprint** and supply `RosterJson` in the secret prompt. Review the cost before applying. The database is restricted to the private network. [Render Blueprint setup](https://render.com/docs/infrastructure-as-code)
4. Verify the HTTPS dashboard opens without a token. Request an upload token using a test character name and realm, then verify the companion can preview and sync selected categories. Give members the URL and Windows guild ZIP.

The Blueprint enables `PublicDashboardGuild` and `TokenRequestsGuild` for Stood In Fire. Public visitors can read the dashboard's shared guild roster, character progression, recipes and market data. Dashboard uploads require a token issued on request using a self-reported character name and realm. Tokens are hashed in PostgreSQL and shown once on issuance. Each token owns its own uploads. The submitted character name labels the token and does not verify an in-game identity. Members can revoke their shared categories from the companion. Remove `PublicDashboardGuild` from the service environment to require a token for dashboard reads.

The bundled Windows x64 sync engine needs no separate .NET 8 runtime. The companion stores your token using current-user Windows protection. Guild sync previews selected data before enabling, and a revoked category stays revoked when the app rescans.

Market is optional. The first version imports up to 1,200 recent Mastercraft listing records and looks up TSM minimum buyout and market value for up to 100 item IDs from bags, captured recipes and recent Mastercraft items. It leaves missing prices unknown. TSM accounting and auction actions are outside the guild dashboard flow.

This package provisions the API and database. The MCP adapter remains a separate local process.
