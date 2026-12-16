using System.Net;
using System.Net.Http.Json;
using KanbanBoard.Api.Models;
using KanbanBoard.Tests.Infrastructure;

namespace KanbanBoard.Tests.Api;

/// <summary>
/// 1.30.0: the board is split into products (ProveOut/CallOut and ReadOut). Every card
/// belongs to one; the board shows one at a time and agents filter by it.
/// </summary>
public sealed class ProductApiTests : IClassFixture<KanbanApiFactory>
{
    private const string ProveOutCallOut = "ProveOut/CallOut";
    private const string ReadOut = "ReadOut";

    private readonly KanbanApiFactory _factory;

    public ProductApiTests(KanbanApiFactory factory)
    {
        _factory = factory;
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}"[..20];

    private async Task<WorkItemDto> AgentCreate(object body)
    {
        var response = await _factory.CreateAgentClient().PostAsJsonAsync("/api/v1/workitems", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkItemDto>(KanbanApiFactory.Json))!;
    }

    private async Task<WorkItemDto> PersonCreate(object body)
    {
        var response = await _factory.CreateUiClient("Robert").PostAsJsonAsync("/api/ui/workitems", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkItemDto>(KanbanApiFactory.Json))!;
    }

    private async Task<List<WorkItemDto>> AgentList(string query) =>
        (await _factory.CreateAgentClient().GetFromJsonAsync<List<WorkItemDto>>($"/api/v1/workitems?{query}", KanbanApiFactory.Json))!;

    [Fact]
    public async Task Products_AreProveOutCallOut_ThenReadOut_EachWithItsPrograms()
    {
        var products = (await _factory.CreateAgentClient().GetFromJsonAsync<List<ProductDto>>("/api/v1/products", KanbanApiFactory.Json))!;

        Assert.Equal(new[] { ProveOutCallOut, ReadOut }, products.Select(p => p.Name));
        Assert.Equal(new[] { "ProveOut", "CallOut" }, products[0].Programs.Take(2));
        Assert.Contains(ReadOut, products[1].Programs);
        // The board's switcher reads the same list.
        var forBoard = (await _factory.CreateUiClient().GetFromJsonAsync<List<ProductDto>>("/api/ui/products", KanbanApiFactory.Json))!;
        Assert.Equal(products.Select(p => p.Name), forBoard.Select(p => p.Name));
    }

    [Fact]
    public async Task Create_WithoutAProduct_GoesToProveOutCallOut_AndWithOne_ToThatProduct()
    {
        Assert.Equal(ProveOutCallOut, (await AgentCreate(new { title = "No product", type = "Bug" })).Product);
        // Case-insensitive; a program name stands for its product.
        Assert.Equal(ReadOut, (await AgentCreate(new { title = "For ReadOut", type = "Bug", product = "readout" })).Product);
        Assert.Equal(ProveOutCallOut, (await AgentCreate(new { title = "Via program name", type = "Bug", product = "CallOut" })).Product);
        Assert.Equal(ReadOut, (await PersonCreate(new { title = "From the ReadOut board", type = "Task", product = ReadOut })).Product);
    }

    [Fact]
    public async Task Create_WithAProgram_LandsInTheProgramsProduct_AndAMismatchIs400()
    {
        var card = await AgentCreate(new { title = "ReadOut program", type = "Bug", program = "ReadOut" });
        Assert.Equal(ReadOut, card.Product);
        Assert.Equal("ReadOut", card.Program);

        var mismatch = await _factory.CreateAgentClient().PostAsJsonAsync("/api/v1/workitems",
            new { title = "Wrong", type = "Bug", product = ProveOutCallOut, program = "ReadOut" });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Contains("part of ReadOut", await mismatch.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnUnknownProduct_Is400_AndNamesTheProducts()
    {
        var create = await _factory.CreateAgentClient().PostAsJsonAsync("/api/v1/workitems", new { title = "x", type = "Bug", product = "WriteOut" });
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        var body = await create.Content.ReadAsStringAsync();
        Assert.Contains("Unknown product 'WriteOut'", body);
        Assert.Contains("ProveOut/CallOut, ReadOut", body);

        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.CreateAgentClient().GetAsync("/api/v1/workitems?product=WriteOut")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.CreateAgentClient().GetAsync("/api/v1/board?product=WriteOut")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.CreateAgentClient().GetAsync("/api/v1/events?product=WriteOut")).StatusCode);
    }

