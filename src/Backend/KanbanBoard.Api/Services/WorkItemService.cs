using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanBoard.Api.Services;

/// <summary>
/// Work item use cases shared by the AI agent API and the browser UI.
/// </summary>
/// <remarks>
/// Every mutation funnels through <see cref="StampAndRecord"/>, which is the
/// single place that enforces the spec 4.1 audit rules: LastModifiedBy,
/// UpdatedAt, the sticky AiModified flag, AiAgentIdentity and one
/// WorkItemHistory row per change.
/// </remarks>
public sealed class WorkItemService
{
    /// <summary>Default page size for list queries.</summary>
    public const int DefaultTop = 500;

    /// <summary>Magic assignee filter value meaning "no assignee".</summary>
    public const string UnassignedFilter = "unassigned";

    private readonly KanbanDbContext _db;
    private readonly IActorContext _actor;
    private readonly TimeProvider _clock;

    public WorkItemService(KanbanDbContext db, IActorContext actor, TimeProvider clock)
    {
        _db = db;
        _actor = actor;
        _clock = clock;
    }

    /// <summary>
    /// Lists work items matching the (all optional) filters, in the board's work
    /// order (column, then priority, then rank) or, with <c>sort=id</c>, oldest first.
    /// </summary>
    public async Task<IReadOnlyList<WorkItemDto>> ListAsync(WorkItemQuery query, CancellationToken ct = default)
    {
        var product = await ProductService.ResolveAsync(_db, query.Product, nameof(query.Product), ct);
        var filtered = ApplyFilters(_db.WorkItems.AsNoTracking(), query, product)
            .Include(w => w.Product)
            .Include(w => w.Program)
            .Include(w => w.Tags)
            .AsSplitQuery();
        var ordered = query.Sort == WorkItemSort.Id
            ? filtered.OrderBy(w => w.Id)
            : InWorkOrder(filtered.OrderBy(w =>
                w.State == WorkItemState.New ? 0
                : w.State == WorkItemState.Active ? 1
                : w.State == WorkItemState.Resolved ? 2
                : w.State == WorkItemState.Closed ? 3
                : 4));
        var items = await ordered.Take(Math.Clamp(query.Top ?? DefaultTop, 1, 1000)).ToListAsync(ct);
        var positions = await ColumnPositionsAsync(_db, ct);
        return items.Select(i => WorkItemMapper.ToDto(i, rank: Position(positions, i))).ToList();
    }

    /// <summary>A column's order (1.22.0): priority first, then the order people dragged, then oldest first.</summary>
    internal static IOrderedQueryable<WorkItem> InWorkOrder(IOrderedQueryable<WorkItem> source) =>
        source.ThenBy(w => w.Priority).ThenBy(w => w.Rank).ThenBy(w => w.Id);

    /// <inheritdoc cref="InWorkOrder(IOrderedQueryable{WorkItem})"/>
    internal static IOrderedQueryable<WorkItem> InWorkOrder(IQueryable<WorkItem> source) =>
        source.OrderBy(w => w.Priority).ThenBy(w => w.Rank).ThenBy(w => w.Id);

    /// <summary>
    /// Every card's 1-based position in its column's work order (1.22.0), keyed by id.
    /// Counted per product (1.30.0): each product's board has its own order. Removed items have none.
    /// </summary>
    internal static async Task<Dictionary<int, int>> ColumnPositionsAsync(KanbanDbContext db, CancellationToken ct)
    {
        var rows = await db.WorkItems.AsNoTracking()
            .Where(w => w.State != WorkItemState.Removed)
            .Select(w => new { w.Id, w.ProductId, w.State, w.Priority, w.Rank })
            .ToListAsync(ct);
        var positions = new Dictionary<int, int>(rows.Count);
        foreach (var column in rows.GroupBy(r => (r.ProductId, r.State)))
        {
            var position = 0;
            foreach (var row in column.OrderBy(r => r.Priority).ThenBy(r => r.Rank).ThenBy(r => r.Id))
            {
                positions[row.Id] = ++position;
            }
        }

        return positions;
    }

    internal static int? Position(IReadOnlyDictionary<int, int> positions, WorkItem item) =>
        positions.TryGetValue(item.Id, out var position) ? position : null;

    private async Task<WorkItemDto> ToDtoAsync(WorkItem item, bool includeHistory, CancellationToken ct) =>
        WorkItemMapper.ToDto(item, includeHistory, Position(await ColumnPositionsAsync(_db, ct), item));

