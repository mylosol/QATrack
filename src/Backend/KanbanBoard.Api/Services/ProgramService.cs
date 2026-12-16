using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanBoard.Api.Services;

/// <summary>The Program dropdown's options (1.4.0).</summary>
public sealed class ProgramService
{
    private readonly KanbanDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ILogger<ProgramService> _logger;
    private readonly IActorContext _actor;

    public ProgramService(KanbanDbContext db, TimeProvider clock, ILogger<ProgramService> logger, IActorContext actor)
    {
        _db = db;
        _clock = clock;
        _logger = logger;
        _actor = actor;
    }

    /// <summary>All programs in display order, each with its product (1.30.0).</summary>
    public async Task<IReadOnlyList<ProgramDto>> ListAsync(CancellationToken ct = default)
    {
        var products = await ProductNamesAsync(ct);
        return (await _db.Programs.AsNoTracking()
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
                .ToListAsync(ct))
            .Select(p => ToDto(p, products))
            .ToList();
    }

    private Task<Dictionary<int, string>> ProductNamesAsync(CancellationToken ct) =>
        _db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);

    private static ProgramDto ToDto(WorkProgram p, IReadOnlyDictionary<int, string> products) =>
        new(p.Id, p.Name, p.SortOrder, products.GetValueOrDefault(p.ProductId, string.Empty));

    /// <summary>
    /// Adds a program at the end of the list. Idempotent: when a program with
    /// the same name (ignoring case) exists, that one is returned instead.
    /// </summary>
    /// <returns>The program and whether it was newly created.</returns>
    public async Task<(ProgramDto Program, bool Created)> CreateAsync(CreateProgramRequest request, CancellationToken ct = default)
    {
        var name = TextSanitizer.SingleLine(request.Name, WorkItemDefaults.ProgramNameMaxLength)
                   ?? throw new WorkItemValidationException(nameof(request.Name), "Program name is required.");
        var normalized = name.ToUpperInvariant();

        var existing = await _db.Programs.AsNoTracking().FirstOrDefaultAsync(p => p.NormalizedName == normalized, ct);
        if (existing is not null)
        {
            return (ToDto(existing, await ProductNamesAsync(ct)), false);
        }

        // 1.30.0: part of the product asked for, ProveOut/CallOut by default.
        var product = await ProductService.ResolveAsync(_db, request.Product, nameof(request.Product), ct)
                      ?? await ProductService.DefaultAsync(_db, ct);
        var nextOrder = (await _db.Programs.MaxAsync(p => (int?)p.SortOrder, ct) ?? -1) + 1;
        var program = new WorkProgram
        {
            Name = name,
            NormalizedName = normalized,
            SortOrder = nextOrder,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            ProductId = product.Id,
        };
        _db.Programs.Add(program);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("Program '{Program}' added by {Actor}.", name, _actor.DisplayName);
        return (new ProgramDto(program.Id, program.Name, program.SortOrder, product.Name), true);
    }
}
