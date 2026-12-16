using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanBoard.Api.Services;

/// <summary>
/// The products the board is split into (1.30.0) and how a name given by a
/// person, an agent or an in-app report is matched to one.
/// </summary>
public sealed class ProductService
{
    private readonly KanbanDbContext _db;

    public ProductService(KanbanDbContext db)
    {
        _db = db;
    }

    /// <summary>All products in the switcher's order, each with the programs that belong to it.</summary>
    public async Task<IReadOnlyList<ProductDto>> ListAsync(CancellationToken ct = default)
    {
        var products = await _db.Products.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToListAsync(ct);
        var programs = (await _db.Programs.AsNoTracking()
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
                .Select(p => new { p.ProductId, p.Name })
                .ToListAsync(ct))
            .ToLookup(p => p.ProductId, p => p.Name);
        return products.Select(p => new ProductDto(p.Id, p.Name, p.SortOrder, programs[p.Id].ToList())).ToList();
    }

    /// <summary>
    /// The product a name stands for: a product name ("ReadOut", "ProveOut/CallOut") or the
    /// name of one of its programs ("ProveOut", "CallOut"), ignoring case. Null for a blank name.
    /// </summary>
    /// <param name="db">The context; the product comes back tracked by it.</param>
    /// <param name="name">What was given.</param>
    /// <param name="field">The field named in the validation error.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="WorkItemValidationException">No product or program has that name.</exception>
    public static async Task<Product?> ResolveAsync(KanbanDbContext db, string? name, string field, CancellationToken ct)
    {
        var clean = TextSanitizer.SingleLine(name, ProductDefaults.NameMaxLength);
        if (clean is null)
        {
            return null;
        }

        var normalized = clean.ToUpperInvariant();
        var product = await db.Products.FirstOrDefaultAsync(p => p.NormalizedName == normalized, ct);
        if (product is not null)
        {
            return product;
        }

        var viaProgram = await db.Programs.AsNoTracking()
            .Where(p => p.NormalizedName == normalized)
            .Select(p => (int?)p.ProductId)
            .FirstOrDefaultAsync(ct);
        if (viaProgram is not null)
        {
            product = await db.Products.FirstOrDefaultAsync(p => p.Id == viaProgram, ct);
            if (product is not null)
            {
                return product;
            }
        }

        var known = await db.Products.AsNoTracking().OrderBy(p => p.SortOrder).Select(p => p.Name).ToListAsync(ct);
        throw new WorkItemValidationException(field,
            $"Unknown product '{clean}'. Use one of: {string.Join(", ", known)} (GET /api/v1/products).");
    }

    /// <summary>Where a card goes when nobody says which product it is for: ProveOut/CallOut.</summary>
    public static async Task<Product> DefaultAsync(KanbanDbContext db, CancellationToken ct) =>
        await db.Products.FirstOrDefaultAsync(p => p.Id == ProductDefaults.DefaultProductId, ct)
        ?? await db.Products.OrderBy(p => p.SortOrder).FirstAsync(ct);
}
