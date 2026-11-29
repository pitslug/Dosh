# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- **owner** Bill paid on time inside its month: Needed for the rest of that month still subtracts the carry the payment just spent (rates paid 15 Feb with 950.00 carried in shows 27.15). Nobody ends up underfunded, but the figure depends on whether you paid or allocated first. `src/Engine/Needs/Need.cs`, `docs/SPEC.md` 2.2.
- **owner** With `OIDC_AUTO_CREATE=false` there is no way to add a second single-sign-on user: an admin cannot know someone's subject id in advance. Needs a "link on next sign-in" invitation. Until then, turn auto-create on and restrict the client at the provider. `src/Api/Auth`.
- An admin resetting a user's password does not end that user's existing sessions. `src/Api/Auth`.
- The last-enabled-admin rule is not race-proof: two admins demoting each other at the same instant could both succeed. `src/Api/Auth`.
- A past month's Needed is recomputed with today's paid-through date; the API should pass it as it stood at that month's end. `src/Engine/Needs/Need.cs:132`.
- Funded ahead, week 0 starts on Monday and includes days already gone, so it understates slightly (the safe direction). `src/Engine/Needs/FundedAhead.cs:50`.
- Funded ahead treats mid-month leftover of a monthly need as free for the rest of the month, which can overstate. `src/Engine/Needs/Need.cs:92`.
