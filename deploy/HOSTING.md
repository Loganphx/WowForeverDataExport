# Host Stood In Fire on Render

The Blueprint uses a Render Starter web service and Basic-256mb PostgreSQL in Oregon, with 1 GB database storage. Render supplies an HTTPS onrender.com address. Its published estimate is about $13/month before storage and bandwidth. Confirm the total before deployment. [Render cost guide](https://render.com/articles/how-much-does-cloud-application-hosting-cost-for-small-businesses)

1. Extract ForeverPool-Render-Source.zip into a private Git repository and push it. Keep render.yaml at the repository root.
2. Run the roster helper with python deploy/roster.py add logan-phx. Repeat add with each unique member ID. The command creates private-roster.json and prints an individual token. Keep both private. The private roster is excluded from Git.
3. In Render, choose **New → Blueprint**, connect the repository, and paste the complete roster into the RosterJson secret prompt. Review the cost before applying. The database is restricted to the private network. [Render Blueprint setup](https://render.com/docs/infrastructure-as-code)
4. Once healthy, verify the HTTPS URL works and anonymous API requests are denied. Give each member the same URL and Windows guild ZIP. Send each token separately and privately. Use the included START HERE instructions to test Logan and one guildmate before broad rollout.

For later invites, use the same helper, update the RosterJson secret, and redeploy. Use rotate for a replacement token or remove to deactivate a member and hide their reports. Removal keeps stored history. Reuse a member ID only for the same person. The invite authenticates the sender. The character identity is self-reported.

The bundled Windows x64 sync engine needs no separate .NET 8 runtime. The companion stores your token using current-user Windows protection. Guild sync previews selected data before enabling, and a revoked category stays revoked when the app rescans.

Market is optional. The first version imports up to 1,200 recent Mastercraft listing records and looks up TSM minimum buyout and market value for up to 100 item IDs from bags, captured recipes and recent Mastercraft items. It leaves missing prices unknown. TSM accounting and auction actions are outside the guild dashboard flow.

This package provisions the API and database. The MCP adapter remains a separate local process.
