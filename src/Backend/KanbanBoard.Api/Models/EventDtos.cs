using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace KanbanBoard.Api.Models;

/// <summary>
/// One change on the board (1.29.0), exactly as the webhook sends it and
/// GET /api/v1/events lists it. Small on purpose: read the card itself with
/// GET /api/v1/workitems/{id} for the details.
/// </summary>
public sealed class BoardEventDto
{
    /// <summary>Increasing event number; 0 for a test. Pass the last one you handled as <c>after</c> to catch up.</summary>
    public int Id { get; init; }

    /// <summary>
    /// workitem.created, workitem.moved (state changed: see from/to), workitem.updated (see fields),
    /// workitem.reordered (its place in the work order changed), comment.added, comment.edited,
    /// comment.deleted, file.added, file.removed; webhook.test from "Send test". Ignore types you don't know.
    /// </summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>When it happened (UTC).</summary>
    public DateTime OccurredAt { get; init; }

    /// <summary>The card, as it was right after the change; null for a test.</summary>
    public BoardEventWorkItemDto? WorkItem { get; init; }

    /// <summary>Who did it.</summary>
    public BoardEventActorDto Actor { get; init; } = new();

    /// <summary>workitem.moved: the state before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkItemState? From { get; init; }

    /// <summary>workitem.moved: the state after (same as workItem.state).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkItemState? To { get; init; }

    /// <summary>workitem.updated: the fields that changed, e.g. ["Title", "Priority", "Tags"].</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Fields { get; init; }

    /// <summary>Comment and file events: the history entry (the comment's id); null once a comment is deleted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HistoryId { get; init; }

    /// <summary>file.added / file.removed: the file's name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FileName { get; init; }
}

/// <summary>The card an event is about.</summary>
public sealed class BoardEventWorkItemDto
{
    public int Id { get; init; }

    public string Title { get; init; } = string.Empty;

    public WorkItemState State { get; init; }

    /// <summary>
    /// The card's product (1.30.0): "ProveOut/CallOut" or "ReadOut". Ignore events for other products than yours.
    /// A card moved to another product arrives as workitem.updated with "Product" in fields, under its new product.
    /// </summary>
    public string? Product { get; init; }
}

/// <summary>Who made a change.</summary>
public sealed class BoardEventActorDto
{
    /// <summary>The person's board name, the agent identity (X-Agent-Identity), or the in-app reporter.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>True when an AI agent made it with the agent API key: skip your own changes by this and name.</summary>
    public bool IsAgent { get; init; }

    /// <summary>"board" (a person), "agent-api" (an agent key) or "in-app-report" (a program under test).</summary>
    public string Via { get; init; } = string.Empty;
}

/// <summary>A page of events, oldest first.</summary>
public sealed class BoardEventPageDto
{
    public IReadOnlyList<BoardEventDto> Events { get; init; } = Array.Empty<BoardEventDto>();

    /// <summary>The newest event id there is (0 when none): start from it to only get what happens next.</summary>
    public int LatestId { get; init; }

    /// <summary>
    /// The oldest event still kept (events are kept 30 days), 0 when none. If your <c>after</c> is
    /// older than this - 1, you missed events: re-read the cards (GET /api/v1/workitems?updatedSince=...).
    /// </summary>
    public int OldestId { get; init; }

    /// <summary>True when there are more events after this page: ask again with after = the last id here.</summary>
    public bool HasMore { get; init; }
}

/// <summary>Query for GET /api/v1/events.</summary>
public sealed class BoardEventQuery
{
    /// <summary>Only events after this id (the last one you handled). Omit or 0 for the oldest kept.</summary>
    [Range(0, int.MaxValue)]
    public int? After { get; set; }

    /// <summary>Only events about this card.</summary>
    [Range(1, int.MaxValue)]
    public int? WorkItemId { get; set; }

    /// <summary>Only events about cards of this product (1.30.0): "ProveOut/CallOut" or "ReadOut", case-insensitive.</summary>
    [MaxLength(ProductDefaults.NameMaxLength)]
    public string? Product { get; set; }

    /// <summary>Most events to return (1-500, default 100).</summary>
    [Range(1, 500)]
    public int? Top { get; set; }
}

// ---------------------------------------------------------------------------
// Settings screen (board only, admin password; not part of /api/v1)
// ---------------------------------------------------------------------------

/// <summary>Whether the admin password is set on the server and this browser has unlocked the settings.</summary>
public sealed class AdminStatusDto
{
    public bool PasswordSet { get; init; }

    public bool Unlocked { get; init; }
}

/// <summary>The admin password, typed on the settings screen.</summary>
public sealed class AdminUnlockRequest
{
    [Required(AllowEmptyStrings = false)]
    [MaxLength(1024)]
    public string Password { get; set; } = string.Empty;
}

/// <summary>The webhook as the settings screen shows it. The secret itself is never sent back.</summary>
public sealed class WebhookSettingsDto
{
    public string? Url { get; init; }

    public bool Enabled { get; init; }

    public bool SecretSet { get; init; }

    public DateTime? SecretCreatedAt { get; init; }

    public DateTime? UpdatedAt { get; init; }

    /// <summary>Events recorded but not sent yet (while off, or the receiver isn't answering).</summary>
    public int Pending { get; init; }

    /// <summary>Recent attempts, newest first.</summary>
    public IReadOnlyList<WebhookDeliveryDto> Deliveries { get; init; } = Array.Empty<WebhookDeliveryDto>();
}

/// <summary>One delivery attempt for the log.</summary>
public sealed class WebhookDeliveryDto
{
    public int Id { get; init; }

    public int? EventId { get; init; }

    public string EventType { get; init; } = string.Empty;

    public int? WorkItemId { get; init; }

    public DateTime AttemptedAt { get; init; }

    public int Attempt { get; init; }

    public int? StatusCode { get; init; }

    public string? Error { get; init; }

    public int DurationMs { get; init; }

    public bool Succeeded { get; init; }
}

/// <summary>Saves the webhook address and whether it sends.</summary>
public sealed class UpdateWebhookRequest
{
    /// <summary>The receiver's https:// address; empty removes it.</summary>
    [MaxLength(WebhookDefaults.UrlMaxLength)]
    public string? Url { get; set; }

    public bool Enabled { get; set; }
}

/// <summary>A newly generated signing secret: shown once, then never again.</summary>
public sealed class WebhookSecretDto
{
    public string Secret { get; init; } = string.Empty;

    public DateTime CreatedAt { get; init; }
}
