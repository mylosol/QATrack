using KanbanBoard.Api.Models;
using KanbanBoard.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace KanbanBoard.Api.Controllers;

/// <summary>Secured board API for AI agents (spec 4.2 GET /api/v1/board).</summary>
[ApiController]
[Route("api/v1/board")]
[Tags("Board")]
public sealed class BoardController : ControllerBase
{
    private readonly BoardService _board;

    public BoardController(BoardService board)
    {
        _board = board;
    }

    /// <summary>Get board metadata, columns, WIP limits and grouped work items.</summary>
    /// <remarks>
    /// <c>itemCount</c> and <c>isOverWipLimit</c> always reflect the whole board; the optional
    /// filters only narrow the <c>items</c> listed per column. Removed items are excluded.
    /// Each column lists its items in work order, as on the board: top (<c>rank</c> 1) = do first.
    /// Pass <c>product</c> (1.30.0) to see only your product's board: then the counts are that product's too.
    /// </remarks>
    /// <param name="filter">Optional filters: product, type, state, aiModified, assignedTo, program, tag, withoutTag, updatedSince.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet(Name = "getBoard")]
    [ProducesResponseType(typeof(BoardDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BoardDto>> Get([FromQuery] WorkItemQuery filter, CancellationToken ct)
        => Ok(await _board.GetBoardAsync(filter, ct));
}