    /// <summary>Returns one work item with its full audit history.</summary>
    /// <exception cref="WorkItemNotFoundException">When the id does not exist.</exception>
    public async Task<WorkItemDto> GetAsync(int id, CancellationToken ct = default)
    {
        var item = await _db.WorkItems.AsNoTracking()
                       .Include(w => w.History)
                       .Include(w => w.Files)
                       .Include(w => w.Product)
                       .Include(w => w.Program)
                       .Include(w => w.Tags)
                       .AsSplitQuery()
                       .FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);
        return await ToDtoAsync(item, includeHistory: true, ct);
    }

    /// <summary>Creates a work item and its "created" history entry.</summary>
    public Task<WorkItemDto> CreateAsync(CreateWorkItemRequest request, CancellationToken ct = default) =>
        CreateAsync(request, reportKey: null, ct);

    /// <summary>Creates a work item; <paramref name="reportKey"/> is an in-app report's Idempotency-Key (1.13.0).</summary>
    /// <exception cref="DbUpdateException">Another card already carries <paramref name="reportKey"/>.</exception>
    internal async Task<WorkItemDto> CreateAsync(CreateWorkItemRequest request, string? reportKey, CancellationToken ct)
    {
        var title = TextSanitizer.SingleLine(request.Title, WorkItemDefaults.TitleMaxLength)
                    ?? throw new WorkItemValidationException(nameof(request.Title), "Title is required.");
        if (request.Type is null)
        {
            throw new WorkItemValidationException(nameof(request.Type), "Type is required.");
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        var item = new WorkItem
        {
            Title = title,
            Description = TextSanitizer.MultiLine(request.Description, WorkItemDefaults.DescriptionMaxLength),
            Type = request.Type.Value,
            State = request.State ?? WorkItemState.New,
            Priority = ValidatePriority(request.Priority ?? WorkItemDefaults.Priority),
            Severity = NormalizeSeverity(request.Severity) ?? WorkItemDefaults.Severity,
            AssignedTo = TextSanitizer.SingleLine(request.AssignedTo, WorkItemDefaults.ShortTextMaxLength),
            AreaPath = TextSanitizer.SingleLine(request.AreaPath, WorkItemDefaults.ShortTextMaxLength)
                       ?? WorkItemDefaults.AreaPath,
            IterationPath = TextSanitizer.SingleLine(request.IterationPath, WorkItemDefaults.ShortTextMaxLength)
                            ?? WorkItemDefaults.IterationPath,
            ProgramVersion = TextSanitizer.SingleLine(request.ProgramVersion, WorkItemDefaults.ProgramVersionMaxLength),
            FixedInVersion = TextSanitizer.SingleLine(request.FixedInVersion, WorkItemDefaults.ProgramVersionMaxLength),
            TestResult = NormalizeTestResult(request.TestResult),
            TestedInVersion = TextSanitizer.SingleLine(request.TestedInVersion, WorkItemDefaults.ProgramVersionMaxLength),
            ReportKey = reportKey,
            CreatedBy = _actor.DisplayName,
            CreatedAt = now,
            // Bottom of its priority in its column (1.22.0).
            Rank = (await _db.WorkItems.MaxAsync(w => (double?)w.Rank, ct) ?? 0) + 1,
        };

        // 1.30.0: the product asked for, else the program's product (in-app reports name their program),
        // else ProveOut/CallOut.
        var program = await ResolveProgramAsync(request.Program, ct);
        var product = await ProductService.ResolveAsync(_db, request.Product, nameof(request.Product), ct)
                      ?? (program is null ? null : await _db.Products.FirstOrDefaultAsync(p => p.Id == program.ProductId, ct))
                      ?? await ProductService.DefaultAsync(_db, ct);
        await EnsureProgramInProductAsync(program, product, ct);
        item.Product = product;
        item.Program = program;
        if (request.Tags is not null)
        {
            item.Tags.AddRange(await ResolveTagsAsync(NormalizeTags(request.Tags), ct));
        }

        var changes = WorkItemChangeTracker.Diff(WorkItemSnapshot.Empty, WorkItemSnapshot.From(item), isCreation: true);
        StampAndRecord(item, changes, TextSanitizer.MultiLine(request.Comment, WorkItemDefaults.CommentMaxLength), now);

        _db.WorkItems.Add(item);
        await _db.SaveChangesAsync(ct);
        return await ToDtoAsync(item, includeHistory: true, ct);
    }

    /// <summary>
    /// Applies a partial update. A request that changes nothing and carries no
    /// comment is a no-op: no history row, no AI stamp, UpdatedAt untouched.
    /// </summary>
    /// <exception cref="WorkItemNotFoundException">When the id does not exist.</exception>
    public async Task<WorkItemDto> UpdateAsync(int id, UpdateWorkItemRequest request, CancellationToken ct = default)
    {
        var item = await _db.WorkItems
                       .Include(w => w.History)
                       .Include(w => w.Files)
                       .Include(w => w.Product)
                       .Include(w => w.Program)
                       .Include(w => w.Tags)
                       .AsSplitQuery()
                       .FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);

        var before = WorkItemSnapshot.From(item);

        if (request.Title is not null)
        {
            item.Title = TextSanitizer.SingleLine(request.Title, WorkItemDefaults.TitleMaxLength)
                         ?? throw new WorkItemValidationException(nameof(request.Title), "Title cannot be blank.");
        }

        if (request.Description is not null)
        {
            // Empty string clears the description.
            item.Description = TextSanitizer.MultiLine(request.Description, WorkItemDefaults.DescriptionMaxLength);
        }

        if (request.Type is not null)
        {
            item.Type = request.Type.Value;
        }

        if (request.State is not null)
        {
            item.State = request.State.Value;
        }

        if (request.Priority is not null)
        {
            item.Priority = ValidatePriority(request.Priority.Value);
        }

        if (request.Severity is not null)
        {
            item.Severity = NormalizeSeverity(request.Severity)
                            ?? throw new WorkItemValidationException(nameof(request.Severity), "Severity cannot be blank.");
        }

        if (request.AssignedTo is not null)
        {
            // Empty string unassigns.
            item.AssignedTo = TextSanitizer.SingleLine(request.AssignedTo, WorkItemDefaults.ShortTextMaxLength);
        }

        if (request.AreaPath is not null)
        {
            item.AreaPath = TextSanitizer.SingleLine(request.AreaPath, WorkItemDefaults.ShortTextMaxLength)
                            ?? WorkItemDefaults.AreaPath;
        }

        if (request.IterationPath is not null)
        {
            item.IterationPath = TextSanitizer.SingleLine(request.IterationPath, WorkItemDefaults.ShortTextMaxLength)
                                 ?? WorkItemDefaults.IterationPath;
        }

        if (request.ProgramVersion is not null)
        {
            // Empty string clears it.
            item.ProgramVersion = TextSanitizer.SingleLine(request.ProgramVersion, WorkItemDefaults.ProgramVersionMaxLength);
        }

        if (request.FixedInVersion is not null)
        {
            // Empty string clears it.
            item.FixedInVersion = TextSanitizer.SingleLine(request.FixedInVersion, WorkItemDefaults.ProgramVersionMaxLength);
        }

        if (request.TestResult is not null)
        {
            // Empty string clears it.
            item.TestResult = NormalizeTestResult(request.TestResult);
        }

        if (request.TestedInVersion is not null)
        {
            item.TestedInVersion = TextSanitizer.SingleLine(request.TestedInVersion, WorkItemDefaults.ProgramVersionMaxLength);
        }

        if (request.Product is not null)
        {
            var product = await ProductService.ResolveAsync(_db, request.Product, nameof(request.Product), ct)
                          ?? throw new WorkItemValidationException(nameof(request.Product),
                              "Product cannot be blank. Send the product to move the item to, e.g. ReadOut.");
            if (product.Id != item.ProductId)
            {
                item.Product = product;
                item.ProductId = product.Id;
                // A program of the old product no longer applies.
                if (request.Program is null && item.Program is not null && item.Program.ProductId != product.Id)
                {
                    item.Program = null;
                    item.ProgramId = null;
                }

                // It arrives at the bottom of its priority in the new product's column.
                item.Rank = (await _db.WorkItems.MaxAsync(w => (double?)w.Rank, ct) ?? 0) + 1;
            }
        }

        if (request.Program is not null)
        {
            // Empty string removes the program.
            var program = await ResolveProgramAsync(request.Program, ct);
            item.Program = program;
            item.ProgramId = program?.Id;
        }

        if (request.Program is not null || request.Product is not null)
        {
            await EnsureProgramInProductAsync(item.Program, item.Product ?? await _db.Products.FirstAsync(p => p.Id == item.ProductId, ct), ct);
        }

        if (request.Tags is not null)
        {
            // Replace-all semantics. Tags are shared rows, so the tracked
            // instances are reused (EF identity resolution keeps them unique).
            var wanted = await ResolveTagsAsync(NormalizeTags(request.Tags), ct);
            item.Tags.RemoveAll(t => !wanted.Contains(t));
            item.Tags.AddRange(wanted.Where(t => !item.Tags.Contains(t)).ToList());
        }

        var changes = WorkItemChangeTracker.Diff(before, WorkItemSnapshot.From(item));
        var comment = TextSanitizer.MultiLine(request.Comment, WorkItemDefaults.CommentMaxLength);
        if (changes.Count == 0 && comment is null)
        {
            return await ToDtoAsync(item, includeHistory: true, ct);
        }

        StampAndRecord(item, changes, comment, _clock.GetUtcNow().UtcDateTime);
        await _db.SaveChangesAsync(ct);
        return await ToDtoAsync(item, includeHistory: true, ct);
    }

    /// <summary>
    /// A person drops a card between two others on the board (1.22.0). The card
    /// takes the column and the spot; its priority follows its neighbours (clamped
    /// between the priority above and the one below, so dropped among priority 1
    /// cards it becomes 1). A column or priority change is recorded in history like
    /// any edit; a reorder alone only changes the order (no history row, UpdatedAt kept).
    /// </summary>
    /// <exception cref="WorkItemNotFoundException">When the id does not exist.</exception>
    /// <exception cref="WorkItemValidationException">A neighbour that is missing, the card itself, or in another column.</exception>
    public async Task<WorkItemDto> PositionAsync(int id, PositionWorkItemRequest request, CancellationToken ct = default)
    {
        var item = await _db.WorkItems
                       .Include(w => w.Product)
                       .Include(w => w.Program)
                       .Include(w => w.Tags)
                       .AsSplitQuery()
                       .FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);
        var state = request.State ?? item.State;
        if (state == WorkItemState.Removed)
        {
            throw new WorkItemValidationException(nameof(request.State), "A card can't be placed in Removed.");
        }

        var after = await NeighbourAsync(request.AfterId, nameof(request.AfterId));
        var below = await NeighbourAsync(request.BeforeId, nameof(request.BeforeId));

        // Priority follows the neighbours: never above the card above it, never below the card below it.
        var highest = after?.Priority ?? 1;
        var lowest = below?.Priority ?? 4;
        if (highest > lowest)
        {
            // The person's view was out of date; stay within both.
            (highest, lowest) = (lowest, highest);
        }

        var priority = Math.Clamp(item.Priority, highest, lowest);
        var snapshot = WorkItemSnapshot.From(item);
        var oldRank = item.Rank;
        item.Rank = await RankAtAsync(item, state, priority, after, below, ct);
        item.State = state;
        item.Priority = priority;

        var changes = WorkItemChangeTracker.Diff(snapshot, WorkItemSnapshot.From(item));
        if (changes.Count > 0)
        {
            StampAndRecord(item, changes, comment: null, _clock.GetUtcNow().UtcDateTime);
        }
        else if (item.Rank != oldRank)
        {
            // Not history, but the work order changed: agents pick their next card by it.
            AddEvent(item, BoardEventTypes.Reordered, _clock.GetUtcNow().UtcDateTime);
        }

        await _db.SaveChangesAsync(ct);
        return await ToDtoAsync(item, includeHistory: false, ct);

        async Task<WorkItem?> NeighbourAsync(int? neighbourId, string field)
        {
            if (neighbourId is null)
            {
                return null;
            }

            var neighbour = await _db.WorkItems.AsNoTracking().FirstOrDefaultAsync(w => w.Id == neighbourId, ct);
            // 1.30.0: cards are placed among their own product's cards.
            if (neighbour is null || neighbour.Id == id || neighbour.State != state || neighbour.ProductId != item.ProductId)
            {
                throw new WorkItemValidationException(field, $"Work item {neighbourId} is not another card in {state}. Refresh the board and try again.");
            }

            return neighbour;
        }
    }

    /// <summary>Ranks closer than this are spread out again before inserting between them.</summary>
    internal const double MinRankGap = 1e-6;

    /// <summary>
    /// The Rank that puts <paramref name="item"/> just after <paramref name="after"/> (or just
    /// before <paramref name="below"/>) among the cards of its column and priority. When neither
    /// neighbour shares that priority, the card keeps its Rank. Ranks too close to split (or equal)
    /// are renumbered 1, 2, 3... in their current order, with the card in its new spot.
    /// </summary>
    private async Task<double> RankAtAsync(WorkItem item, WorkItemState state, int priority, WorkItem? after, WorkItem? below, CancellationToken ct)
    {
        var group = await _db.WorkItems
            .Where(w => w.ProductId == item.ProductId && w.State == state && w.Priority == priority && w.Id != item.Id)
            .OrderBy(w => w.Rank).ThenBy(w => w.Id)
            .ToListAsync(ct);
        var afterIndex = after is not null && after.Priority == priority ? group.FindIndex(w => w.Id == after.Id) : -1;
        var belowIndex = below is not null && below.Priority == priority ? group.FindIndex(w => w.Id == below.Id) : -1;
        if (afterIndex < 0 && belowIndex < 0)
        {
            return item.Rank;
        }

        var insertAt = afterIndex >= 0 ? afterIndex + 1 : belowIndex;
        double? previous = insertAt > 0 ? group[insertAt - 1].Rank : null;
        double? next = insertAt < group.Count ? group[insertAt].Rank : null;
        if (previous is null)
        {
            return next!.Value - 1;
        }

        if (next is null)
        {
            return previous.Value + 1;
        }

        if (next.Value - previous.Value > MinRankGap)
        {
            return (previous.Value + next.Value) / 2;
        }

        // Only the order within a column and priority matters, so renumbering
        // the group moves nothing else.
        group.Insert(insertAt, item);
        for (var i = 0; i < group.Count; i++)
        {
            group[i].Rank = i + 1;
        }

        return insertAt + 1;
    }

    /// <summary>Adds a discussion comment (or automated test output) to the audit stream.</summary>
    /// <exception cref="WorkItemNotFoundException">When the id does not exist.</exception>
    public async Task<WorkItemHistoryDto> AddCommentAsync(int id, AddCommentRequest request, CancellationToken ct = default)
    {
        var text = TextSanitizer.MultiLine(request.Text, WorkItemDefaults.CommentMaxLength)
                   ?? throw new WorkItemValidationException(nameof(request.Text), "Comment text is required.");

        var item = await _db.WorkItems.Include(w => w.Product).FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);

        var entry = StampAndRecord(item, new Dictionary<string, FieldChange>(), text, _clock.GetUtcNow().UtcDateTime);
        await _db.SaveChangesAsync(ct);
        return WorkItemMapper.ToDto(entry);
    }

    /// <summary>
    /// A human edits the text of a comment they wrote (1.13.0). The replaced text
    /// is kept as a <see cref="CommentRevision"/>. The edit counts as a fresh human
    /// comment for the discussion status (the agent should re-read it) and moves
    /// UpdatedAt, so agents polling updatedSince see it. No new history row.
    /// </summary>
    /// <exception cref="WorkItemNotFoundException">When the work item does not exist.</exception>
    /// <exception cref="CommentNotFoundException">When the entry does not exist on it or has no comment.</exception>
    /// <exception cref="WorkItemForbiddenException">An AI comment, or someone else's.</exception>
    public async Task<WorkItemHistoryDto> EditCommentAsync(int id, int commentId, EditCommentRequest request, CancellationToken ct = default)
    {
        var text = TextSanitizer.MultiLine(request.Text, WorkItemDefaults.CommentMaxLength)
                   ?? throw new WorkItemValidationException(nameof(request.Text), "Comment text is required.");

        var item = await _db.WorkItems.Include(w => w.Product).FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);
        var entry = await _db.WorkItemHistory.FirstOrDefaultAsync(h => h.Id == commentId && h.WorkItemId == id, ct);
        if (entry?.Comment is null)
        {
            throw new CommentNotFoundException(id, commentId);
        }

        EnsureOwnComment(entry, "edited", "edit");

        if (entry.Comment == text)
        {
            return WorkItemMapper.ToDto(entry);
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        _db.CommentRevisions.Add(new CommentRevision
        {
            HistoryId = entry.Id,
            Comment = entry.Comment,
            ReplacedAt = now,
            ReplacedBy = _actor.DisplayName,
        });
        entry.Comment = text;
        entry.EditedAt = now;

        item.UpdatedAt = now;
        item.LastModifiedBy = _actor.DisplayName;
        item.LastHumanCommentAt = now;
        item.LastHumanCommentBy = _actor.DisplayName;
        AddEvent(item, BoardEventTypes.CommentEdited, now).HistoryId = entry.Id;

        await _db.SaveChangesAsync(ct);
        return WorkItemMapper.ToDto(entry);
    }

    /// <summary>
    /// A human deletes a comment they wrote (1.27.0), completely: its text, its
    /// earlier versions and any picture in it that nothing else on the board
    /// uses. No trace is left. A comment-only entry disappears; an entry that
    /// also changed fields (a move with a comment) keeps those changes and loses
    /// only the comment. The card's comment count and last human comment are
    /// worked out again from the comments left, and UpdatedAt moves so agents
    /// polling updatedSince notice.
    /// </summary>
    /// <exception cref="WorkItemNotFoundException">When the work item does not exist.</exception>
    /// <exception cref="CommentNotFoundException">When the entry does not exist on it or has no comment.</exception>
    /// <exception cref="WorkItemForbiddenException">An AI comment, or someone else's.</exception>
    public async Task DeleteCommentAsync(int id, int commentId, CancellationToken ct = default)
    {
        var item = await _db.WorkItems.Include(w => w.Product).FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);
        var entry = await _db.WorkItemHistory.Include(h => h.Revisions)
            .FirstOrDefaultAsync(h => h.Id == commentId && h.WorkItemId == id, ct);
        if (entry?.Comment is null)
        {
            throw new CommentNotFoundException(id, commentId);
        }

        EnsureOwnComment(entry, "deleted", "delete");

        var pictures = AttachmentService.LinkedIds(entry.Revisions.Select(r => r.Comment).Append(entry.Comment));

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        _db.CommentRevisions.RemoveRange(entry.Revisions);
        if (WorkItemChangeTracker.Deserialize(entry.ChangedFieldsJson).Count == 0)
        {
            _db.WorkItemHistory.Remove(entry);
        }
        else
        {
            entry.Comment = null;
            entry.EditedAt = null;
        }

        // Counted again from what is left, the same way the 1.9.0 upgrade filled them in.
        var left = await _db.WorkItemHistory.AsNoTracking()
            .Where(h => h.WorkItemId == id && h.Id != commentId && h.Comment != null)
            .Select(h => new { h.IsAiAction, h.Author, h.ChangeDate, h.EditedAt })
            .ToListAsync(ct);
        var lastHuman = left.Where(h => !h.IsAiAction).MaxBy(h => h.EditedAt ?? h.ChangeDate);
        item.CommentCount = left.Count;
        item.LastHumanCommentAt = lastHuman is null ? null : lastHuman.EditedAt ?? lastHuman.ChangeDate;
        item.LastHumanCommentBy = lastHuman?.Author;
        item.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        item.LastModifiedBy = _actor.DisplayName;
        AddEvent(item, BoardEventTypes.CommentDeleted, item.UpdatedAt);

        await _db.SaveChangesAsync(ct);
        await AttachmentService.DeleteUnusedAsync(_db, pictures, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Only the person who wrote a comment may change it, and never an agent's comment.</summary>
    /// <exception cref="WorkItemForbiddenException">An AI comment, or someone else's.</exception>
    private void EnsureOwnComment(WorkItemHistory entry, string done, string verb)
    {
        if (_actor.IsAi || entry.IsAiAction)
        {
            throw new WorkItemForbiddenException($"AI agent comments cannot be {done}.");
        }

        if (!string.Equals(entry.Author, _actor.DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            throw new WorkItemForbiddenException(
                $"Only {entry.Author} can {verb} this comment. Set your name on the board to the name the comment was posted under.");
        }
    }

    /// <summary>
    /// Records that a human opened the card, clearing an unread agent reply. Not an
    /// edit: no history row, UpdatedAt unchanged (so agents polling updatedSince
    /// are not woken up by it).
    /// </summary>
    /// <exception cref="WorkItemNotFoundException">When the id does not exist.</exception>
    public async Task MarkReadAsync(int id, CancellationToken ct = default)
    {
        var item = await _db.WorkItems.FirstOrDefaultAsync(w => w.Id == id, ct)
                   ?? throw new WorkItemNotFoundException(id);
        if (Discussion.StatusOf(item) == DiscussionStatus.UnreadReply)
        {
            item.HumanReadAt = _clock.GetUtcNow().UtcDateTime;
            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Counts items on the board (Removed excluded) matching the filters.</summary>
    public async Task<int> CountOnBoardAsync(WorkItemQuery query, CancellationToken ct = default)
    {
        var product = await ProductService.ResolveAsync(_db, query.Product, nameof(query.Product), ct);
        return await ApplyFilters(_db.WorkItems.AsNoTracking(), query, product).CountAsync(w => w.State != WorkItemState.Removed, ct);
    }

    /// <summary>
    /// Applies the shared list/board filters to a query. <paramref name="product"/> is
    /// <see cref="WorkItemQuery.Product"/> already resolved (<see cref="ProductService.ResolveAsync"/>), or null for all products.
    /// </summary>
    internal static IQueryable<WorkItem> ApplyFilters(IQueryable<WorkItem> source, WorkItemQuery query, Product? product)
    {
        if (product is not null)
        {
            var productId = product.Id;
            source = source.Where(w => w.ProductId == productId);
        }

        if (query.Type is not null)
        {
            source = source.Where(w => w.Type == query.Type);
        }

        if (query.State is not null)
        {
            source = source.Where(w => w.State == query.State);
        }

        if (query.AiModified is not null)
        {
            source = source.Where(w => w.AiModified == query.AiModified);
        }

        var assignee = TextSanitizer.SingleLine(query.AssignedTo, WorkItemDefaults.ShortTextMaxLength);
        if (assignee is not null)
        {
            if (assignee.Equals(UnassignedFilter, StringComparison.OrdinalIgnoreCase))
            {
                source = source.Where(w => w.AssignedTo == null);
            }
            else
            {
                var lowered = assignee.ToLowerInvariant();
                source = source.Where(w => w.AssignedTo != null && w.AssignedTo.ToLower() == lowered);
            }
        }

        var program = TextSanitizer.SingleLine(query.Program, WorkItemDefaults.ProgramNameMaxLength);
        if (program is not null)
        {
            var normalized = program.ToUpperInvariant();
            source = source.Where(w => w.Program != null && w.Program.NormalizedName == normalized);
        }

        if (query.Discussion is not null)
        {
            source = Discussion.Where(source, query.Discussion.Value);
        }

        if (query.UpdatedSince is not null)
        {
            var since = query.UpdatedSince.Value.UtcDateTime;
            source = source.Where(w => w.UpdatedAt > since);
        }

        var tag = TextSanitizer.SingleLine(query.Tag, WorkItemDefaults.TagMaxLength);
        if (tag is not null)
        {
            var normalized = tag.ToUpperInvariant();
            source = source.Where(w => w.Tags.Any(t => t.NormalizedName == normalized));
        }

        var withoutTag = TextSanitizer.SingleLine(query.WithoutTag, WorkItemDefaults.TagMaxLength);
        if (withoutTag is not null)
        {
            var normalized = withoutTag.ToUpperInvariant();
            source = source.Where(w => !w.Tags.Any(t => t.NormalizedName == normalized));
        }

        return source;
    }

    /// <summary>
    /// Cleans a tag list: trims, strips control characters, splits on ',' and ';'
    /// (so "ui, login" is two tags), drops blanks and case-insensitive duplicates.
    /// </summary>
    /// <exception cref="WorkItemValidationException">A tag is too long or there are too many.</exception>
    internal static IReadOnlyList<string> NormalizeTags(IEnumerable<string?> input)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in input)
        {
            foreach (var part in (raw ?? string.Empty).Split(',', ';'))
            {
                var tag = TextSanitizer.SingleLine(part, int.MaxValue);
                if (tag is null)
                {
                    continue;
                }

                if (tag.Length > WorkItemDefaults.TagMaxLength)
                {
                    throw new WorkItemValidationException(nameof(WorkItem.Tags),
                        $"Tags can be at most {WorkItemDefaults.TagMaxLength} characters long.");
                }

                if (seen.Add(tag))
                {
                    result.Add(tag);
                }
            }
        }

        if (result.Count > WorkItemDefaults.MaxTagsPerItem)
        {
            throw new WorkItemValidationException(nameof(WorkItem.Tags),
                $"A work item can have at most {WorkItemDefaults.MaxTagsPerItem} tags.");
        }

        return result;
    }

    /// <summary>Finds a program by name (case-insensitive). Blank means "no program".</summary>
    /// <exception cref="WorkItemValidationException">The program does not exist.</exception>
    private async Task<WorkProgram?> ResolveProgramAsync(string? name, CancellationToken ct)
    {
        var clean = TextSanitizer.SingleLine(name, WorkItemDefaults.ProgramNameMaxLength);
        if (clean is null)
        {
            return null;
        }

        var normalized = clean.ToUpperInvariant();
        var program = await _db.Programs.FirstOrDefaultAsync(p => p.NormalizedName == normalized, ct);
        if (program is not null)
        {
            return program;
        }

        var known = await _db.Programs.OrderBy(p => p.SortOrder).Select(p => p.Name).ToListAsync(ct);
        throw new WorkItemValidationException(nameof(WorkItem.Program),
            $"Unknown program '{clean}'. Use one of: {string.Join(", ", known)} - or add it first with POST /api/v1/programs.");
    }

    /// <summary>A card's program must be part of the card's product (1.30.0).</summary>
    /// <exception cref="WorkItemValidationException">It is part of another product.</exception>
    private async Task EnsureProgramInProductAsync(WorkProgram? program, Product product, CancellationToken ct)
    {
        if (program is null || program.ProductId == product.Id)
        {
            return;
        }

        var owner = await _db.Products.AsNoTracking().Where(p => p.Id == program.ProductId).Select(p => p.Name).FirstOrDefaultAsync(ct);
        throw new WorkItemValidationException(nameof(WorkItem.Program),
            $"Program '{program.Name}' is part of {owner ?? "another product"}, not {product.Name}. Leave 'program' out, or use the product it belongs to.");
    }

    /// <summary>Maps cleaned tag names to Tag entities, creating the ones that do not exist yet.</summary>
    private async Task<List<Tag>> ResolveTagsAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        var result = new List<Tag>(names.Count);
        if (names.Count == 0)
        {
            return result;
        }

        var normalized = names.Select(n => n.ToUpperInvariant()).Distinct().ToList();
        var byKey = await _db.Tags
            .Where(t => normalized.Contains(t.NormalizedName))
            .ToDictionaryAsync(t => t.NormalizedName, ct);

        foreach (var name in names)
        {
            var key = name.ToUpperInvariant();
            if (!byKey.TryGetValue(key, out var tag))
            {
                tag = new Tag { Name = name, NormalizedName = key };
                _db.Tags.Add(tag);
                byKey[key] = tag;
            }

            if (!result.Contains(tag))
            {
                result.Add(tag);
            }
        }

        return result;
    }

    /// <summary>
    /// The one place audit rules are enforced (spec 4.1). Stamps modification
    /// metadata on <paramref name="item"/> and appends a history row.
    /// </summary>
    internal WorkItemHistory StampAndRecord(
        WorkItem item,
        IReadOnlyDictionary<string, FieldChange> changes,
        string? comment,
        DateTime now)
    {
        item.UpdatedAt = now;
        item.LastModifiedBy = _actor.DisplayName;

        if (_actor.IsAi)
        {
            // Sticky: once an agent touches a card it stays flagged.
            item.AiModified = true;
            item.AiAgentIdentity = _actor.AgentIdentity;
        }

        if (comment is not null)
        {
            // Drives DiscussionStatus and lets agents/humans spot new comments from list/board results.
            item.CommentCount++;
            if (_actor.IsAi)
            {
                item.LastAgentCommentAt = now;
                item.LastAgentCommentBy = _actor.AgentIdentity;
            }
            else
            {
                item.LastHumanCommentAt = now;
                item.LastHumanCommentBy = _actor.DisplayName;
            }
        }

        var entry = new WorkItemHistory
        {
            ChangeDate = now,
            Author = _actor.DisplayName,
            IsAiAction = _actor.IsAi,
            AgentName = _actor.IsAi ? _actor.AgentIdentity : null,
            ChangedFieldsJson = WorkItemChangeTracker.Serialize(changes),
            Comment = comment,
        };
        item.History.Add(entry);
        RecordEvents(item, changes, entry, now);
        return entry;
    }

    /// <summary>
    /// The board events (1.29.0) of one history entry: created, or moved /
    /// updated / file added or removed, and comment.added when it has a comment.
    /// They are saved with the change, in the same SaveChanges.
    /// </summary>
    private void RecordEvents(WorkItem item, IReadOnlyDictionary<string, FieldChange> changes, WorkItemHistory entry, DateTime now)
    {
        if (item.Id == 0)
        {
            AddEvent(item, BoardEventTypes.Created, now);
        }
        else
        {
            if (changes.TryGetValue(nameof(WorkItem.State), out var state))
            {
                AddEvent(item, BoardEventTypes.Moved, now).FromState =
                    Enum.TryParse<WorkItemState>(state.Old, out var from) ? from : null;
            }

            var fields = changes.Keys.Where(k => k is not (nameof(WorkItem.State) or FileService.HistoryField)).ToList();
            if (fields.Count > 0)
            {
                AddEvent(item, BoardEventTypes.Updated, now).Fields = string.Join(",", fields);
            }

            if (changes.TryGetValue(FileService.HistoryField, out var file))
            {
                var fileEvent = AddEvent(item, file.Old is null ? BoardEventTypes.FileAdded : BoardEventTypes.FileRemoved, now);
                fileEvent.History = entry;
                fileEvent.FileName = file.New ?? file.Old;
            }
        }

        if (entry.Comment is not null)
        {
            AddEvent(item, BoardEventTypes.CommentAdded, now).History = entry;
        }
    }

    /// <summary>Adds one board event about <paramref name="item"/> by the current actor (1.29.0).</summary>
    private BoardEvent AddEvent(WorkItem item, string type, DateTime now)
    {
        var boardEvent = new BoardEvent
        {
            Type = type,
            OccurredAt = now,
            Title = item.Title,
            State = item.State,
            // Loaded with the card on every path that records events; Find covers any other.
            Product = item.Product?.Name ?? _db.Products.Find(item.ProductId)?.Name,
            Actor = _actor.DisplayName,
            IsAiAction = _actor.IsAi,
            Via = _actor.Via,
        };
        // A new card gets its id in the same save.
        if (item.Id == 0)
        {
            boardEvent.WorkItem = item;
        }
        else
        {
            boardEvent.WorkItemId = item.Id;
        }

        _db.BoardEvents.Add(boardEvent);
        return boardEvent;
    }

    private static int ValidatePriority(int priority) =>
        priority is >= 1 and <= 4
            ? priority
            : throw new WorkItemValidationException(nameof(WorkItem.Priority), "Priority must be between 1 (Critical) and 4 (Low).");

    /// <summary>"Passed" or "Failed" (any case); blank means none.</summary>
    /// <exception cref="WorkItemValidationException">Anything else.</exception>
    internal static string? NormalizeTestResult(string? input)
    {
        var value = TextSanitizer.SingleLine(input, 16);
        if (value is null)
        {
            return null;
        }

        return WorkItemDefaults.TestResults.FirstOrDefault(r => r.Equals(value, StringComparison.OrdinalIgnoreCase))
               ?? throw new WorkItemValidationException(nameof(WorkItem.TestResult),
                   "Test result must be Passed or Failed (or \"\" to clear it).");
    }

    /// <summary>
    /// Maps user input to the canonical severity label. Accepts the exact label
    /// (case-insensitive), the bare number ("2") or the bare word ("High").
    /// </summary>
    internal static string? NormalizeSeverity(string? input)
    {
        var value = TextSanitizer.SingleLine(input, 32);
        if (value is null)
        {
            return null;
        }

        foreach (var severity in WorkItemDefaults.Severities)
        {
            var number = severity[..1];
            var word = severity[4..];
            if (value.Equals(severity, StringComparison.OrdinalIgnoreCase) ||
                value.Replace(" ", string.Empty).Equals(severity.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase) ||
                value.Equals(number, StringComparison.Ordinal) ||
                value.Equals(word, StringComparison.OrdinalIgnoreCase))
            {
                return severity;
            }
        }

        throw new WorkItemValidationException(
            nameof(WorkItem.Severity),
            $"Severity must be one of: {string.Join(", ", WorkItemDefaults.Severities)}.");
    }
}
