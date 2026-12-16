# Changelog

All notable changes to QATrack are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.30.0] - 2026-12-16

### Added
- **Two product boards: ProveOut/CallOut and ReadOut.** Every card belongs to one product, and the board shows one product at a time. A bar under the header says which board you are on, in that product's colour (teal for ProveOut/CallOut, amber for ReadOut), and switches between them. The browser tab reads "QATrack · ReadOut", the board remembers the last product you looked at, and a link can name one: `/?product=readout`.
- **New cards go to the product you are looking at.** The card dialog has a **Product** field (the product also shows in its colour next to the title). Changing it moves the card to the other board; the bar then says where it went, with a **Go to ReadOut** button.
- **Nothing on the other board is missed.** The other product's tab shows how many of its cards have an AI reply nobody has read. Going to a case number from the other product opens it and switches to that board, and says so.
- Search, the filters, the column counts and the **unread** / **waiting for AI** buttons all count the product shown. Columns, WIP limits and tags are shared.
- A **ReadOut** program, so in-app reports from ReadOut land on the ReadOut board.
- API: every work item has `product`. `GET /api/v1/products` lists the products and their programs. `GET /api/v1/workitems`, `/api/v1/board` and `/api/v1/events` take `?product=` (a product name or one of its programs, e.g. `ReadOut` or `ProveOut`); an unknown product is a 400 naming the valid ones. `product` on create picks the product (default ProveOut/CallOut), and `product` on PATCH moves a card. Webhook and event bodies include `workItem.product`. Agents are told in `GET /api/v1/meta` to work only on their own product.

### Changed
- Every existing card, event and program is ProveOut/CallOut. The database change only adds columns and a table; nothing is rebuilt or removed.

## [1.29.0] - 2026-12-02

### Added
- **Webhook.** The board can tell an agent about every change as it happens: a card created, moved, edited or reordered, a comment added, edited or deleted, a file attached or removed. QATrack POSTs a small signed JSON message to one `https://` address: the event id and type, the time, the card's id, title and state, and who did it (a person, an agent key or an in-app report), so an agent can skip its own changes. Messages are signed with HMAC-SHA256 over the timestamp and body (`X-QATrack-Signature`, `X-QATrack-Timestamp`). A message that doesn't get a 2xx answer is tried again after 10 s, 30 s, 1 min, 5 min, then every 15 min, in order. See [docs/webhooks.md](docs/webhooks.md).
- **Settings screen**, from the new **Settings** link in the top bar. Only the admin password unlocks it (for 30 minutes). It has the receiver's address and an on/off switch, a signing secret that QATrack makes and shows once (with **Copy**; **New secret…** replaces it), **Send test**, and the recent deliveries with each answer or error.
- **Admin password**, set on the server with `sudo qatrack-admin set-admin-password`. It must differ from the board password; `sudo qatrack-admin keys` shows whether it is set.
- API: `GET /api/v1/events?after=<id>` lists every change, oldest first, kept 30 days, so an agent can catch up on anything it missed while its receiver was off.

## [1.28.1] - 2026-11-18

### Changed
- **The filter bar fits on one line again.** The **Discussion** dropdown is gone: the **💬 unread** and **waiting for AI** buttons already set that filter. Click one to show only those cards, and click it again (or **Clear filters**) to show everything. A button you're filtering by stays visible even when its count drops to 0, so you can turn it off where you turned it on.
- On a narrow screen, **Your name** and **+ New work item** now wrap to the next line together, on the right, instead of the button wrapping alone.

## [1.28.0] - 2026-11-18

### Added
- **Without tag filter.** Next to **Tag** in the filter bar, **Without tag** shows every card that doesn't have the tag you pick, including cards with no tags. It combines with the other filters, e.g. Tag "ui" + Without tag "later" shows the ui cards that aren't parked for later. **Clear filters** resets it.
- API: agents can use the same filter, `withoutTag`, on `GET /api/v1/workitems` and `GET /api/v1/board`.

## [1.27.0] - 2026-10-29

### Added
- **Delete your comments.** Comments posted under your board name have a **Delete** button next to **Edit** (AI comments never do). It asks first ("Delete this comment for good?", with **Keep it** selected), then removes the comment completely: its text, its earlier edited versions, and any picture in it that nothing else on the board uses. No trace is left in the history. A comment posted together with a move keeps the move; only the comment goes.
- The card's comment count and "Waiting for AI" status are worked out again from the comments left, so deleting a question you asked takes the card off the agent's list.
- Open search results refresh when a case changes, so a deleted comment drops out of them.
- API: agents are told (in GET /api/v1/meta) that people can delete their own comments, and not to act on a comment that has gone.

## [1.26.0] - 2026-10-29

