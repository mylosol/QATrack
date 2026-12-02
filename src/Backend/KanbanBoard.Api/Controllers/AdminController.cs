using System.Security.Claims;
using KanbanBoard.Api.Middleware;
using KanbanBoard.Api.Models;
using KanbanBoard.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace KanbanBoard.Api.Controllers;

/// <summary>
/// The Settings screen (1.29.0): unlocked with the admin password, which only
/// the server's operator can set (<c>sudo qatrack-admin set-admin-password</c>).
/// Holds the webhook: address, signing secret, test and delivery log.
/// </summary>
[ApiController]
[Route("api/ui/admin")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class AdminController : ControllerBase
{
    private readonly IOptionsMonitor<AccessControlOptions> _options;
    private readonly WebhookSettingsService _webhook;
    private readonly IActorContext _actor;
    private readonly ILogger<AdminController> _logger;

    public AdminController(IOptionsMonitor<AccessControlOptions> options, WebhookSettingsService webhook,
        IActorContext actor, ILogger<AdminController> logger)
    {
        _options = options;
        _webhook = webhook;
        _actor = actor;
        _logger = logger;
    }

    /// <summary>Whether an admin password is set and whether this browser has unlocked Settings.</summary>
    [HttpGet("status")]
    public async Task<ActionResult<AdminStatusDto>> Status()
    {
        Response.Headers.CacheControl = "no-store";
        var set = _options.CurrentValue.IsAdminConfigured;
        var unlocked = set && (await HttpContext.AuthenticateAsync(AccessControlDefaults.AdminScheme)).Succeeded;
        return new AdminStatusDto { PasswordSet = set, Unlocked = unlocked };
    }

    /// <summary>Unlocks Settings in this browser for <see cref="AccessControlOptions.AdminSessionMinutes"/> minutes.</summary>
    [HttpPost("unlock")]
    [EnableRateLimiting(AccessControlDefaults.LoginRateLimitPolicy)]
    public async Task<IActionResult> Unlock([FromBody] AdminUnlockRequest request)
    {
        var options = _options.CurrentValue;
        if (!options.IsAdminConfigured)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "No admin password",
                detail: "Settings are locked until an admin password is set on the server: sudo qatrack-admin set-admin-password");
        }

        if (!SharedPasswordHasher.Verify(request.Password, options.AdminPasswordHash))
        {
            _logger.LogWarning("Failed admin unlock from {Remote}.", HttpContext.Connection.RemoteIpAddress);
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Incorrect password",
                detail: "That admin password is not correct.");
        }

        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.Name, "QATrack admin"),
                new Claim(AdminSessionValidator.PasswordVersionClaim, SharedPasswordHasher.Fingerprint(options.AdminPasswordHash)),
            },
            AccessControlDefaults.AdminScheme);
        await HttpContext.SignInAsync(AccessControlDefaults.AdminScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = true });
        _logger.LogInformation("Settings unlocked by {Name} from {Remote}.", _actor.DisplayName, HttpContext.Connection.RemoteIpAddress);
        return NoContent();
    }

    /// <summary>Locks Settings again in this browser.</summary>
    [HttpPost("lock")]
    public async Task<IActionResult> Lock()
    {
        await HttpContext.SignOutAsync(AccessControlDefaults.AdminScheme);
        return NoContent();
    }

    /// <summary>The webhook's address, whether it's on, and recent deliveries.</summary>
    [HttpGet("webhook")]
    [RequireAdmin]
    public async Task<ActionResult<WebhookSettingsDto>> GetWebhook(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return await _webhook.GetAsync(ct);
    }

    /// <summary>Saves the webhook's address and whether it sends.</summary>
    [HttpPut("webhook")]
    [RequireAdmin]
    public async Task<ActionResult<WebhookSettingsDto>> UpdateWebhook([FromBody] UpdateWebhookRequest request, CancellationToken ct)
    {
        var result = await _webhook.UpdateAsync(request, ct);
        _logger.LogInformation("Webhook settings changed by {Name}: {Url}, {State}.", _actor.DisplayName,
            result.Url ?? "(no address)", result.Enabled ? "on" : "off");
        return result;
    }

    /// <summary>Makes a new signing secret (the old one stops working at once). Returned this once only.</summary>
    [HttpPost("webhook/secret")]
    [RequireAdmin]
    public async Task<ActionResult<WebhookSecretDto>> NewSecret(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var secret = await _webhook.NewSecretAsync(ct);
        _logger.LogInformation("New webhook signing secret made by {Name}.", _actor.DisplayName);
        return secret;
    }

    /// <summary>Sends a webhook.test event now and returns how it went.</summary>
    [HttpPost("webhook/test")]
    [RequireAdmin]
    public async Task<ActionResult<WebhookDeliveryDto>> SendTest(CancellationToken ct) =>
        await _webhook.SendTestAsync(_actor.DisplayName, ct);
}
