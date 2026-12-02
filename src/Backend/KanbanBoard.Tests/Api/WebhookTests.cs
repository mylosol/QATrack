using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanBoard.Api.Data;
using KanbanBoard.Api.Models;
using KanbanBoard.Api.Services;
using KanbanBoard.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KanbanBoard.Tests.Api;

/// <summary>A host with an admin password, so the Settings screen can be unlocked.</summary>
public class AdminFactory : KanbanApiFactory
{
    public const string AdminPassword = "robert's admin password";

    public static readonly string AdminHash = SharedPasswordHasher.Hash(AdminPassword, iterations: 10_000);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("AccessControl:AdminPasswordHash", AdminHash);
        builder.UseSetting("AccessControl:LoginAttemptsPerMinute", "1000");
    }

    /// <summary>A browser with its own cookie jar.</summary>
    public HttpClient CreateBrowser(string name = "Robert")
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Requested-With", "QATrack");
        client.DefaultRequestHeaders.Add("X-User-Display-Name", name);
        return client;
    }

    /// <summary>A browser that has unlocked Settings.</summary>
    public async Task<HttpClient> CreateAdmin()
    {
        var client = CreateBrowser();
        var response = await client.PostAsJsonAsync("/api/ui/admin/unlock", new { password = AdminPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }
}

/// <summary>Admin host whose webhook may reach a receiver on this machine over http, retrying fast.</summary>
public sealed class LocalWebhookFactory : AdminFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Webhooks:AllowPrivateNetworks", "true");
        builder.UseSetting("Webhooks:AllowHttp", "true");
        builder.UseSetting("Webhooks:IdlePollMilliseconds", "50");
        builder.UseSetting("Webhooks:RetryDelayScale", "0.01");
        builder.UseSetting("Webhooks:TimeoutSeconds", "5");
    }
}

/// <summary>A stand-in for the agent's receiver: records every POST and answers with <see cref="Answer"/>.</summary>
public sealed class Receiver : IAsyncDisposable
{
    private readonly WebApplication _app;

    public sealed record Hit(string Body, string? Event, string? Delivery, string? Timestamp, string? Signature, string? UserAgent)
    {
        public BoardEventDto Parsed => JsonSerializer.Deserialize<BoardEventDto>(Body, KanbanApiFactory.Json)!;
    }

    private Receiver(WebApplication app)
    {
        _app = app;
    }

    public ConcurrentQueue<Hit> Hits { get; } = new();

    /// <summary>Status code for the next request (default 200).</summary>
    public Func<Hit, int> Answer { get; set; } = _ => 200;

    public string Url => _app.Urls.First() + "/hook";

