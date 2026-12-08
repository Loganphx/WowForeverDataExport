# Test Code Instructions

These rules supplement the root AGENTS.md for work under tests/.

- For behavior changes, add or update the smallest useful test first when feasible. Confirm that its failure comes from the target behavior before implementing the fix. Rerun the relevant check after the fix.
- Name checks after their conditions and expected outcomes. Keep setup, the action, and assertions legible. Assert externally observable data or behavior.
- Use synthetic SavedVariables and tokens. Isolate temporary files, ports, and stores and clean them up. Keep cases independent so execution order does not alter the result.
- Cover relevant boundaries such as absent or malformed exports, stale observations, opt-in and revocation, guild isolation, and unavailable market data. Cover network, database, or game behavior at the appropriate integration level when plain logic tests cannot establish it.
- Avoid fixed delays when polling for an expected state can make a check faster and more reliable. Apply a clear timeout to asynchronous checks.
- State what actually ran and what was mocked. A successful build confirms compilation. Use the game, database, or transport in a focused check when its behavior is material to the result.
