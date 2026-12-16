using KanbanBoard.Api.Models;
using KanbanBoard.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace KanbanBoard.Api.Controllers;

/// <summary>Every change on the board, in order (1.29.0): the same events the board's webhook sends.</summary>
[ApiController]
[Route("api/v1/events")]
[Tags("Events")]
public sealed class EventsController : ControllerBase
{
    private readonly BoardEventService _events;

    public EventsController(BoardEventService events)
    {
        _events = events;
    }

    /// <summary>List board events after an event id.</summary>
    /// <remarks>
    /// Every change on the board is an event with an increasing id: a card created, moved to another
    /// state, edited, reordered, commented on, or a file attached or removed. The board's webhook POSTs each
    /// one as it happens; use this to catch up on any you missed (receiver asleep or off). Pass the id of
    /// the last event you handled as <c>after</c> and repeat while <c>hasMore</c> is true. Events are kept
    /// 30 days: if <c>after</c> is older than <c>oldestId</c>, re-read the cards with
    /// GET /api/v1/workitems?updatedSince=... instead. <c>actor.isAgent</c> and <c>actor.name</c> tell you
    /// whether a change was yours. Pass <c>product</c> (1.30.0) to get only your product's events; every
    /// event's <c>workItem.product</c> says which product the card is in.
    /// </remarks>
    /// <param name="query">after (last event id handled), workItemId, product, top (1-500, default 100).</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet(Name = "listEvents")]
    [ProducesResponseType(typeof(BoardEventPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<BoardEventPageDto>> List([FromQuery] BoardEventQuery query, CancellationToken ct)
        => Ok(await _events.ListAsync(query, ct));
}