    [Fact]
    public async Task ProductFilter_ListsOnlyThatProduct_AndRanksAreCountedPerProduct()
    {
        var tag = Unique("split");
        // Interleaved, same column and priority: the ranks of each product must still run 1, 2, 3...
        var a = await AgentCreate(new { title = "PO 1", type = "Bug", priority = 1, tags = new[] { tag } });
        var b = await AgentCreate(new { title = "RO 1", type = "Bug", priority = 1, tags = new[] { tag }, product = ReadOut });
        var c = await AgentCreate(new { title = "PO 2", type = "Bug", priority = 1, tags = new[] { tag } });
        var d = await AgentCreate(new { title = "RO 2", type = "Bug", priority = 1, tags = new[] { tag }, product = ReadOut });

        var readOut = await AgentList($"product=ReadOut&tag={tag}");
        Assert.Equal(new[] { b.Id, d.Id }, readOut.Select(w => w.Id));
        var proveOut = await AgentList($"product={Uri.EscapeDataString(ProveOutCallOut)}&tag={tag}");
        Assert.Equal(new[] { a.Id, c.Id }, proveOut.Select(w => w.Id));

        foreach (var product in new[] { ReadOut, ProveOutCallOut })
        {
            var column = await AgentList($"product={Uri.EscapeDataString(product)}&state=New&top=1000");
            Assert.All(column, w => Assert.Equal(product, w.Product));
            Assert.Equal(Enumerable.Range(1, column.Count).Select(i => (int?)i), column.Select(w => w.Rank));
        }
    }

    [Fact]
    public async Task Board_ForAProduct_ShowsOnlyItsCards_AndCountsOnlyThem()
    {
        await PersonCreate(new { title = "RO board card", type = "Bug", product = ReadOut });
        await PersonCreate(new { title = "PO board card", type = "Bug" });

        var board = (await _factory.CreateUiClient().GetFromJsonAsync<BoardDto>("/api/ui/board?product=ReadOut", KanbanApiFactory.Json))!;

        var cards = board.Columns.SelectMany(c => c.Items).ToList();
        Assert.NotEmpty(cards);
        Assert.All(cards, w => Assert.Equal(ReadOut, w.Product));
        Assert.All(board.Columns, c => Assert.Equal(c.Items.Count, c.ItemCount));
        Assert.Equal(ReadOut, board.Metadata.Product);
        Assert.Equal(new[] { ProveOutCallOut, ReadOut }, board.Metadata.Products.Select(p => p.Name));
        Assert.Equal(cards.Count, board.Metadata.Products.Single(p => p.Name == ReadOut).ItemCount);

        var all = (await _factory.CreateUiClient().GetFromJsonAsync<BoardDto>("/api/ui/board", KanbanApiFactory.Json))!;
        Assert.Null(all.Metadata.Product);
        Assert.Equal(all.Metadata.Products.Sum(p => p.ItemCount), all.Columns.Sum(c => c.ItemCount));
    }

    [Fact]
    public async Task DiscussionCounts_AreThoseOfTheProduct()
    {
        var card = await PersonCreate(new { title = "Question for the ReadOut agent", type = "Bug", product = ReadOut });
        await _factory.CreateUiClient("Robert").PostAsJsonAsync($"/api/ui/workitems/{card.Id}/comments", new { text = "Can you look?" });

        var readOut = (await _factory.CreateUiClient().GetFromJsonAsync<BoardDto>("/api/ui/board?product=ReadOut", KanbanApiFactory.Json))!;
        var proveOut = (await _factory.CreateUiClient().GetFromJsonAsync<BoardDto>($"/api/ui/board?product={Uri.EscapeDataString(ProveOutCallOut)}", KanbanApiFactory.Json))!;

        Assert.Equal(readOut.Metadata.Products.Single(p => p.Name == ReadOut).AwaitingAgentCount, readOut.Metadata.AwaitingAgentCount);
        Assert.Equal(proveOut.Metadata.Products.Single(p => p.Name == ProveOutCallOut).AwaitingAgentCount, proveOut.Metadata.AwaitingAgentCount);
        Assert.True(readOut.Metadata.AwaitingAgentCount >= 1);
        var awaiting = await AgentList("product=ReadOut&discussion=AwaitingAgent&top=1000");
        Assert.Contains(awaiting, w => w.Id == card.Id);
        Assert.DoesNotContain(await AgentList($"product={Uri.EscapeDataString(ProveOutCallOut)}&discussion=AwaitingAgent&top=1000"), w => w.Id == card.Id);
    }

    [Fact]
    public async Task MovingACard_ToAnotherProduct_IsInHistory_IsAnEvent_AndDropsTheOldProgram()
    {
        var card = await AgentCreate(new { title = "Belongs to ReadOut really", type = "Bug", program = "ProveOut" });
        Assert.Equal(ProveOutCallOut, card.Product);

        var response = await _factory.CreateUiClient("Robert").PatchAsJsonAsync($"/api/ui/workitems/{card.Id}", new { product = ReadOut });
        response.EnsureSuccessStatusCode();
        var moved = (await response.Content.ReadFromJsonAsync<WorkItemDto>(KanbanApiFactory.Json))!;

        Assert.Equal(ReadOut, moved.Product);
        Assert.Null(moved.Program);
        var entry = moved.History!.Last();
        Assert.Equal(new FieldChange(ProveOutCallOut, ReadOut), entry.ChangedFields["Product"]);
        Assert.Equal(new FieldChange("ProveOut", null), entry.ChangedFields["Program"]);

        var events = (await _factory.CreateAgentClient().GetFromJsonAsync<BoardEventPageDto>(
            $"/api/v1/events?workItemId={card.Id}&top=500", KanbanApiFactory.Json))!.Events;
        Assert.Equal(ProveOutCallOut, events[0].WorkItem!.Product);
        var update = events.Last(e => e.Type == BoardEventTypes.Updated);
        Assert.Contains("Product", update.Fields!);
        Assert.Equal(ReadOut, update.WorkItem!.Product);
    }

