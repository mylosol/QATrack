namespace KanbanBoard.Api.Models;

/// <summary>
/// A product the board is split into (1.30.0): ProveOut/CallOut or ReadOut.
/// Every card belongs to exactly one. The board shows one product at a time,
/// and AI agents filter by it so each works only on its own product's cards.
/// </summary>
public class Product
{
    public int Id { get; set; }

    /// <summary>Display name, unique case-insensitively (see <see cref="NormalizedName"/>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Upper-invariant name backing the unique index.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>Order of the board's product switcher.</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>The products the board starts with (1.30.0).</summary>
public static class ProductDefaults
{
    /// <summary>
    /// ProveOut/CallOut: every card from before 1.30.0, and where a card goes
    /// when nobody says which product it is for.
    /// </summary>
    public const int DefaultProductId = 1;

    public const string ProveOutCallOut = "ProveOut/CallOut";

    public const string ReadOut = "ReadOut";

    public const int ReadOutProductId = 2;

    /// <summary>Seeded in this order with ids 1, 2...</summary>
    public static readonly IReadOnlyList<string> Initial = new[] { ProveOutCallOut, ReadOut };

    public const int NameMaxLength = 64;
}
