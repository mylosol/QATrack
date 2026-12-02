using System.Security.Cryptography;
using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanBoard.Api.Services;

/// <summary>The settings screen's webhook (1.29.0): address, secret, test and delivery log.</summary>
public sealed class WebhookSettingsService
{
    /// <summary>Deliveries the settings screen shows.</summary>
    public const int DeliveriesShown = 50;

    private readonly KanbanDbContext _db;
    private readonly WebhookSender _sender;
    private readonly WebhookDispatcher _dispatcher;
    private readonly IOptionsMonitor<WebhookOptions> _options;
    private readonly TimeProvider _clock;

    public WebhookSettingsService(KanbanDbContext db, WebhookSender sender, WebhookDispatcher dispatcher,
        IOptionsMonitor<WebhookOptions> options, TimeProvider clock)
    {
        _db = db;
        _sender = sender;
        _dispatcher = dispatcher;
        _options = options;
        _clock = clock;
    }

    public async Task<WebhookSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var settings = await _db.WebhookSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new WebhookSettings();
        var deliveries = await _db.WebhookDeliveries.AsNoTracking()
            .OrderByDescending(d => d.Id)
            .Take(DeliveriesShown)
            .ToListAsync(ct);
        return new WebhookSettingsDto
        {
            Url = settings.Url,
            Enabled = settings.Enabled,
            SecretSet = settings.Secret is not null,
            SecretCreatedAt = settings.SecretCreatedAt,
            UpdatedAt = settings.UpdatedAt,
            Pending = settings.Url is null ? 0 : await _db.BoardEvents.CountAsync(e => e.Id > settings.LastSentEventId, ct),
            Deliveries = deliveries.Select(ToDto).ToList(),
        };
    }

    /// <summary>
    /// Saves the address and on/off. A new address starts from the next change
    /// (earlier events are for the old receiver; the new one can read them with
    /// GET /api/v1/events). Turning it off and on again sends what happened meanwhile.
    /// </summary>
    /// <exception cref="WorkItemValidationException">Not an https address, or a private one.</exception>
    public async Task<WebhookSettingsDto> UpdateAsync(UpdateWebhookRequest request, CancellationToken ct = default)
    {
        var url = string.IsNullOrWhiteSpace(request.Url) ? null : request.Url.Trim();
        if (url is not null && WebhookSender.Validate(url, _options.CurrentValue) is { } problem)
        {
            throw new WorkItemValidationException(nameof(request.Url), problem);
        }

        if (request.Enabled && url is null)
        {
            throw new WorkItemValidationException(nameof(request.Url), "Enter the receiver's address before turning the webhook on.");
        }

        var settings = await LoadAsync(ct);
        if (request.Enabled && settings.Secret is null)
        {
            throw new WorkItemValidationException("secret", "Create the signing secret before turning the webhook on.");
        }

        if (url != settings.Url)
        {
            settings.LastSentEventId = await LatestEventIdAsync(ct);
        }

        settings.Url = url;
        settings.Enabled = request.Enabled;
        settings.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(ct);
        _dispatcher.Wake();
        return await GetAsync(ct);
    }

    /// <summary>Makes a new signing secret, replacing the old one at once. Shown this once.</summary>
    public async Task<WebhookSecretDto> NewSecretAsync(CancellationToken ct = default)
    {
        var settings = await LoadAsync(ct);
        settings.Secret = "whsec_" + Base64Url(RandomNumberGenerator.GetBytes(32));
        settings.SecretCreatedAt = _clock.GetUtcNow().UtcDateTime;
        settings.UpdatedAt = settings.SecretCreatedAt;
        await _db.SaveChangesAsync(ct);
        _dispatcher.Wake();
        return new WebhookSecretDto { Secret = settings.Secret, CreatedAt = settings.SecretCreatedAt.Value };
    }

    /// <summary>Sends a webhook.test event now, whether or not the webhook is on, and logs it.</summary>
    /// <exception cref="WorkItemValidationException">No address or no secret yet.</exception>
    public async Task<WebhookDeliveryDto> SendTestAsync(string sentBy, CancellationToken ct = default)
    {
        var settings = await _db.WebhookSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.Url is null)
        {
            throw new WorkItemValidationException("url", "Save the receiver's address first.");
        }

        if (settings.Secret is null)
        {
            throw new WorkItemValidationException("secret", "Create the signing secret first.");
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        var test = new BoardEventDto
        {
            Id = 0,
            Type = BoardEventTypes.Test,
            OccurredAt = now,
            Actor = new BoardEventActorDto { Name = sentBy, IsAgent = false, Via = BoardEventSources.Board },
        };
        var result = await _sender.SendAsync(settings.Url, settings.Secret, test, ct);
        var delivery = new WebhookDelivery
        {
            EventType = BoardEventTypes.Test,
            AttemptedAt = now,
            Attempt = 1,
            StatusCode = result.StatusCode,
            Error = result.Error,
            DurationMs = result.DurationMs,
            Succeeded = result.Succeeded,
        };
        _db.WebhookDeliveries.Add(delivery);
        await _db.SaveChangesAsync(ct);
        return ToDto(delivery);
    }

    private async Task<WebhookSettings> LoadAsync(CancellationToken ct)
    {
        var settings = await _db.WebhookSettings.FirstOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new WebhookSettings { LastSentEventId = await LatestEventIdAsync(ct) };
            _db.WebhookSettings.Add(settings);
        }

        return settings;
    }

    private async Task<int> LatestEventIdAsync(CancellationToken ct) =>
        await _db.BoardEvents.MaxAsync(e => (int?)e.Id, ct) ?? 0;

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static WebhookDeliveryDto ToDto(WebhookDelivery d) => new()
    {
        Id = d.Id,
        EventId = d.EventId,
        EventType = d.EventType,
        WorkItemId = d.WorkItemId,
        AttemptedAt = d.AttemptedAt,
        Attempt = d.Attempt,
        StatusCode = d.StatusCode,
        Error = d.Error,
        DurationMs = d.DurationMs,
        Succeeded = d.Succeeded,
    };
}
