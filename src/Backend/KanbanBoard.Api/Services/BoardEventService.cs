using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanBoard.Api.Services;

/// <summary>
/// Reads the board's events (1.29.0) for GET /api/v1/events, and turns them
/// into what a webhook sends. Events are written by <see cref="WorkItemService"/>.
/// </summary>
public sealed class BoardEventService
{
    public const int DefaultTop = 100;

    private readonly KanbanDbContext _db;

    public BoardEventService(KanbanDbContext db)
    {
        _db = db;
    }

    /// <summary>Events after <see cref="BoardEventQuery.After"/>, oldest first.</summary>
    public async Task<BoardEventPageDto> ListAsync(BoardEventQuery query, CancellationToken ct = default)
    {
        var after = query.After ?? 0;
        var top = query.Top ?? DefaultTop;
        var source = _db.BoardEvents.AsNoTracking().Where(e => e.Id > after);
        if (query.WorkItemId is not null)
        {
            source = source.Where(e => e.WorkItemId == query.WorkItemId);
        }

        var product = await ProductService.ResolveAsync(_db, query.Product, nameof(query.Product), ct);
        if (product is not null)
        {
            source = source.Where(e => e.Product == product.Name);
        }

        var page = await source.OrderBy(e => e.Id).Take(top + 1).ToListAsync(ct);
        var latest = await _db.BoardEvents.MaxAsync(e => (int?)e.Id, ct) ?? 0;
        var oldest = await _db.BoardEvents.MinAsync(e => (int?)e.Id, ct) ?? 0;
        return new BoardEventPageDto
        {
            Events = page.Take(top).Select(ToDto).ToList(),
            LatestId = latest,
            OldestId = oldest,
            HasMore = page.Count > top,
        };
    }

    public static BoardEventDto ToDto(BoardEvent e) => new()
    {
        Id = e.Id,
        Type = e.Type,
        OccurredAt = e.OccurredAt,
        WorkItem = new BoardEventWorkItemDto { Id = e.WorkItemId, Title = e.Title, State = e.State, Product = e.Product },
        Actor = new BoardEventActorDto { Name = e.Actor, IsAgent = e.IsAiAction, Via = e.Via },
        From = e.Type == BoardEventTypes.Moved ? e.FromState : null,
        To = e.Type == BoardEventTypes.Moved ? e.State : null,
        Fields = e.Fields?.Split(',', StringSplitOptions.RemoveEmptyEntries),
        HistoryId = e.HistoryId,
        FileName = e.FileName,
    };
}
