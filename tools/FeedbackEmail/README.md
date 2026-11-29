# Free bug-report email endpoint

This Google Apps Script web app sends bug reports through the Google account that deploys it. It has no Resend API key or other secret in the game. The endpoint sends only to the `FEEDBACK_EMAIL` script property, checks that the game's configured recipient matches, and caps delivery at 100 reports per rolling 24 hours to match the consumer MailApp quota. Each reported player ID can submit up to five reports per rolling 24 hours; its count is retained until 30 days after its last report. Other email sent from the same Google account also uses that quota.

## Setup

1. Revoke any Resend API key that was pasted into chat. This endpoint does not use Resend.
2. Create a Google Apps Script project at [script.google.com](https://script.google.com/).
3. Replace the starter code with `Code.gs` from this folder.
4. In **Project Settings > Script Properties**, add `FEEDBACK_EMAIL` with the exact address set in the game's **Project > Player Settings > Feedback Email**.
5. Deploy as a **Web app**, choose **Execute as me**, and allow access to **Anyone**. Google will prompt you to authorize email sending from your account.
6. Copy the deployed `/exec` URL into **Project > Player Settings > Feedback Endpoint**, then save the project.

The bug-report page accepts an optional contact email. When provided, the report email includes it and sets it as the reply-to address. Without an email, the report omits both. Reports still include the player ID. Steam players use their Steam ID; non-Steam players get a stable anonymous ID stored in local application data. Players can drag up to two `.txt`, `.log`, `.png`, `.jpg`, or `.jpeg` files onto the game window, with a limit of 12.5 MB per file and 25 MB combined. This matches Apps Script's documented 25 MB total attachment limit per message. If the game has no endpoint configured, it opens a draft instead; selected files must then be attached manually.

The endpoint is public and cannot verify that a submitted Steam ID belongs to the sender. Per-player rate limits and `BLOCKED_REPORTER_IDS` are therefore best-effort controls, not account security; a modified client can spoof IDs. To block IDs manually, add their exact `steam:<id>` or `install:<guid>` values to the optional `BLOCKED_REPORTER_IDS` script property, separated by commas or spaces. Do not add a client-side secret. If the Feedback Email changes, update the `FEEDBACK_EMAIL` script property too.

The game sends a report only when the player presses Submit. The global 100-report rolling cap remains in place regardless of player ID, and the per-player state is pruned after 30 days.
