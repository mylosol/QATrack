using System.Net;
using System.Net.Http.Json;
using KanbanBoard.Api.Models;
using KanbanBoard.Tests.Infrastructure;

namespace KanbanBoard.Tests.Api;

/// <summary>1.29.0: every change on the board is an event, listed by GET /api/v1/events.</summary>
public sealed class BoardEventsApiTests : IClassFixture<KanbanApiFactory>
{
    private readonly KanbanApiFactory _factory;

    public BoardEventsApiTests(KanbanApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<int> CreateAsAgent(string title = "Event card")
    {
        var response = await _factory.CreateAgentClient().PostAsJsonAsync("/api/v1/workitems", new { title, type = "Bug" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WorkItemDto>(KanbanApiFactory.Json))!.Id;
    }

    private async Task<int> CreateAsPerson(string title, string name = "Robert")
    {
        var response = await _factory.CreateUiClient(name).PostAsJsonAsync("/api/ui/workitems", new { title, type = "Bug" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WorkItemDto>(KanbanApiFactory.Json))!.Id;
    }

    private async Task<List<BoardEventDto>> EventsFor(int id) =>
        (await _factory.CreateAgentClient().GetFromJsonAsync<BoardEventPageDto>($"/api/v1/events?workItemId={id}&top=500", KanbanApiFactory.Json))!
        .Events.ToList();

    [Fact]
    public async Task CreatedByAnAgent_SaysItWasTheAgent()
    {
        var id = await CreateAsAgent("Made by Claude");

        var created = Assert.Single(await EventsFor(id));

        Assert.Equal("workitem.created", created.Type);
        Assert.Equal(id, created.WorkItem!.Id);
        Assert.Equal("Made by Claude", created.WorkItem.Title);
        Assert.Equal(WorkItemState.New, created.WorkItem.State);
        Assert.True(created.Actor.IsAgent);
        Assert.Equal("Claude-Code-Agent-v1", created.Actor.Name);
        Assert.Equal("agent-api", created.Actor.Via);
        Assert.True(created.Id > 0);
    }

    [Fact]
    public async Task MovedByAPerson_HasFromAndTo()
    {
        var id = await CreateAsAgent();

        await _factory.CreateUiClient("Robert").PatchAsJsonAsync($"/api/ui/workitems/{id}", new { state = "Active" });

        var moved = (await EventsFor(id)).Single(e => e.Type == "workitem.moved");
        Assert.Equal(WorkItemState.New, moved.From);
        Assert.Equal(WorkItemState.Active, moved.To);
        Assert.Equal(WorkItemState.Active, moved.WorkItem!.State);
        Assert.False(moved.Actor.IsAgent);
        Assert.Equal("Robert", moved.Actor.Name);
        Assert.Equal("board", moved.Actor.Via);
        Assert.Null(moved.Fields);
    }

    [Fact]
    public async Task EditsAndAMoveTogether_AreTwoEvents_WithTheFieldsThatChanged()
    {
        var id = await CreateAsPerson("Old title");

        await _factory.CreateAgentClient().PatchAsJsonAsync($"/api/v1/workitems/{id}",
            new { title = "New title", priority = 1, state = "Resolved", tags = new[] { "ui" } });

        var events = await EventsFor(id);
        Assert.Equal(new[] { "workitem.created", "workitem.moved", "workitem.updated" }, events.Select(e => e.Type));
        var updated = events[2];
        Assert.Contains("Title", updated.Fields!);
        Assert.Contains("Priority", updated.Fields!);
        Assert.Contains("Tags", updated.Fields!);
        Assert.DoesNotContain("State", updated.Fields!);
        Assert.Equal("New title", updated.WorkItem!.Title);
        Assert.Null(updated.From);
    }

    [Fact]
    public async Task Comments_AddedEditedDeleted()
    {
        var id = await CreateAsAgent();
        var ui = _factory.CreateUiClient("Robert");
        var comment = (await (await ui.PostAsJsonAsync($"/api/ui/workitems/{id}/comments", new { text = "Looks wrong." }))
            .Content.ReadFromJsonAsync<WorkItemHistoryDto>(KanbanApiFactory.Json))!;
        await ui.PutAsJsonAsync($"/api/ui/workitems/{id}/comments/{comment.Id}", new { text = "Looks right." });

        var events = await EventsFor(id);
        Assert.Equal(new[] { "workitem.created", "comment.added", "comment.edited" }, events.Select(e => e.Type));
        Assert.All(events.Skip(1), e => Assert.Equal(comment.Id, e.HistoryId));

        await ui.DeleteAsync($"/api/ui/workitems/{id}/comments/{comment.Id}");

        events = await EventsFor(id);
        Assert.Equal("comment.deleted", events[^1].Type);
        // The comment is gone, so no event points at it any more.
        Assert.All(events, e => Assert.Null(e.HistoryId));
    }

    [Fact]
    public async Task ACommentPostedWithAMove_IsAMoveAndAComment()
    {
        var id = await CreateAsAgent();

        await _factory.CreateUiClient("Robert").PatchAsJsonAsync($"/api/ui/workitems/{id}", new { state = "Active", comment = "Starting." });

        Assert.Equal(new[] { "workitem.created", "workitem.moved", "comment.added" }, (await EventsFor(id)).Select(e => e.Type));
    }

    [Fact]
    public async Task Files_AddedAndRemoved_WithTheirName()
    {
        var id = await CreateAsAgent();
        var ui = _factory.CreateUiClient("Robert");
        var upload = new MultipartFormDataContent { { new ByteArrayContent("hello"u8.ToArray()), "file", "run.log" } };
        var file = (await (await ui.PostAsync($"/api/ui/workitems/{id}/files", upload)).Content.ReadFromJsonAsync<WorkItemFileDto>(KanbanApiFactory.Json))!;
        await ui.DeleteAsync($"/api/ui/workitems/{id}/files/{file.Id}");

        var events = await EventsFor(id);
        Assert.Equal(new[] { "workitem.created", "file.added", "file.removed" }, events.Select(e => e.Type));
        Assert.All(events.Skip(1), e => Assert.Equal("run.log", e.FileName));
        Assert.All(events.Skip(1), e => Assert.NotNull(e.HistoryId));
    }

    [Fact]
    public async Task Reordering_InTheSameColumn_IsReordered()
    {
        var first = await CreateAsAgent("First");
        var second = await CreateAsAgent("Second");

        var response = await _factory.CreateUiClient("Robert").PutAsJsonAsync($"/api/ui/workitems/{second}/position", new { beforeId = first });
        response.EnsureSuccessStatusCode();

        Assert.Equal("workitem.reordered", (await EventsFor(second))[^1].Type);
    }

    [Fact]
    public async Task InAppReports_AreFromTheReporter()
    {
        var receipt = (await (await _factory.CreateReporterClient().PostAsJsonAsync("/api/report/issues", new { title = "Crash", reporter = "Jane" }))
            .Content.ReadFromJsonAsync<ReportReceiptDto>(KanbanApiFactory.Json))!;

        var created = (await EventsFor(receipt.Id)).First();
        Assert.Equal("workitem.created", created.Type);
        Assert.Equal("in-app-report", created.Actor.Via);
        Assert.False(created.Actor.IsAgent);
    }

    [Fact]
    public async Task After_ListsOnlyNewerEvents_InPages()
    {
        var agent = _factory.CreateAgentClient();
        var start = (await agent.GetFromJsonAsync<BoardEventPageDto>("/api/v1/events?top=1", KanbanApiFactory.Json))!.LatestId;
        for (var i = 0; i < 3; i++)
        {
            await CreateAsAgent($"Paged {i}");
        }

        var page1 = (await agent.GetFromJsonAsync<BoardEventPageDto>($"/api/v1/events?after={start}&top=2", KanbanApiFactory.Json))!;
        var page2 = (await agent.GetFromJsonAsync<BoardEventPageDto>($"/api/v1/events?after={page1.Events[^1].Id}&top=2", KanbanApiFactory.Json))!;

        Assert.Equal(2, page1.Events.Count);
        Assert.True(page1.HasMore);
        Assert.True(page1.Events[0].Id > start);
        Assert.True(page1.Events[1].Id > page1.Events[0].Id);
        Assert.True(page2.Events[0].Id > page1.Events[1].Id);
        Assert.True(page1.OldestId >= 1);
        Assert.True(page1.LatestId >= page2.Events[^1].Id);
    }

    [Theory]
    [InlineData("top=0")]
    [InlineData("top=501")]
    [InlineData("after=-1")]
    public async Task BadQuery_Is400(string query)
    {
        var response = await _factory.CreateAgentClient().GetAsync($"/api/v1/events?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task NeedsTheApiKey()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/events");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OptionalFields_AreLeftOut_OfTheJson()
    {
        var id = await CreateAsAgent();

        var json = await _factory.CreateAgentClient().GetStringAsync($"/api/v1/events?workItemId={id}");

        Assert.Contains("\"type\":\"workitem.created\"", json);
        Assert.Contains("\"isAgent\":true", json);
        Assert.DoesNotContain("\"from\"", json);
        Assert.DoesNotContain("\"fields\"", json);
        Assert.DoesNotContain("\"fileName\"", json);
    }
}