    [Fact]
    public async Task ABlankProduct_OnAnUpdate_Is400()
    {
        var card = await AgentCreate(new { title = "Stays put", type = "Bug" });
        var response = await _factory.CreateAgentClient().PatchAsJsonAsync($"/api/v1/workitems/{card.Id}", new { product = " " });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Events_ForAProduct_AreOnlyAboutItsCards()
    {
        var agent = _factory.CreateAgentClient();
        var start = (await agent.GetFromJsonAsync<BoardEventPageDto>("/api/v1/events?top=1", KanbanApiFactory.Json))!.LatestId;
        var readOut = await AgentCreate(new { title = "RO event", type = "Bug", product = ReadOut });
        var proveOut = await AgentCreate(new { title = "PO event", type = "Bug" });

        var events = (await agent.GetFromJsonAsync<BoardEventPageDto>($"/api/v1/events?after={start}&product=readout&top=500", KanbanApiFactory.Json))!.Events;

        Assert.All(events, e => Assert.Equal(ReadOut, e.WorkItem!.Product));
        Assert.Contains(events, e => e.WorkItem!.Id == readOut.Id && e.Type == BoardEventTypes.Created);
        Assert.DoesNotContain(events, e => e.WorkItem!.Id == proveOut.Id);
    }

    [Fact]
    public async Task AnInAppReport_FromReadOut_LandsOnTheReadOutBoard()
    {
        var response = await _factory.CreateReporterClient().PostAsJsonAsync("/api/report/issues",
            new { title = "Reading shows the wrong unit", program = "ReadOut", programVersion = "0.3.0" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var receipt = (await response.Content.ReadFromJsonAsync<ReportReceiptDto>(KanbanApiFactory.Json))!;

        var card = (await _factory.CreateAgentClient().GetFromJsonAsync<WorkItemDto>($"/api/v1/workitems/{receipt.Id}", KanbanApiFactory.Json))!;
        Assert.Equal(ReadOut, card.Product);
    }

    [Fact]
    public async Task DroppingACard_AmongAnotherProductsCards_IsRefused()
    {
        var readOut = await PersonCreate(new { title = "RO drop", type = "Bug", priority = 2 });
        await _factory.CreateUiClient().PatchAsJsonAsync($"/api/ui/workitems/{readOut.Id}", new { product = ReadOut });
        var proveOut = await PersonCreate(new { title = "PO neighbour", type = "Bug", priority = 2 });

        var response = await _factory.CreateUiClient().PutAsJsonAsync($"/api/ui/workitems/{readOut.Id}/position",
            new { state = "New", afterId = proveOut.Id, beforeId = (int?)null });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Search_ForAProduct_FindsOnlyItsCases()
    {
        var word = Unique("zebra");
        var readOut = await PersonCreate(new { title = $"Find {word} here", type = "Bug", product = ReadOut });
        var proveOut = await PersonCreate(new { title = $"And {word} there", type = "Bug" });

        var results = (await _factory.CreateUiClient().GetFromJsonAsync<SearchResultsDto>($"/api/ui/search?q={word}&product=ReadOut", KanbanApiFactory.Json))!;

        Assert.Equal(new[] { readOut.Id }, results.Results.Select(r => r.Id));
        var everywhere = (await _factory.CreateUiClient().GetFromJsonAsync<SearchResultsDto>($"/api/ui/search?q={word}", KanbanApiFactory.Json))!;
        Assert.Equal(new[] { readOut.Id, proveOut.Id }.Order(), everywhere.Results.Select(r => r.Id).Order());
    }

    [Fact]
    public async Task ANewProgram_CanBePartOfReadOut()
    {
        var name = Unique("Meter");
        var response = await _factory.CreateAgentClient().PostAsJsonAsync("/api/v1/programs", new { name, product = ReadOut });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(ReadOut, (await response.Content.ReadFromJsonAsync<ProgramDto>(KanbanApiFactory.Json))!.Product);

        // Its name now works as the product, and cards filed under it land in ReadOut.
        Assert.Equal(ReadOut, (await AgentCreate(new { title = "Via the new program", type = "Bug", program = name })).Product);
    }
}