### Added
- **Search.** A search box in the top bar finds cases by their **title**, **description** and **comments** as you type. Every word you type must appear somewhere in the case; put words in "double quotes" to find them together. Words match from the start of a word ("time" finds "timeout", "out" doesn't find "checkout"). Closed cases are included, so you can check whether something was already written up.
- **Highlighted where it was found.** Each word is marked in a colour per place: **yellow** in a title, **blue** in a description, **green** in a comment. The results list shows the matching part of the description and each matching comment, with who wrote it ("You", or 🤖 and the agent's name) and when. On the board, the cases found are outlined and the word is highlighted in their titles. In an opened case, the word is highlighted in the description and the comments.
- **Open at the comment.** Clicking a comment in the results opens the case scrolled to that comment.
- Keyboard: **/** jumps to the search box; Down arrow moves into the results, Enter opens; Escape closes the list, and a second Escape clears the search.

## [1.25.2] - 2026-10-23

### Fixed
- **The board could stay on "Loading board…" for a long time.** Since 1.23.0 the board checks for changes every 10 seconds, and each check replaced the one before it. When answers took longer than that (a slow connection, a Cloudflare hiccup), every answer was thrown away and nothing was shown until the connection sped up. Now a check waits for the one still on its way, and a request that takes over 20 seconds is given up with a message ("taking too long… will try again by itself") and tried again.
- **An error drawing the board was hidden.** If the board failed to draw, the error showed briefly and the next check cleared it as "nothing changed", leaving "Loading board…" with no message. Now the error stays visible and the board is drawn again on the next check.

## [1.25.1] - 2026-10-22

### Fixed
- **Save changes no longer throws away a comment you typed but didn't send.** If you write a comment and then click **Save changes** instead of **Add comment**, the comment is now saved along with your other changes, in one history entry. If you also picked **Then: Move to …**, the card moves too, just as the comment button would have done. If you're in the middle of editing an earlier comment, Save changes asks you to save or cancel that edit first instead of losing it.

## [1.25.0] - 2026-10-22

### Removed
- **Program is gone from the board.** The programs now share one code base, so the card dialog no longer has a Program dropdown, cards no longer show the program, and the filter bar no longer has a Program filter. Nothing is deleted: existing cards keep their program in the database, the API still accepts it, and saving a card on the board leaves it alone. The AI agents are told they don't need to set it (API change log).

### Changed
- The bug version field is now labelled **Found in version** (it sits next to **Fixed in version**). Same field, same data.

## [1.24.0] - 2026-10-22

### Added
- **Tab completes a tag.** While you type a tag, the best matching tag you've used before shows a small "Tab" hint; press Tab to add it and keep typing the next one. If you've highlighted a different suggestion with the arrow keys, Tab adds that one. With nothing to complete (or with Shift held), Tab moves to the next field as usual. Enter still adds exactly what you typed.

## [1.23.0] - 2026-10-22

### Changed
- **The board keeps itself up to date.** Cards moved, added or commented on by other people and AI agents now appear within about 10 seconds (was 30), and right away when you come back to the tab. You no longer need to reload the page.
- **It also updates while a card is open.** Only the board behind the card changes; the open card, and anything you're typing in it, is left alone. When you close it, focus goes back to that card even if it moved.
- Nothing is redrawn when nothing changed, and when something did, keyboard focus stays on the card you were on and the board keeps its scroll position. Open filter dropdowns stay open. Refreshing pauses while you drag a card or move one with the keyboard, and while the tab is hidden.

## [1.22.0] - 2026-10-21

### Added
- **Put cases in the order you want them done.** Drag a card up or down in its column; a blue line shows where it will land. From the keyboard, pick a card up with Space, move it with the Up and Down arrows, and drop it with Space or Enter. The top card is done first.
- **Priority follows the order.** A column still lists all P1 cards first, then P2, and so on. Drop a card among P1 cards and it becomes P1 (the board says so, and it's in the card's history). Dropping a card on a column's header or empty space, rather than between cards, just changes its column as before.
- **The AI sees the order.** Every work item has `rank`, its place in its column (1 = do first), and `GET /api/v1/workitems` now lists items in the board's order (To Do first, top to bottom). The API instructions tell agents to take the first To Do card they can do. `sort=id` gives the old order. Recorded in the API change log for agents.

### Changed
- Existing cards keep today's order (by priority, then oldest first). A reorder by itself isn't recorded in history and doesn't change "last updated".

## [1.21.0] - 2026-10-20

### Added
- **"Top" button.** Whenever the page isn't scrolled all the way up, a floating **↑ Top** button appears in the bottom-left corner (the theme switcher keeps the bottom-right). It scrolls back to the top, instantly if your system asks for reduced motion, and moves keyboard focus to the board. It hides again at the top.

## [1.20.0] - 2026-10-19

### Added
- **Go to case.** A box in the top bar: type a case number (`83`, `#83`, or paste a board link) and press **Open** or Enter to open that case. It works even when the filters hide the card. An unknown number says "No case #N." Closing the case puts you back in the box, ready for the next number.

## [1.19.3] - 2026-10-19

### Fixed
- **A click outside the card dialog no longer closes it.** Since 1.13.0 a stray click only asked first when something was typed. A card you were just reading or scrolling still closed and lost your place, and so did selecting text and letting go outside the box. Clicks outside now do nothing. Close the dialog with ✕, Cancel or Escape (which still ask first when there is unsaved work).

## [1.19.2] - 2026-10-16

### Changed
- **A failed retest clears "Fixed in".** Saving **Failed in <version>** now also clears the card's **Fixed in version** (the fix didn't work), in the same history entry as the move to To Do. The card then shows only "✖ Failed in …" until a new fix sets a new version. The hint under Test result says so. **Passed in** keeps Fixed in.

## [1.19.1] - 2026-10-16

### Fixed
- The **Test result** box (result + version) could be wider than its column and push past the right edge of the card dialog, adding a sideways scrollbar on narrower windows. The version box now shrinks to fit.

## [1.19.0] - 2026-10-16

### Changed
- **The New column is now called "To Do".** It holds new reports and cards sent back after a failed retest, which aren't "new". The board says "To Do" everywhere (column, State dropdown and filter, "Then: Move to To Do", history). The state is still `New` in the API, so agents and integrations keep working.
- **"Test result" replaces the Iteration path box** in the card dialog. Choose **Passed in** or **Failed in** and type the version you tested; **Save changes** then moves the card: Passed → **Closed**, Failed → **To Do**. A result without a version (or a version without a result) is refused with a message. The card shows "✔ Passed in 2.4.4" or "✖ Failed in 2.4.3". Iteration path is still stored and accepted by the API, just no longer shown.

### Added
- **AI agent API:** work items have `testResult` ("Passed"/"Failed") and `testedInVersion`. The agent instructions say a resolved card back in New with `testResult` "Failed" failed the person's retest: read their newest comments and pictures first, then set `fixedInVersion` when fixing it again. New `X-API-Schema-Version`.

### Database
- Additive migrations `RenameNewColumnToDo` (board column 1 renamed; cards and states unchanged) and `AddTestResult` (two new nullable columns).

## [1.18.0] - 2026-10-15

### Added
- **The reporting API now signals its own changes**, like the AI agent API does since 1.5.0, so the programs under test notice new features (a program had kept sending logs as text because it was built before file uploads existed).
  - Every `/api/report` response carries `X-API-Schema-Version` (a fingerprint of `/api/openapi-report.json`) and `Link: </api/openapi-report.json>; rel="service-desc"`, including errors.
  - `GET /api/report/meta?since=<version>` lists, in plain language, what changed in the reporting API since a given board version (1.12.0 onwards), with the current fingerprint and the document to re-read.
  - `GET /api/report/ping` returns `schemaVersion`.
  - `/api/openapi-report.json` supports `ETag` / `If-None-Match` and carries the header too. Its description has a "Staying current" section.
  - A test fails the build when the reporting API changes without a new entry in its change log, as for the agent API.
- `docs/in-app-reporting.md`: new "Staying current" section.

## [1.17.0] - 2026-10-15

### Added
- **"Fixed in version" on Bugs.** An optional text field next to **Program version** in the card dialog: the version that contains the fix (e.g. 2.4.3). The card on the board shows "✅ Fixed in 2.4.3" next to "Version 2.4.1". Changes are recorded in history. Like Program version, it is shown and edited for Bugs only.
- **AI agent API:** work items have `fixedInVersion`. Agents set it in the same PATCH that moves a fixed bug to Resolved (`""` clears it). New `X-API-Schema-Version`; `GET /api/v1/meta` tells agents to fill it in when they fix a bug.

### Changed
- Database: additive migration `AddFixedInVersion` (new nullable column `WorkItem.FixedInVersion`).

## [1.16.1] - 2026-10-09

### Fixed
- **AI agents couldn't see pictures pasted into cards.** Screenshots in descriptions and comments (including those sent with in-app reports) are Markdown links to the board's own address, `api/ui/attachments/<id>`, which needed a board sign-in. Agents can now open that same link by sending their `X-API-Key` (read-only; every other board address still refuses agent keys, and a wrong key is refused). `GET /api/v1/attachments/<id>` keeps working too.
- The agent API description and `GET /api/v1/meta` instructions now tell agents how to open pictures and files, and to look at them before asking for more detail. New `X-API-Schema-Version`, so agents re-read the instructions.

## [1.16.0] - 2026-10-09

### Added
- **See who reported an in-app report.** Cards filed from inside a program under test show "📣 Reported by Jane Doe" on the board ("Reported in-app (no name given)" when the person left the name empty). The card dialog shows "Reported in-app by Jane Doe · date", with a mail link when the reporter gave an email address. Other cards show "Created by … · date" at the top of the dialog.
- **AI agent API:** work items have `createdBy`: who created them, which never changes afterwards (unlike `lastModifiedBy`). New `X-API-Schema-Version`; agents are told through `GET /api/v1/meta`.

### Changed
- Database: additive migration `AddCreatedBy` (new column `WorkItem.CreatedBy`), filled in for existing cards from their first history entry. The in-app report receipt's `reportedBy` now comes from it.

## [1.15.0] - 2026-10-06

### Added
- **Linux hosting on DigitalOcean with CI/CD.** Guide: `docs/deploy-digitalocean.md`.
  - `deploy/linux/setup-server.sh` sets up an Ubuntu 24.04 droplet: ASP.NET Core 8 runtime, Caddy with automatic HTTPS (behind Cloudflare), a hardened systemd service, firewall, swap, automatic security updates and a daily database backup. It creates new API and reporter keys once and never touches existing data or settings.
  - `.github/workflows/ci-cd.yml`: every push and pull request runs the full verify gate on Linux (Playwright in Chromium). A passing push to `main` is packaged and deployed.
  - `qatrack-deploy` (run by CI): refuses packages containing a database, backs up the live database, switches releases atomically, waits for the new build to answer and switches back to the previous release if it doesn't.
  - `qatrack-admin`: status, logs, keys, set the board password, replace keys, import the keys/password and the database from the IIS server, backups.
- `dotnet KanbanBoard.Api.dll --hash-password` prints a board password hash from standard input (used by `qatrack-admin set-password`).
- `QATRACK_SETTINGS_FILE`: settings and secrets can live outside the app folder (`/etc/qatrack/appsettings.Production.json` on Linux), so deploys replace the app without touching them.
- `ReverseProxy:Enabled`: behind a reverse proxy on the same machine, the client IP and HTTPS scheme come from `X-Forwarded-For` / `X-Forwarded-Proto` (trusted from loopback only). Rate limits (sign-in, in-app reports) then apply per visitor instead of to everyone at once, and the sign-in cookie is marked Secure.

### Changed
- The IIS deployment script tests run on Windows only (they are skipped on the Linux CI runners). IIS hosting keeps working as before.
- `docs/in-app-reporting.md` examples use `https://qatrack.xmlbridge.work`.

## [1.14.0] - 2026-10-05

### Added
- **Attach log files to a case.** Each card has a **Files** section: **Attach files…** or drop files onto it.
  - Accepts log files and other text in any encoding, and `.zip`, `.gz` or `.7z` archives, up to 20 MB each. The type is checked from the file's content, not its name; programs and images are refused with a message.
  - On a new item the files are attached when you click **Create**.
  - **View** opens a text file in a new tab (served as plain text, so nothing in it can run); **Download** saves it. Archives are downloads only.
  - **Remove** asks first. Removed files are hidden, not deleted: they stay in the database and the removal is recorded in history ("Removed file ...").
  - Attaching is recorded in history ("Attached file ..."), and cards with files show 📎 and the count on the board.
  - Unsaved-changes protection covers files waiting to be attached and uploads in progress.
- **AI agent API:** work items have `fileCount`, and `GET /api/v1/workitems/{id}` returns `files`. New endpoints: `GET /api/v1/workitems/{id}/files` (list), `GET /api/v1/workitems/{id}/files/{fileId}` (download), `POST /api/v1/workitems/{id}/files` (agents attach their own test output). History records attach/remove as a change to `Files`. New `X-API-Schema-Version`; agents are told what changed through `GET /api/v1/meta`.
- **In-app reporting:** `POST /api/report/files` uploads a log file, and a report's new `files` field (up to 5 ids) attaches them to the card. The receipt lists the attached file names.

### Changed
- Database: additive migration `AddWorkItemFiles` (new table `WorkItemFile`, new column `WorkItem.FileCount` defaulting to 0). File contents are stored in the existing `Attachment` table (each distinct file once), so they are part of `kanban.db` and its backups. Existing data is untouched.
- File uploads accept requests up to 21 MB; every other request keeps the 8 MB limit.

### Fixed
- `X-API-Schema-Version` is now the same on every host. The API document listed endpoints in the order the host happened to discover them, which could differ between the test host and IIS and so give a different fingerprint. Endpoints are now always listed alphabetically by path.
- `/api/openapi.json` showed an empty `info.version` once the schema version had been computed (since 1.5.0). It shows the board version again.

## [1.13.1] - 2026-10-05

### Changed
- **"Comment & move to X" now saves and closes the card**, like **Save changes**. One click saves every field you edited, posts the comment, moves the card and closes the dialog. Field edits, comment and move are recorded as one history entry. "Move to X" (no comment) does the same. A blank title is refused before anything is saved, as with Save changes.
- **Add comment** (with "Then" left at "Keep in ...") is unchanged: it posts the comment and keeps the dialog open.

## [1.13.0] - 2026-10-02

### Added
- **Unsaved changes are never lost by accident.** In the card dialog, a click outside, Escape, Cancel or ✕ no longer closes a dialog with typed fields, an unsent comment or an unsaved comment edit. It asks "Keep editing" / "Discard changes" instead. Reloading or leaving the page asks too. An untouched dialog still closes with a click outside or Escape.
- **Comment and move in one step.** Under the comment box, **Then** offers "Keep in Active" or "Move to Closed" (or any other state). The button says what will happen ("Comment & move to Closed", or "Move to Closed" with no text) and saves the comment and the state change as one history entry.
- **Edit your own comments.** Comments posted under your current board name have an **Edit** button; AI comments can't be edited.
  - The comment shows "(edited ...)". The earlier text is kept in a new `CommentRevision` table for the audit trail.
  - An edit counts as a new human comment: the card goes back to "Waiting for AI", and is unread again for other people.
  - AI agent API: history entries have a new `editedAt` field, and an edit moves the card's `lastHumanCommentAt` and `updatedAt`. New `X-API-Schema-Version`; agents are told through `GET /api/v1/meta`.
- **Card links.** `/?item=31` opens card 31, and the address bar shows the open card's link.
- **In-app reporting** (for the programs under test):
  - `Idempotency-Key` header on `POST /api/report/issues`: a resend with the same key returns the card filed the first time (HTTP 200, `replayed: true`) instead of filing a duplicate, even for simultaneous sends.
  - The receipt includes `url`, a link that opens the new card on the board.
  - `GET /api/report/ping` (optionally `?program=`) checks the key and connection without filing anything, for a "Check connection" button.
  - `docs/in-app-reporting.md` rewritten as a full integration guide: fields, receipt, screenshots, idempotency, ping and every error status with example bodies.

### Changed
- Database: additive migration `AddCommentEditsAndReportKey` (new nullable columns `WorkItemHistory.EditedAt` and `WorkItem.ReportKey`, new table `CommentRevision`). Existing data is untouched.

## [1.12.0] - 2026-10-02

### Added
- **In-app "Report an issue"**: the programs under test can file issues straight onto the board with a second, separate **reporter key** (`X-Reporter-Key`).
  - Reports are recorded as **human** reports, never as AI: no AI badge, and they are authored by the person's name, e.g. "Jane Doe (in-app report)", or "In-app report" when no name is given.
  - They land in **New**, tagged `in-app-report`, with the program, program version and severity the program sends. Optional machine details (OS, build, log lines) are added to the description as a code block.
  - Screenshots: upload with `POST /api/report/attachments`, then put the returned markdown into the description.
  - The reporter key ships inside the programs, so it is deliberately limited. It can only file reports (Bug or Feature) and upload screenshots, and it cannot read or change the board.
  - Requests are rate-limited to 20 per minute per IP address (HTTP 429 with `Retry-After`).
  - Requests carrying AI agent headers are refused, so agents can't file work as "human".
  - It must differ from the AI agent key. The server refuses to accept reports until it does.
  - Separate API documentation: `/api/openapi-report.json`, also listed in `/api/docs`. Integration guide: `docs/in-app-reporting.md`.
- `deploy-iis.ps1`: Install generates a reporter key if there is none and prints it once (`X-Reporter-Key: ...`). Later installs keep it. `-ReporterApiKey` sets one explicitly, and `-Action Diagnose` shows whether one is set.

### Changed
- No change to the AI agent API (`/api/v1`): its documentation and `X-API-Schema-Version` are unchanged.

## [1.11.0] - 2026-10-02

### Removed
- **WIP limits.** The Active and Resolved columns no longer have a 5-card limit, so the red "WIP limit exceeded" warning no longer appears. With AI agents working many cards in parallel, the limit was permanently exceeded and the warning stopped meaning anything.
  - Column headers show a plain card count.
  - This is a deliberate change from spec 3.3 (which set Active and Resolved to 5).
  - The warning logic is kept in the code, unused: if a column is ever given a limit again, the warning comes back without any other change.

### Changed
- Additive database migration `RemoveDefaultWipLimits`: clears the limit on the Active and Resolved columns. No cards or other data are touched.
- `wipLimit` in API board responses is now `null` for every column (the field is unchanged, so agents are unaffected).
- The automated accessibility scans now cover the Unread / Waiting for AI labels, program badges, tag chips and bug versions in both themes, instead of the WIP alert.

## [1.10.0] - 2026-10-01

### Added
- **Unread is now per person.** Each browser remembers which comments it has read, so when several people use the board, one person opening a card no longer hides a new comment from the others.
  - Cards with comments you haven't read show **Unread** and a bold 💬 count. Cards whose comments you've all read show a plain grey count.
  - This counts comments from AI agents and from other people. Your own comments are never unread to you.
- **"Mark unread" on every comment** in a card's history, as in email: that comment and every newer one become unread for you, and the card shows **Unread** on the board until you open it again.
- **Unread comments are highlighted** inside a card (a blue edge and a **New** label), so you can see which messages you haven't read yet.
- The toolbar shows "💬 N unread", which filters to your unread cards, and a **Mark all read** button. The Discussion filter offers **Unread by me** and **Waiting for AI**.

### Changed
- The board's "New reply" label (1.9.0, shared by everyone) is replaced by the per-person **Unread** label. **Waiting for AI** works as before.
- Read state lives in each browser (there are no user accounts). Another computer, another browser, or clearing site data starts fresh, showing all commented cards as unread; **Mark all read** clears that in one click.
- Dates in the history now also display correctly in Safari.
- No API or database changes: agents are unaffected and won't be prompted to re-read the API docs.

## [1.9.0] - 2026-09-30

### Added
- **See at a glance who a card's discussion is waiting for.** Worked out automatically from who commented last:
  - **"New reply"**: an AI agent commented and nobody has opened the card since. Opening the card marks it read.
  - **"Waiting for AI"**: a person commented and no AI agent has replied yet. It stays until an agent replies with a comment. Moving the card doesn't count as a reply.
  - Cards also show how many comments they have (💬 3).
  - The toolbar shows clickable counters ("💬 2 new replies", "3 waiting for AI") that filter the board. There's also a **Discussion** filter with the same choices and counts.
- **Making sure agents answer your comments.**
  - Every work item has `discussionStatus` (`AwaitingAgent` / `UnreadReply` / null), plus `lastAgentCommentAt`, `lastAgentCommentBy` and `commentCount`.
  - `GET /api/v1/workitems?discussion=AwaitingAgent` lists every card with an unanswered human comment, and `GET /api/v1/meta` now reports `awaitingAgentCount`.
  - The API description tells agents to check this list at the start of every session and before picking up new work, and to reply with a comment. A card stays on the list until they do.
  - `GET /api/v1/meta` lists this as the 1.9.0 change, with a new `X-API-Schema-Version`.

### Changed
- Additive database migration `AddDiscussionStatus`: four new columns on `WorkItem`, filled in from existing history. Cards an agent has already commented on show **"New reply"** after the upgrade, until you open them.
- Opening a card with an unread reply records that it was read. This isn't an edit: no history entry, and `updatedAt` doesn't change.
- The development sample data no longer records its creation note as a comment.

## [1.8.0] - 2026-09-30

### Added
- **AI agents can find what changed, including new human comments, without opening every card.**
  - `updatedSince` filter on `GET /api/v1/workitems` and `GET /api/v1/board`: returns only items changed (fields, state or comments) strictly after the given instant. Agents pass the newest `updatedAt` they've seen.
  - Every work item now reports `lastHumanCommentAt` and `lastHumanCommentBy`: when, and by whom, a person (not an AI agent) last commented. These are included in list and board results, which don't carry the full history.
  - The comment text itself is still read from `GET /api/v1/workitems/{id}` (the item's history).
  - `GET /api/v1/meta` lists this as the 1.8.0 change, with a new `X-API-Schema-Version`, so agents following the "staying current" rule pick it up automatically.

### Changed
- Additive database migration `AddLastHumanComment`: two new optional columns on `WorkItem`, filled in from existing history during the upgrade (so comments made before 1.8.0 count), plus an index on `UpdatedAt`.
- The board itself looks and works the same.

## [1.7.0] - 2026-09-30

### Added
- **Program version** on Bugs: an optional text field recording which version of the program a bug was found in (e.g. `2.4.1`, up to 64 characters).
  - The card dialog shows it only when Type is **Bug**; it appears and disappears as the Type changes.
  - Bug cards show it as "Version 2.4.1". Changes are recorded in the card's history.
  - If a Bug's type is later changed, the value is kept (just not shown), so nothing is lost.
- AI agent API: `programVersion` on create, update and read (`""` clears it). `GET /api/v1/meta` lists it as the 1.7.0 change, with a new `X-API-Schema-Version`.

### Changed
- Additive database migration `AddProgramVersion`: one new optional column on `WorkItem`. Existing cards are unchanged.

## [1.6.1] - 2026-09-30

### Fixed
- **Picking a tag suggestion now adds it as a chip immediately.** Previously you had to type a comma or press Enter after choosing from the list.
- Choosing a suggestion with the arrow keys and pressing Enter could add the half-typed text (e.g. "lo") instead of the suggestion ("login"). Enter now adds the highlighted suggestion, or exactly what you typed if nothing is highlighted.

### Changed
- The tag suggestions are now QATrack's own list instead of the browser's built-in one, so they look and work the same in Edge, Chrome, Firefox and Safari.
  - Suggestions appear as you type (matches at the start first), or on ArrowDown. Click one, or highlight it with the arrow keys and press Enter.
  - Tags already on the card are no longer suggested.
  - Escape closes the list without closing the dialog.
  - It follows the accessible combobox pattern, so screen readers announce the highlighted suggestion.

## [1.6.0] - 2026-09-30

### Removed
- **"Assigned to" is gone from the board**, because AI agents work the cards and identify themselves.
  - The card dialog no longer has the field, and cards no longer show "Assigned to …" / "Unassigned".
  - The toolbar no longer has the "Assigned to" filter.
  - The AI badge and each card's history still show exactly which agent made each change.

### Changed
- `assignedTo` is kept in the API, database and history for compatibility: agents may still send it and existing values are preserved, but the board neither shows nor changes it. The API documentation says so, and `GET /api/v1/meta` lists it as the 1.6.0 change (new `X-API-Schema-Version`).
- The API documentation now also notes that `areaPath` hasn't been shown on the board since 1.4.0.
- In the card dialog, Program now takes the space Assigned to used.

## [1.5.0] - 2026-09-29

### Added
- **AI agents are told when the API changes**, so they know to re-read the documentation.
  - Every `/api/v1` response (including errors) carries `X-API-Schema-Version`, a 12-character fingerprint of the OpenAPI document. It changes only when the API itself changes (an endpoint, field, parameter or description), not on UI-only releases, and is the same on every server running the same API.
  - Every `/api/v1` response also carries `Link: </api/openapi.json>; rel="service-desc"`, the standard pointer to the API description.
  - New `GET /api/v1/meta` (`getApiMeta`) returns the app version, the fingerprint, the docs URLs, the rule below, and a plain-language list of API changes per release. `?since=1.4.0` lists only newer changes.
  - `/api/openapi.json` sends an ETag, so agents can re-check it cheaply (HTTP 304 when unchanged). `/api/version` now also reports `apiSchemaVersion`.
  - The API description (what agents read first) now states the rule: remember the fingerprint; when it changes, re-read `/api/openapi.json` and check `/api/v1/meta` for what changed; an HTTP 503 during an update means wait and retry.
- A build-time guard: the test suite fails if the API changes without a matching entry in the API change list, so agents are never left without an explanation.

## [1.4.0] - 2026-09-29

### Added
- **Program dropdown** (replaces the free-text "Area path" in the card dialog).
  - Starts with **ProveOut** and **CallOut**. The **+** button next to it adds more programs inline; a name that already exists (in any letter case) is simply selected.
  - Cards show their program, and the toolbar has a **Program** filter.
  - Changes are recorded in the card's history.
- **Tags** on work items.
  - Type a tag and press Enter or comma; each chip has its own remove button. Suggestions come from tags already in use.
  - At most 20 tags per item, 50 characters each; letter case is ignored when matching ("UI" and "ui" are one tag).
  - Cards show their tags, and the toolbar has a **Tag** filter. Tag changes are recorded in history.
- **Rich text editor** for descriptions and comments.
  - Toolbar: bold, italic, strikethrough, inline code, headings, bulleted and numbered lists, quote, code block, image, undo/redo, and a **Markdown** toggle for the raw text.
  - **Images:** insert from the toolbar, paste, or drag and drop. PNG, JPEG, GIF or WebP up to 5 MB. Images are uploaded and stored inside `kanban.db` (so database backups include them); descriptions reference them by link, never inline base64.
  - Content is still stored as **Markdown**, so the AI agent API is unchanged.
  - Text that the rich view cannot show without losing something (for example tables or HTML written by an agent) opens in Markdown mode, untouched. Saving a card only sends the description if you actually edited it.
  - Accessible: labelled toolbar with arrow-key navigation and pressed states. Tab always leaves the editor (indent list items with Ctrl+] / Ctrl+[).
- **AI agent API:**
  - `program` and `tags` on create, update, list and board; `program` and `tag` list/board filters.
  - `GET/POST /api/v1/programs` (`listPrograms`, `createProgram`).
  - `POST /api/v1/attachments` (multipart, `uploadAttachment`) returns ready-to-paste image markdown; `GET /api/v1/attachments/{id}` (`getAttachment`).

### Changed
- Additive database migration `AddProgramsTagsAttachments`: new `Program`, `Tag`, `WorkItemTag` and `Attachment` tables, plus a nullable `WorkItem.ProgramId`. Existing cards are kept unchanged (no program, no tags).
- `areaPath` stays in the API for compatibility, but the board no longer shows or edits it.
- Uploaded files are checked by their actual bytes, not their name or declared type. SVG is refused because it can contain script. Identical uploads are stored once.
- The maximum request size is now 8 MB (was 4 MB) to fit a 5 MB image upload.
- Adding a comment keeps unsaved edits in the rest of the dialog (previously the dialog was redrawn).

### Fixed
- Elements marked `hidden` could still show when they also had a layout class such as `flex`.

## [1.3.0] - 2026-09-29

### Added
- **Shared access password for the browser board.**
  - **How signing in works:** one password protects all board data (`/api/ui`). Each browser signs in once through an accessible sign-in dialog that can't be dismissed, and stays signed in for 30 days (sliding) via an HttpOnly, SameSite=Strict cookie. There's a "Sign out" link in the header.
  - **Security:** the password is stored only as a PBKDF2-SHA256 hash (600,000 iterations, random salt). Sign-in is limited to 5 attempts per minute per IP (HTTP 429 after that). Changing the password signs every browser out.
  - **Sessions survive recycles:** session keys persist in `App_Data\keys`, DPAPI-protected, so app-pool recycles don't sign people out.
  - **Expiry mid-edit:** if a session ends while a card is being edited, the sign-in dialog opens on top of it and nothing typed is lost.
  - **Unaffected:** the AI agent API (`/api/v1`, API key), `/api/version` and the API docs.
- `deploy-iis.ps1`:
  - `-SharedPassword` on Install.
  - `-Action SetPassword` to set or change the password on an installed site. It prompts twice without echo, applies live with no redeploy or restart, and keeps all other settings.
  - `-RemoveSharedPassword` to turn it off.
  - Install warns when no password is set, and Diagnose shows whether one is.

### Changed
- The installer's warm-up request uses the public `/api/version`, since board data may now require sign-in.
- Packages never include `App_Data\keys` or `App_Data\backups`, and installs never overwrite the server's keys.
- With no password configured, the board stays open exactly as in 1.2.x (backwards compatible).

## [1.2.3] - 2026-09-29

### Fixed
- The site returned **HTTP 500.19 "Unrecognized attribute 'inheritChildApplications'"** (0x8007000d) on Windows Server.
  - `web.config` no longer wraps its settings in `<location path="." inheritChildApplications="false">`. That wrapper only affects child applications nested under the site (QATrack has none), so behaviour is unchanged.
  - This deliberately deviates from the verbatim sample in spec section 6.1, and is documented in the file.
  - The handler, in-process ASP.NET Core Module, Production environment and `App_Data` hidden segment are unchanged and now covered by tests.

### Changed
- When the install's warm-up request fails, the script now prints the actual IIS / ASP.NET Core Module error (e.g. `HTTP Error 500.19 ... | Config Error: ...`) with a hint for 500.19, 500.3x and 503, instead of just "(500) Internal Server Error". This works on Windows PowerShell 5.1 and PowerShell 7.

## [1.2.2] - 2026-09-29

### Fixed
- Install failed at `Start-Website` with "The process cannot access the file because it is being used by another process (HRESULT: 0x80070020)" when the chosen port was already taken. The error gave no hint about the cause, and it also skipped the `App_Data` permission step. Now:
  - A port pre-flight runs before anything is changed. It names the other started IIS site or the process (name and PID) holding the port, and ignores QATrack's own site.
  - `App_Data` permissions are granted before the site is started. The site starts last, and if it still can't start, the failure is explained in plain language.
  - Passing `-Port`/`-HostHeader` on a re-install updates an existing site's HTTP binding. HTTPS bindings are kept.
  - The warm-up request and the version check use the site's actual port.

### Added
- `-Action Diagnose` also reports whether `-Port` is free.

## [1.2.1] - 2026-09-29

### Fixed
- `deploy-iis.ps1 -Action Install` reported "ASP.NET Core Module V2 is not installed" on servers where the .NET 8 Hosting Bundle *was* installed. The check looked in `System32\inetsrv`, but the bundle installs the module to `%ProgramFiles%\IIS\Asp.Net Core Module\V2\`. Detection now does three things:
  - asks IIS whether the `AspNetCoreModuleV2` global module is registered, then falls back to the registry and the real install paths;
  - uses the 64-bit Program Files path even from 32-bit PowerShell;
  - separately reports "installed but not registered with IIS" (Hosting Bundle installed before IIS; fix: Repair the bundle).
- The .NET 8 runtime check no longer depends on `dotnet` being on `PATH`.

### Added
- `deploy-iis.ps1 -Action Diagnose`: a read-only report of every server prerequisite, with a fix for each failure. Install now prints the same report and lists all missing prerequisites at once.

## [1.2.0] - 2026-09-29

### Added
- "New version available" notifier. A tab left open across a deploy detects the newer build and shows a small toast in the bottom-right corner, stacked above the theme switcher. The toast has **Reload** and **Dismiss** buttons and never reloads on its own, so in-progress edits are safe.
  - Detection is an uncached `GET /api/version`. The tab compares the server's `build` (`MAJOR.MINOR.PATCH+<7-char commit>`) with the build baked into the bundle. It checks every 60 s, and immediately when the tab regains focus or becomes visible.
  - Reload is forced. Any service-worker registrations and Cache Storage entries are cleared (best-effort) before reloading, so the new build always loads.
  - Dismissing hides the toast until an even newer build ships. Failed checks, including the `app_offline` 503 during a deploy, never show the toast.
- `/api/version` now returns `Cache-Control: no-store` and a canonical `build` field.

### Changed
- The SPA reads the git commit as the full SHA sliced to 7 characters, matching the backend exactly. `git rev-parse --short` can return longer IDs, which would have made the builds never match.

## [1.1.0] - 2026-09-29

### Added
- Semantic Versioning, with the root `package.json` as the single source of truth. The API assembly, the SPA and the release zip all derive their version from it, and the build fails if the version is not valid SemVer 2.0.
- The version is displayed in the board header (`v1.1.0`). Its tooltip shows the full build, including the git commit as SemVer build metadata (e.g. `1.1.0+abc1234`).
- Public `GET /api/version` endpoint returning `name`, `version`, `commit` and `informationalVersion`.
- The OpenAPI document's `info.version` now reports the application version.
- `deploy-iis.ps1` reports "Installing" or "Upgrading <old> -> <new>" and reads back the running version after deployment.
- `npm run release:patch|minor|major` and `npm run version:show`.

### Fixed
- `deploy-iis.ps1 -Action Install` failed on Windows PowerShell 5.1 with "Cannot bind argument to parameter 'Path' because it is an empty string" when `-SourcePath` was omitted. It now defaults correctly to the script's folder.
- `deploy-iis.ps1` could fail under strict mode when the site had no `appsettings.Production.json`.

## [1.0.0] - 2026-09-29

### Added
- Initial release: SQLite/EF Core persistence with WAL, the REST API for AI agents (`/api/v1`) with API-key auth and automatic AI tagging and audit history, and the zero-auth TypeScript Kanban board with drag-and-drop, keyboard moves, card dialog, quick filters and the Light/Dark/Auto theme switcher.
- WCAG 2.1 AA contrast is enforced by tests.
- OpenAPI at `/api/openapi.json` and Swagger UI at `/api/docs`.
- `deploy-iis.ps1` packaging and data-safe IIS install.

[1.3.0]: https://semver.org/spec/v2.0.0.html
[1.2.3]: https://semver.org/spec/v2.0.0.html
[1.2.2]: https://semver.org/spec/v2.0.0.html
[1.2.1]: https://semver.org/spec/v2.0.0.html
[1.2.0]: https://semver.org/spec/v2.0.0.html
[1.1.0]: https://semver.org/spec/v2.0.0.html
[1.0.0]: https://semver.org/spec/v2.0.0.html
