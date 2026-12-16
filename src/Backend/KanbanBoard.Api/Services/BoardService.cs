using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanBoard.Api.Services;

/// <summary>
/// Builds the board view: columns, WIP status, swimlanes and grouped cards.
/// </summary>
public sealed class BoardService
{
    private readonly KanbanDbContext _db;

    public BoardService(KanbanDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Returns the board. WIP counts always reflect the unfiltered board so a
    /// quick filter can never hide a WIP violation; <paramref name="filter"/>
    /// only narrows which cards are listed in each column. The one exception is
    /// the product (1.30.0): each product is its own board, so with one the
    /// counts are that product's.
    /// </summary>
    public async Task<BoardDto> GetBoardAsync(WorkItemQuery filter, CancellationToken ct = default)
    {
        var columns = await _db.BoardColumns.AsNoTracking().OrderBy(c => c.SortOrder).ToListAsync(ct);
        var lanes = await _db.Swimlanes.AsNoTracking().OrderBy(s => s.SortOrder).ToListAsync(ct);

        var product = await ProductService.ResolveAsync(_db, filter.Product, nameof(filter.Product), ct);
        var productItems = _db.WorkItems.AsNoTracking();
        if (product is not null)
        {
            var productId = product.Id;
            productItems = productItems.Where(w => w.ProductId == productId);
        }

        var counts = await productItems
            .GroupBy(w => w.State)
            .Select(g => new { State = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.State, x => x.Count, ct);

        var filtered = WorkItemService.ApplyFilters(_db.WorkItems.AsNoTracking(), filter, product)
            .Where(w => w.State != WorkItemState.Removed)
            .Include(w => w.Product)
            .Include(w => w.Program)
            .Include(w => w.Tags)
            .AsSplitQuery();
        var visible = await WorkItemService.InWorkOrder(filtered).ToListAsync(ct);
        var positions = await WorkItemService.ColumnPositionsAsync(_db, ct);

        var assignees = await _db.WorkItems.AsNoTracking()
            .Where(w => w.AssignedTo != null && w.State != WorkItemState.Removed)
            .Select(w => w.AssignedTo!)
            .Distinct()
            .OrderBy(a => a)
            .ToListAsync(ct);

        var programs = await _db.Programs.AsNoTracking()
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .Select(p => p.Name)
            .ToListAsync(ct);

        var tags = (await _db.Tags.AsNoTracking().Select(t => t.Name).ToListAsync(ct))
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var onBoard = _db.WorkItems.AsNoTracking().Where(w => w.State != WorkItemState.Removed);
        var perProduct = await ProductCountsAsync(onBoard, ct);
        var products = (await _db.Products.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToListAsync(ct))
            .Select(p =>
            {
                var c = perProduct.GetValueOrDefault(p.Id);
                return new ProductSummaryDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    ItemCount = c.Items,
                    AwaitingAgentCount = c.AwaitingAgent,
                    UnreadReplyCount = c.UnreadReplies,
                };
            })
            .ToList();
        var scope = product is null ? products : products.Where(p => p.Id == product.Id).ToList();
        var awaitingAgent = scope.Sum(p => p.AwaitingAgentCount);
        var unreadReplies = scope.Sum(p => p.UnreadReplyCount);

        var byState = visible.ToLookup(w => w.State);

        return new BoardDto
        {
            Columns = columns.Select(c =>
            {
                var count = counts.GetValueOrDefault(c.State);
                return new BoardColumnDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    State = c.State,
                    WipLimit = c.WipLimit,
                    ItemCount = count,
                    IsOverWipLimit = IsOverWip(count, c.WipLimit),
                    Items = byState[c.State].Select(w => WorkItemMapper.ToDto(w, rank: WorkItemService.Position(positions, w))).ToList(),
                };
            }).ToList(),
            Swimlanes = lanes.Select(l => new SwimlaneDto(l.Id, l.Name, l.SortOrder, l.IsDefault)).ToList(),
            RemovedCount = counts.GetValueOrDefault(WorkItemState.Removed),
            Metadata = new BoardMetadataDto
            {
                Types = Enum.GetNames<WorkItemType>(),
                States = Enum.GetNames<WorkItemState>(),
                Severities = WorkItemDefaults.Severities,
                Priorities = WorkItemDefaults.Priorities,
                Assignees = assignees,
                Programs = programs,
                Tags = tags,
                AwaitingAgentCount = awaitingAgent,
                UnreadReplyCount = unreadReplies,
                Products = products,
                Product = product?.Name,
            },
        };
    }

    /// <summary>Per product: its cards on the board, those awaiting an agent and those with an unread agent reply.</summary>
    private static async Task<Dictionary<int, (int Items, int AwaitingAgent, int UnreadReplies)>> ProductCountsAsync(
        IQueryable<WorkItem> onBoard, CancellationToken ct)
    {
        var items = await onBoard.GroupBy(w => w.ProductId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var awaiting = await Discussion.Where(onBoard, DiscussionStatus.AwaitingAgent)
            .GroupBy(w => w.ProductId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var unread = await Discussion.Where(onBoard, DiscussionStatus.UnreadReply)
            .GroupBy(w => w.ProductId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return items.ToDictionary(
            x => x.Key,
            x => (x.Count, awaiting.GetValueOrDefault(x.Key), unread.GetValueOrDefault(x.Key)));
    }

    /// <summary>A column is over its limit when it holds strictly more items than allowed.</summary>
    public static bool IsOverWip(int count, int? limit) => limit is not null && count > limit.Value;
}