    public static async Task<Receiver> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var receiver = new Receiver(app);
        app.MapPost("/hook", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var h = context.Request.Headers;
            var hit = new Hit(await reader.ReadToEndAsync(), h[WebhookSender.EventHeader], h[WebhookSender.DeliveryHeader],
                h[WebhookSender.TimestampHeader], h[WebhookSender.SignatureHeader], h.UserAgent);
            receiver.Hits.Enqueue(hit);
            context.Response.StatusCode = receiver.Answer(hit);
        });
        await app.StartAsync();
        return receiver;
    }

    /// <summary>Waits for a hit matching <paramref name="match"/>.</summary>
    public async Task<Hit> WaitFor(Func<Hit, bool> match, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            var hit = Hits.FirstOrDefault(match);
            if (hit is not null)
            {
                return hit;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("The receiver never got the expected webhook. Got: " +
                                   string.Join(" | ", Hits.Select(x => x.Event + " " + x.Delivery)));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

/// <summary>1.29.0: the board POSTs each event, signed, to the receiver set on the Settings screen.</summary>
public sealed class WebhookDeliveryTests
{
    private static async Task<(LocalWebhookFactory Factory, HttpClient Admin, string Secret)> Connect(Receiver receiver, bool enabled = true)
    {
        var factory = new LocalWebhookFactory();
        var admin = await factory.CreateAdmin();
        var secret = (await (await admin.PostAsync("/api/ui/admin/webhook/secret", null)).Content.ReadFromJsonAsync<WebhookSecretDto>(KanbanApiFactory.Json))!.Secret;
        var saved = await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = receiver.Url, enabled });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return (factory, admin, secret);
    }

    private static async Task<int> Create(KanbanApiFactory factory, string title)
    {
        var response = await factory.CreateAgentClient().PostAsJsonAsync("/api/v1/workitems", new { title, type = "Bug" });
        return (await response.Content.ReadFromJsonAsync<WorkItemDto>(KanbanApiFactory.Json))!.Id;
    }

    private static string Sign(string secret, string timestamp, string body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + "." + body))).ToLowerInvariant();

    [Fact]
    public async Task ANewCard_IsPosted_Signed()
    {
        await using var receiver = await Receiver.StartAsync();
        var (factory, _, secret) = await Connect(receiver);
        using var _f = factory;

        var id = await Create(factory, "Hello webhook");

        var hit = await receiver.WaitFor(h => h.Event == "workitem.created");
        var sent = hit.Parsed;
        Assert.Equal(id, sent.WorkItem!.Id);
        Assert.Equal("Hello webhook", sent.WorkItem.Title);
        Assert.True(sent.Actor.IsAgent);
        Assert.Equal(sent.Id.ToString(), hit.Delivery);
        Assert.Equal(Sign(secret, hit.Timestamp!, hit.Body), hit.Signature);
        Assert.InRange(long.Parse(hit.Timestamp!), DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds());
        Assert.StartsWith("QATrack-Webhook/", hit.UserAgent);
        Assert.StartsWith("whsec_", secret);
    }

    [Fact]
    public async Task EventsArrive_InOrder_AndTheLogShowsThem()
    {
        await using var receiver = await Receiver.StartAsync();
        var (factory, admin, _) = await Connect(receiver);
        using var _f = factory;

        var id = await Create(factory, "Ordered");
        await factory.CreateUiClient("Robert").PatchAsJsonAsync($"/api/ui/workitems/{id}", new { state = "Active" });
        await factory.CreateUiClient("Robert").PostAsJsonAsync($"/api/ui/workitems/{id}/comments", new { text = "On it." });

        await receiver.WaitFor(h => h.Event == "comment.added");
        var ids = receiver.Hits.Select(h => int.Parse(h.Delivery!)).ToList();
        Assert.Equal(new[] { "workitem.created", "workitem.moved", "comment.added" }, receiver.Hits.Select(h => h.Event));
        Assert.Equal(ids.OrderBy(i => i), ids);

        var settings = (await admin.GetFromJsonAsync<WebhookSettingsDto>("/api/ui/admin/webhook", KanbanApiFactory.Json))!;
        Assert.Equal(new[] { "comment.added", "workitem.moved", "workitem.created" }, settings.Deliveries.Take(3).Select(d => d.EventType));
        Assert.All(settings.Deliveries.Take(3), d => Assert.True(d.Succeeded));
        Assert.All(settings.Deliveries.Take(3), d => Assert.Equal(200, d.StatusCode));
        Assert.Equal(0, settings.Pending);
    }

    [Fact]
    public async Task NoTwoHundred_IsRetried_UntilItIs()
    {
        await using var receiver = await Receiver.StartAsync();
        var failures = 2;
        receiver.Answer = _ => Interlocked.Decrement(ref failures) >= 0 ? 500 : 204;
        var (factory, admin, _) = await Connect(receiver);
        using var _f = factory;

        await Create(factory, "Retry me");

        await receiver.WaitFor(_ => receiver.Hits.Count >= 3);
        var hits = receiver.Hits.ToList();
        Assert.All(hits, h => Assert.Equal(hits[0].Delivery, h.Delivery));

        var log = (await admin.GetFromJsonAsync<WebhookSettingsDto>("/api/ui/admin/webhook", KanbanApiFactory.Json))!.Deliveries;
        var attempts = log.Where(d => d.EventType == "workitem.created").OrderBy(d => d.Id).ToList();
        Assert.Equal(new[] { 1, 2, 3 }, attempts.Select(a => a.Attempt));
        Assert.Equal(new int?[] { 500, 500, 204 }, attempts.Select(a => a.StatusCode));
        Assert.Contains("500", attempts[0].Error);
        Assert.True(attempts[2].Succeeded);
    }

    [Fact]
    public async Task WhileOff_NothingIsSent_AndTurningItOn_SendsWhatHappened()
    {
        await using var receiver = await Receiver.StartAsync();
        var (factory, admin, _) = await Connect(receiver, enabled: false);
        using var _f = factory;

        await Create(factory, "While off");
        await Task.Delay(300);
        Assert.Empty(receiver.Hits);
        Assert.Equal(1, (await admin.GetFromJsonAsync<WebhookSettingsDto>("/api/ui/admin/webhook", KanbanApiFactory.Json))!.Pending);

        await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = receiver.Url, enabled = true });

        Assert.Equal("While off", (await receiver.WaitFor(h => h.Event == "workitem.created")).Parsed.WorkItem!.Title);
    }

    [Fact]
    public async Task ANewAddress_StartsWithTheNextChange()
    {
        await using var receiver = await Receiver.StartAsync();
        var factory = new LocalWebhookFactory();
        using var _f = factory;
        await Create(factory, "Before the webhook");
        var admin = await factory.CreateAdmin();
        await admin.PostAsync("/api/ui/admin/webhook/secret", null);
        await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = receiver.Url, enabled = true });

        await Create(factory, "After the webhook");

        await receiver.WaitFor(h => h.Event == "workitem.created");
        await Task.Delay(200);
        Assert.Equal(new[] { "After the webhook" }, receiver.Hits.Select(h => h.Parsed.WorkItem!.Title));
    }

    [Fact]
    public async Task EventsOlderThanADay_AreSkipped_WithOneLineInTheLog()
    {
        await using var receiver = await Receiver.StartAsync();
        var (factory, admin, _) = await Connect(receiver, enabled: false);
        using var _f = factory;
        var id = await Create(factory, "Old news");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KanbanDbContext>();
            foreach (var e in db.BoardEvents)
            {
                e.OccurredAt = DateTime.UtcNow.AddHours(-30);
            }

            await db.SaveChangesAsync();
        }

        await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = receiver.Url, enabled = true });
        await Create(factory, "Fresh");

        Assert.Equal("Fresh", (await receiver.WaitFor(h => h.Event == "workitem.created")).Parsed.WorkItem!.Title);
        var log = (await admin.GetFromJsonAsync<WebhookSettingsDto>("/api/ui/admin/webhook", KanbanApiFactory.Json))!.Deliveries;
        var skipped = Assert.Single(log, d => d.EventType == "skipped");
        Assert.Contains("GET /api/v1/events", skipped.Error);
        Assert.True(id > 0);
    }

    [Fact]
    public async Task SendTest_PostsAWebhookTestEvent_AndReturnsHowItWent()
    {
        await using var receiver = await Receiver.StartAsync();
        var (factory, admin, secret) = await Connect(receiver, enabled: false);
        using var _f = factory;

        var result = (await (await admin.PostAsync("/api/ui/admin/webhook/test", null)).Content.ReadFromJsonAsync<WebhookDeliveryDto>(KanbanApiFactory.Json))!;

        Assert.True(result.Succeeded);
        Assert.Equal(200, result.StatusCode);
        var hit = Assert.Single(receiver.Hits);
        Assert.Equal("webhook.test", hit.Event);
        Assert.Equal("0", hit.Delivery);
        Assert.Null(hit.Parsed.WorkItem);
        Assert.Equal("Robert", hit.Parsed.Actor.Name);
        Assert.Equal(Sign(secret, hit.Timestamp!, hit.Body), hit.Signature);
    }

    [Fact]
    public async Task SendTest_ToAReceiverThatIsDown_SaysWhy()
    {
        var receiver = await Receiver.StartAsync();
        var url = receiver.Url;
        var (factory, admin, _) = await Connect(receiver, enabled: false);
        using var _f = factory;
        await receiver.DisposeAsync();

        var result = (await (await admin.PostAsync("/api/ui/admin/webhook/test", null)).Content.ReadFromJsonAsync<WebhookDeliveryDto>(KanbanApiFactory.Json))!;

        Assert.False(result.Succeeded);
        Assert.Null(result.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.NotNull(url);
    }

    [Fact]
    public async Task TurningItOn_NeedsASecret()
    {
        using var factory = new LocalWebhookFactory();
        var admin = await factory.CreateAdmin();

        var response = await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = "https://hooks.example.com/x", enabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("signing secret", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ANewSecret_ReplacesTheOldOne()
    {
        await using var receiver = await Receiver.StartAsync();
        var (factory, admin, oldSecret) = await Connect(receiver);
        using var _f = factory;

        var newSecret = (await (await admin.PostAsync("/api/ui/admin/webhook/secret", null)).Content.ReadFromJsonAsync<WebhookSecretDto>(KanbanApiFactory.Json))!.Secret;
        await Create(factory, "Signed with the new one");

        var hit = await receiver.WaitFor(h => h.Event == "workitem.created");
        Assert.NotEqual(oldSecret, newSecret);
        Assert.Equal(Sign(newSecret, hit.Timestamp!, hit.Body), hit.Signature);
    }
}

/// <summary>1.29.0: only the admin password unlocks Settings; the secret is shown once.</summary>
public sealed class AdminSettingsTests : IClassFixture<AdminFactory>
{
    private readonly AdminFactory _factory;

    public AdminSettingsTests(AdminFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Locked_UntilTheAdminPasswordIsEntered()
    {
        var browser = _factory.CreateBrowser();
        var status = (await browser.GetFromJsonAsync<AdminStatusDto>("/api/ui/admin/status", KanbanApiFactory.Json))!;
        Assert.True(status.PasswordSet);
        Assert.False(status.Unlocked);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/ui/admin/webhook")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PutAsJsonAsync("/api/ui/admin/webhook", new { url = "https://hooks.example.com/x", enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/ui/admin/webhook/secret", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/ui/admin/webhook/test", null)).StatusCode);

        var wrong = await browser.PostAsJsonAsync("/api/ui/admin/unlock", new { password = "board password" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var right = await browser.PostAsJsonAsync("/api/ui/admin/unlock", new { password = AdminFactory.AdminPassword });
        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        var cookie = right.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("QATrack.Admin="));
        Assert.Contains("path=/api/ui/admin", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);

        Assert.True((await browser.GetFromJsonAsync<AdminStatusDto>("/api/ui/admin/status", KanbanApiFactory.Json))!.Unlocked);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/ui/admin/webhook")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/ui/admin/lock", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/ui/admin/webhook")).StatusCode);
    }

    [Fact]
    public async Task AnotherBrowser_StaysLocked()
    {
        await _factory.CreateAdmin();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateBrowser().GetAsync("/api/ui/admin/webhook")).StatusCode);
    }

    [Fact]
    public async Task Unlock_NeedsTheAntiForgeryHeader()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/ui/admin/unlock", new { password = AdminFactory.AdminPassword });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AgentKeys_CantUseSettings()
    {
        var agent = _factory.CreateAgentClient();
        agent.DefaultRequestHeaders.Add("X-Requested-With", "QATrack");
        var response = await agent.PostAsJsonAsync("/api/ui/admin/unlock", new { password = AdminFactory.AdminPassword });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TheSecret_IsShownOnce_ThenNeverReturned()
    {
        var admin = await _factory.CreateAdmin();

        var secret = (await (await admin.PostAsync("/api/ui/admin/webhook/secret", null)).Content.ReadFromJsonAsync<WebhookSecretDto>(KanbanApiFactory.Json))!;
        var json = await admin.GetStringAsync("/api/ui/admin/webhook");

        Assert.Matches("^whsec_[A-Za-z0-9_-]{43}$", secret.Secret);
        Assert.DoesNotContain(secret.Secret, json);
        Assert.Contains("\"secretSet\":true", json);
    }

    [Theory]
    [InlineData("http://hooks.example.com/qatrack", "https://")]
    [InlineData("ftp://hooks.example.com/qatrack", "https://")]
    [InlineData("hooks.example.com/qatrack", "full address")]
    [InlineData("https://user:pass@hooks.example.com/qatrack", "user name")]
    [InlineData("https://localhost/qatrack", "private")]
    [InlineData("https://127.0.0.1/qatrack", "private")]
    [InlineData("https://10.0.0.5/qatrack", "private")]
    [InlineData("https://192.168.1.10/qatrack", "private")]
    [InlineData("https://169.254.169.254/latest/meta-data", "private")]
    [InlineData("https://[::1]/qatrack", "private")]
    public async Task BadAddresses_AreRefused(string url, string because)
    {
        var admin = await _factory.CreateAdmin();

        var response = await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url, enabled = false });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(because, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task APublicHttpsAddress_IsSaved()
    {
        var admin = await _factory.CreateAdmin();

        var saved = (await (await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = " https://hooks.example.com/qatrack ", enabled = false }))
            .Content.ReadFromJsonAsync<WebhookSettingsDto>(KanbanApiFactory.Json))!;

        Assert.Equal("https://hooks.example.com/qatrack", saved.Url);
        Assert.False(saved.Enabled);
        Assert.NotNull(saved.UpdatedAt);
    }

    [Fact]
    public async Task TurningItOn_NeedsAnAddress()
    {
        var admin = await _factory.CreateAdmin();
        var response = await admin.PutAsJsonAsync("/api/ui/admin/webhook", new { url = "", enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

/// <summary>Without an admin password on the server, Settings can't be unlocked at all.</summary>
public sealed class AdminNotSetUpTests : IClassFixture<KanbanApiFactory>
{
    private readonly KanbanApiFactory _factory;

    public AdminNotSetUpTests(KanbanApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SettingsStayLocked_AndSayHowToSetThePassword()
    {
        var ui = _factory.CreateUiClient("Robert");

        var status = (await ui.GetFromJsonAsync<AdminStatusDto>("/api/ui/admin/status", KanbanApiFactory.Json))!;
        var unlock = await ui.PostAsJsonAsync("/api/ui/admin/unlock", new { password = "anything at all" });
        var webhook = await ui.GetAsync("/api/ui/admin/webhook");

        Assert.False(status.PasswordSet);
        Assert.Equal(HttpStatusCode.Forbidden, unlock.StatusCode);
        Assert.Contains("set-admin-password", await unlock.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, webhook.StatusCode);
    }
}

/// <summary>With a board password too, Settings also need the board sign-in.</summary>
public sealed class AdminBehindBoardPasswordTests : IClassFixture<AdminBehindBoardPasswordTests.Factory>
{
    public sealed class Factory : AdminFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("AccessControl:SharedPasswordHash", PasswordProtectedFactory.Hash);
        }
    }

    private readonly Factory _factory;

    public AdminBehindBoardPasswordTests(Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TheAdminPasswordAlone_IsNotEnough()
    {
        var browser = _factory.CreateBrowser();

        var unlock = await browser.PostAsJsonAsync("/api/ui/admin/unlock", new { password = AdminFactory.AdminPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, unlock.StatusCode);
        Assert.Contains("Sign-in required", await unlock.Content.ReadAsStringAsync());

        await browser.PostAsJsonAsync("/api/auth/login", new { password = PasswordProtectedFactory.Password });
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/api/ui/admin/unlock", new { password = AdminFactory.AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/ui/admin/webhook")).StatusCode);
    }
}

/// <summary>Unit checks of the sender's address rules and signature.</summary>
public sealed class WebhookSenderTests
{
    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("104.16.0.1", true)]
    [InlineData("2606:4700::1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    public void IsPublic(string address, bool expected) =>
        Assert.Equal(expected, WebhookSender.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void Sign_IsHmacSha256_OfTimestampDotBody()
    {
        // Computed independently: Python hmac.new(b'whsec_test', b'1764700000.{"id":1}', sha256).hexdigest()
        Assert.Equal("sha256=6df3ef804cbbb07f5b6122ab34767a81819029cf8e67d31c18e1f72c99f6e0f4",
            WebhookSender.Sign("whsec_test", 1764700000, "{\"id\":1}"));
    }

    [Fact]
    public void Validate_AllowsHttpAndPrivate_OnlyWhenConfigured()
    {
        Assert.NotNull(WebhookSender.Validate("http://127.0.0.1:5000/hook", new WebhookOptions()));
        Assert.Null(WebhookSender.Validate("http://127.0.0.1:5000/hook", new WebhookOptions { AllowHttp = true, AllowPrivateNetworks = true }));
        Assert.Null(WebhookSender.Validate("https://agent.xmlbridge.work/qatrack", new WebhookOptions()));
    }
}
