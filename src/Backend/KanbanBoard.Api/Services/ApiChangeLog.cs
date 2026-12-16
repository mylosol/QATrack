using KanbanBoard.Api.Models;

namespace KanbanBoard.Api.Services;

/// <summary>
/// Plain-language history of changes to the AI agent API (<c>/api/v1</c>),
/// served by <c>GET /api/v1/meta</c> so agents learn WHAT changed, not just
/// that something did. Only releases that changed the API are listed.
/// </summary>
/// <remarks>
/// Every API change needs a new entry here, newest first, whose
/// <see cref="ApiChangeDto.SchemaVersion"/> is the fingerprint the release
/// produces. A test compares it with the live fingerprint, so an API change
/// without an entry fails the build.
/// </remarks>
public static class ApiChangeLog
{
    public static readonly IReadOnlyList<ApiChangeDto> Entries = new[]
    {
        new ApiChangeDto
        {
            Version = "1.30.0",
            Date = "2026-12-16",
            SchemaVersion = "39e7c6a08ff9",
            Breaking = false,
            Summary = new[]
            {
                "The board is split into products: ProveOut/CallOut and ReadOut (new GET /api/v1/products). Every work item now has 'product', and people see one product's board at a time. Every item from before this release is ProveOut/CallOut. Work only on your own product's items.",
                "New 'product' filter on GET /api/v1/workitems, GET /api/v1/board and GET /api/v1/events, e.g. ?product=ReadOut (case-insensitive; a program name such as ProveOut means its product). Pass it on every call. 'rank' is now counted per product, and with 'product' the board's column counts and discussion counts are that product's.",
                "Send 'product' when you create a work item. Without it the item goes to ProveOut/CallOut (or to the product of 'program', when you send one). PATCH 'product' moves an item to another product; leave that to people unless one asks you to.",
                "Events and webhook bodies carry the card's product in workItem.product: ignore events for other products. Moving a card to another product is a workitem.updated event with \"Product\" in 'fields', under its new product. Each program now belongs to a product (GET /api/v1/programs shows it); the new ReadOut program is part of ReadOut.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.29.0",
            Date = "2026-12-02",
            SchemaVersion = "ed43354e1535",
            Breaking = false,
            Summary = new[]
            {
                "New GET /api/v1/events?after=<id>: every change on the board, oldest first, with increasing ids. Types: workitem.created, workitem.moved (with 'from' and 'to' states), workitem.updated ('fields' lists what changed: Title, Description, Priority, Tags...), workitem.reordered, comment.added, comment.edited, comment.deleted, file.added, file.removed. Each event has the card's id, title and state at that moment, and 'actor' {name, isAgent, via}: skip events where isAgent is true and the name is yours.",
                "The board can now POST each event to a webhook as it happens (set on its Settings screen). The body is the same JSON as one item of 'events'. Headers: X-QATrack-Event (type), X-QATrack-Delivery (event id), X-QATrack-Timestamp (Unix seconds) and X-QATrack-Signature: sha256=<hex HMAC-SHA256 of \"{timestamp}.{body}\" with the shared secret>. Answer 2xx quickly; anything else is retried (10 s, 30 s, 1 min, 5 min, then every 15 min), in order. A delivery can repeat: use the event id to ignore ones you've handled. Settings > Send test sends a 'webhook.test' event with id 0.",
                "Catching up: after downtime, call GET /api/v1/events?after=<last id you handled> and repeat while 'hasMore' is true. Events are kept 30 days, and the webhook skips events more than 24 hours old; if 'after' is below 'oldestId', re-read the cards with GET /api/v1/workitems?updatedSince=... instead.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.28.0",
            Date = "2026-11-18",
            SchemaVersion = "d89635d83379",
            Breaking = false,
            Summary = new[]
            {
                "New 'withoutTag' filter on GET /api/v1/workitems and GET /api/v1/board: only items that do NOT carry that tag (case-insensitive); items with no tags are included. It combines with 'tag' and the other filters, e.g. ?tag=ui&withoutTag=later.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.27.0",
            Date = "2026-10-29",
            SchemaVersion = "049123c6dc93",
            Breaking = false,
            Summary = new[]
            {
                "People can now delete comments they wrote on the board (never yours). A deleted comment is gone from the work item's history; if it was posted with a change, such as a move, the entry stays with its changes and 'comment' null. Pictures only that comment used are deleted too.",
                "Deleting moves the item's 'updatedAt' (so it appears in updatedSince polls) and recounts 'commentCount' and 'lastHumanCommentAt'/'lastHumanCommentBy' from the comments left, so those can go down or back in time. If a comment you were acting on is gone, the person withdrew it: don't act on it, and don't quote it back to them.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.25.0",
            Date = "2026-10-22",
            SchemaVersion = "049123c6dc93",
            Breaking = false,
            Summary = new[]
            {
                "The board no longer shows or asks for 'program': the programs now share one code base. You don't need to set 'program' when you create or update work items. It is still accepted, stored and returned (older items keep theirs), and GET /api/v1/programs still works.",
                "'programVersion' is unchanged: the version a bug was found in (the board now calls it \"Found in version\"). Keep setting 'fixedInVersion' when you fix a bug.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.22.0",
            Date = "2026-10-21",
            SchemaVersion = "bbae5586c028",
            Breaking = false,
            Summary = new[]
            {
                "People now set the order work should be done in by dragging cards on the board. Every work item has 'rank': its position in its column, 1 = do first. It already includes 'priority' (a column lists all priority 1 cards first).",
                "GET /api/v1/workitems now lists items in that work order: New first, then Active, Resolved and Closed, each by rank. To pick your next card, GET /api/v1/workitems?state=New and take the first one you can do. Pass sort=id for the old order (by id, oldest first). GET /api/v1/board columns use the same order.",
                "Ranks are live positions and shift when people reorder (a reorder alone doesn't change 'updatedAt'), so list again rather than reusing old ranks. Dragging a card among priority 1 cards makes it priority 1, recorded in history like any priority change.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.19.0",
            Date = "2026-10-16",
            SchemaVersion = "79f8864d46e4",
            Breaking = false,
            Summary = new[]
            {
                "The board now calls the New column \"To Do\" (GET /api/v1/board returns that column name). The state is still New in the API; nothing else changes for your calls.",
                "Work items have 'testResult' (\"Passed\" or \"Failed\", or null) and 'testedInVersion': a person's latest retest and the version it was done on. On the board, Passed moves the card to Closed and Failed moves it back to New in the same change.",
                "A card you resolved that is back in New with testResult \"Failed\" failed the person's retest in testedInVersion. Read their newest comments and pictures before working it again, set fixedInVersion to the new version when you fix it, and say in your reply what you changed.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.17.0",
            Date = "2026-10-15",
            SchemaVersion = "7cda646c5220",
            Breaking = false,
            Summary = new[]
            {
                "Work items have an optional 'fixedInVersion' (text, max 64 characters): the version a bug was fixed in, e.g. \"2.4.3\". When you fix a bug, set it in the same PATCH that moves the card to Resolved (with a comment saying what changed), so the person who reported it knows which version to test. Send \"\" to clear it.",
                "The board shows it on the card (\"Fixed in 2.4.3\") next to 'programVersion' (the version the bug was found in). Changes are recorded in history.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.16.1",
            Date = "2026-10-09",
            SchemaVersion = "ca9fd4015b6b",
            Breaking = false,
            Summary = new[]
            {
                "You can now open pictures pasted into descriptions and comments (screenshots, including those sent with in-app reports). They appear as Markdown images like ![screen.png](api/ui/attachments/{id}): request that path on this server with your X-API-Key header, or use GET /api/v1/attachments/{id}. Before, that link needed a board sign-in.",
                "Look at a card's pictures and its 'files' (logs) before asking people for more detail or deciding a report can't be reproduced.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.16.0",
            Date = "2026-10-09",
            SchemaVersion = "763269a2e503",
            Breaking = false,
            Summary = new[]
            {
                "Work items have 'createdBy': who created them, which never changes afterwards (unlike 'lastModifiedBy'). It is a person's board name, an AI agent identity, or for issues reported from inside a program under test \"Name (in-app report)\" (\"In-app report\" when no name was given).",
                "Existing items were filled in from their first history entry.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.14.0",
            Date = "2026-10-05",
            SchemaVersion = "017b09e3930d",
            Breaking = false,
            Summary = new[]
            {
                "Work items can have files attached: logs, test output and other text, or .zip/.gz/.7z archives (max 20 MB each). Every work item has 'fileCount'; GET /api/v1/workitems/{id} also returns 'files' (id, fileName, contentType, length, addedBy, isAiAction, addedAt, url).",
                "Read a file with GET /api/v1/workitems/{id}/files/{fileId} (the 'url' field; send your API key). Text comes back as text/plain with its charset. When a person reports a problem, check the card's files: they often hold the log you need.",
                "Attach your own output (test logs, stack traces) with POST /api/v1/workitems/{id}/files as multipart/form-data, part 'file'. GET /api/v1/workitems/{id}/files lists them.",
                "History entries record attaching and removing files as a change to the field 'Files' (old null = attached, new null = removed). Attaching a file moves updatedAt, so it shows up in updatedSince polls.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.13.0",
            Date = "2026-10-02",
            SchemaVersion = "664b159c634f",
            Breaking = false,
            Summary = new[]
            {
                "Humans can now edit the comments they wrote. History entries have a new 'editedAt' (UTC, null when never edited); the entry keeps its id, author and changeDate, and 'comment' holds the new text.",
                "An edit counts as a new human comment: the card's 'lastHumanCommentAt' and 'updatedAt' move to the edit time, so the card shows discussionStatus 'AwaitingAgent' again and appears in updatedSince polls. Re-read the edited entry (newest editedAt) and reply as usual.",
                "Cards filed from the programs under test ('Report an issue') are tagged 'in-app-report' and authored \"Name (in-app report)\"; they are human reports - triage them like any other New bug.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.9.0",
            Date = "2026-09-30",
            SchemaVersion = "968fcbd24974",
            Breaking = false,
            Summary = new[]
            {
                "IMPORTANT - answering humans: humans comment on cards to talk to you, often without moving them. Every work item now has 'discussionStatus': 'AwaitingAgent' means a human commented after the last agent comment and is waiting for your reply.",
                "At the start of every session and before picking up new work, call GET /api/v1/workitems?discussion=AwaitingAgent (GET /api/v1/meta also reports 'awaitingAgentCount'). For each card: GET it, read history entries with isAiAction false and a comment, act on them, then reply with POST /api/v1/workitems/{id}/comments (or a PATCH with 'comment'). Your comment clears AwaitingAgent; moving the card without a comment does not.",
                "Also new on work items: 'lastAgentCommentAt', 'lastAgentCommentBy' and 'commentCount'. 'UnreadReply' (an agent replied and no human has opened the card yet) is for the humans; you can ignore it.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.8.0",
            Date = "2026-09-30",
            SchemaVersion = "fee4c6bc381c",
            Breaking = false,
            Summary = new[]
            {
                "New 'updatedSince' filter on GET /api/v1/workitems and GET /api/v1/board: only items changed (fields, state or comments) strictly after that instant. Pass the newest 'updatedAt' you have seen, including its Z.",
                "Work items now report 'lastHumanCommentAt' and 'lastHumanCommentBy': when and by whom a human (not an AI agent) last commented. They appear in list and board results too, so you can spot new human comments without opening every card. When lastHumanCommentAt is newer than the last human comment you read, GET the item and read its history: entries with isAiAction false and a comment are messages for you.",
                "Existing comments were counted when upgrading, so these fields are filled in for older cards as well.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.7.0",
            Date = "2026-09-30",
            SchemaVersion = "9dbe70ea4782",
            Breaking = false,
            Summary = new[]
            {
                "Work items have an optional 'programVersion' (text, max 64 characters): the version of the program a bug was found in, e.g. \"2.4.1\". Set it when creating or updating Bugs; send \"\" to clear it. Changes are recorded in history.",
                "The board shows and edits programVersion only for Bugs. It is still stored if the type later changes, so nothing is lost.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.6.0",
            Date = "2026-09-30",
            SchemaVersion = "c008d4d6f5f9",
            Breaking = false,
            Summary = new[]
            {
                "The board no longer shows or edits 'assignedTo'. It is still accepted, stored and returned (and the assignedTo filter still works), but you do not need to set it: the AI badge and each card's history already record which agent made a change (X-Agent-Identity).",
                "Documentation only: 'areaPath' has not been shown on the board since 1.4.0; use 'program' instead.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.5.0",
            Date = "2026-09-29",
            SchemaVersion = "f79557855e81",
            Breaking = false,
            Summary = new[]
            {
                "Every /api/v1 response now carries X-API-Schema-Version (a fingerprint of this API's OpenAPI document) and Link: </api/openapi.json>; rel=\"service-desc\". When the value differs from the one you remembered, re-read /api/openapi.json.",
                "New GET /api/v1/meta (getApiMeta): current version, schemaVersion and this change list; use ?since=<version> to see only newer changes.",
                "/api/openapi.json supports ETag / If-None-Match (304 when unchanged). /api/version also reports apiSchemaVersion.",
                "HTTP 503 with an HTML body means the server is being updated: wait a few seconds and retry.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.4.0",
            Date = "2026-09-29",
            Breaking = false,
            Summary = new[]
            {
                "Work items have 'program' (a name from GET /api/v1/programs, or null) and 'tags' (list of strings). On PATCH, program \"\" removes it and tags replaces the whole list.",
                "New list/board filters: program and tag.",
                "New GET/POST /api/v1/programs (listPrograms, createProgram).",
                "New POST /api/v1/attachments (multipart part 'file': PNG, JPEG, GIF or WebP up to 5 MB) returning ready-to-paste image markdown, and GET /api/v1/attachments/{id}.",
            },
        },
        new ApiChangeDto
        {
            Version = "1.0.0",
            Date = "2026-09-29",
            Breaking = false,
            Summary = new[]
            {
                "Initial API: list, get, create, update and comment on work items, and read the board. Every call needs X-API-Key and X-Agent-Identity.",
            },
        },
    };

    /// <summary>Entries newer than <paramref name="since"/> (all when null), newest first.</summary>
    public static IReadOnlyList<ApiChangeDto> Since(string? since) =>
        since is null
            ? Entries
            : Entries.Where(e => AppVersion.Compare(e.Version, since) > 0).ToList();
}
