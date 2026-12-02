using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanBoard.Api.Services;

/// <summary>
/// Sends the board's events to the webhook (1.29.0), one at a time and in
/// order. An event that doesn't get a 2xx answer is retried with growing
/// waits (10 s up to 15 min) until it does; events older than
/// <see cref="WebhookDefaults.MaxEventAgeHours"/> hours are skipped (the
/// receiver catches up with GET /api/v1/events). Also prunes old events and
/// deliveries.
/// </summary>
public sealed class WebhookDispatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly WebhookSender _sender;
    private readonly IOptionsMonitor<WebhookOptions> _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<WebhookDispatcher> _logger;
    private readonly SemaphoreSlim _wake = new(0);

    // Failed attempts at the current event, to this URL.
    private int _failures;
    private int _failingEventId;
    private string? _failingUrl;
    private DateTime _nextPrune = DateTime.MinValue;

    public WebhookDispatcher(IServiceScopeFactory scopes, WebhookSender sender, IOptionsMonitor<WebhookOptions> options,
        TimeProvider clock, ILogger<WebhookDispatcher> logger)
    {
        _scopes = scopes;
        _sender = sender;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Settings changed: look again now instead of after the current wait.</summary>
    public void Wake()
    {
        lock (_wake)
        {
            _failures = 0;
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                wait = await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The webhook sender failed; trying again in 30 seconds.");
                wait = TimeSpan.FromSeconds(30);
            }

            try
            {
                await _wake.WaitAsync(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Sends (or skips) the next event; returns how long to wait before the next round.</summary>
    internal async Task<TimeSpan> RunOnceAsync(CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var idle = TimeSpan.FromMilliseconds(Math.Max(50, options.IdlePollMilliseconds));
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KanbanDbContext>();
        var now = _clock.GetUtcNow().UtcDateTime;
        await PruneAsync(db, now, ct);

        var settings = await db.WebhookSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is not { Enabled: true, Url: { } url, Secret: { } secret })
        {
            return idle;
        }

        var next = await db.BoardEvents.AsNoTracking()
            .Where(e => e.Id > settings.LastSentEventId)
            .OrderBy(e => e.Id)
            .FirstOrDefaultAsync(ct);
        if (next is null)
        {
            return idle;
        }

        var tooOld = now.AddHours(-WebhookDefaults.MaxEventAgeHours);
        if (next.OccurredAt < tooOld)
        {
            await SkipOldAsync(db, url, settings.LastSentEventId, tooOld, now, ct);
            return TimeSpan.Zero;
        }

        if (next.Id != _failingEventId || url != _failingUrl)
        {
            _failures = 0;
            _failingEventId = next.Id;
            _failingUrl = url;
        }

        var result = await _sender.SendAsync(url, secret, BoardEventService.ToDto(next), ct);
        db.WebhookDeliveries.Add(new WebhookDelivery
        {
            EventId = next.Id,
            EventType = next.Type,
            WorkItemId = next.WorkItemId,
            AttemptedAt = now,
            Attempt = _failures + 1,
            StatusCode = result.StatusCode,
            Error = result.Error,
            DurationMs = result.DurationMs,
            Succeeded = result.Succeeded,
        });
        await db.SaveChangesAsync(ct);

        if (result.Succeeded)
        {
            _failures = 0;
            await AdvanceAsync(db, url, next.Id, ct);
            return TimeSpan.Zero;
        }

        _failures++;
        var delays = WebhookDefaults.RetryDelays;
        var delay = delays[Math.Min(_failures, delays.Length) - 1] * Math.Max(0, options.RetryDelayScale);
        _logger.LogWarning("Webhook delivery of event {EventId} failed (attempt {Attempt}): {Error} Retrying in {Delay}.",
            next.Id, _failures, result.Error, delay);
        return delay;
    }

    /// <summary>Moves the cursor past every event too old to send, with one line in the log.</summary>
    private static async Task SkipOldAsync(KanbanDbContext db, string url, int after, DateTime tooOld, DateTime now, CancellationToken ct)
    {
        var old = await db.BoardEvents.Where(e => e.Id > after && e.OccurredAt < tooOld)
            .GroupBy(_ => 1)
            .Select(g => new { Last = g.Max(e => e.Id), Count = g.Count() })
            .FirstAsync(ct);
        db.WebhookDeliveries.Add(new WebhookDelivery
        {
            EventId = old.Last,
            EventType = "skipped",
            AttemptedAt = now,
            Attempt = 0,
            Error = $"Skipped {old.Count} event{(old.Count == 1 ? "" : "s")} older than {WebhookDefaults.MaxEventAgeHours} hours; " +
                    "the receiver can read them with GET /api/v1/events.",
            Succeeded = false,
        });
        await db.SaveChangesAsync(ct);
        await AdvanceAsync(db, url, old.Last, ct);
    }

    /// <summary>Moves the cursor forward, unless the URL was changed meanwhile (which moves it itself).</summary>
    private static Task AdvanceAsync(KanbanDbContext db, string url, int eventId, CancellationToken ct) =>
        db.WebhookSettings
            .Where(s => s.Id == Models.WebhookSettings.SingletonId && s.Url == url && s.LastSentEventId < eventId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSentEventId, eventId), ct);

    /// <summary>Once an hour: events past their 30 days, and all but the newest deliveries.</summary>
    private async Task PruneAsync(KanbanDbContext db, DateTime now, CancellationToken ct)
    {
        if (now < _nextPrune)
        {
            return;
        }

        _nextPrune = now.AddHours(1);
        var expired = now.AddDays(-WebhookDefaults.EventRetentionDays);
        await db.BoardEvents.Where(e => e.OccurredAt < expired).ExecuteDeleteAsync(ct);
        var keepFrom = await db.WebhookDeliveries.OrderByDescending(d => d.Id)
            .Skip(WebhookDefaults.DeliveriesKept - 1)
            .Select(d => (int?)d.Id)
            .FirstOrDefaultAsync(ct);
        if (keepFrom is not null)
        {
            await db.WebhookDeliveries.Where(d => d.Id < keepFrom).ExecuteDeleteAsync(ct);
        }
    }
}
