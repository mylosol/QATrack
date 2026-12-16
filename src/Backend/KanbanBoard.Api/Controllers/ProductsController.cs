using KanbanBoard.Api.Models;
using KanbanBoard.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace KanbanBoard.Api.Controllers;

/// <summary>The products the board is split into (1.30.0).</summary>
[ApiController]
[Route("api/v1/products")]
[Tags("Products")]
public sealed class ProductsController : ControllerBase
{
    private readonly ProductService _products;

    public ProductsController(ProductService products)
    {
        _products = products;
    }

    /// <summary>List the products: ProveOut/CallOut and ReadOut.</summary>
    /// <remarks>
    /// Every work item belongs to one product, and the board shows one product at a time. Work only on your
    /// product: pass its <c>name</c> as <c>product</c> to GET /api/v1/workitems, /board and /events, and send it
    /// as <c>product</c> when you create a work item. The names in <c>programs</c> work as <c>product</c> too.
    /// </remarks>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet(Name = "listProducts")]
    [ProducesResponseType(typeof(IReadOnlyList<ProductDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProductDto>>> List(CancellationToken ct)
        => Ok(await _products.ListAsync(ct));
}
