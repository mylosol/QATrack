using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KanbanBoard.Api.Models;
using Microsoft.Extensions.Options;

namespace KanbanBoard.Api.Services;

/// <summary>Webhook settings from configuration (1.29.0); the URL and secret themselves live in the database.</summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    /// <summary>
    /// Lets webhooks reach private and local addresses (10.x, 192.168.x, localhost...). Off in
    /// production so the board can't be used to probe the server's own network; tests turn it on.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Allows plain http:// receivers (tests only); production needs https://.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>How long each POST may take.</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>How often the sender looks for new events while idle.</summary>
    public int IdlePollMilliseconds { get; set; } = 1000;

    /// <summary>Scales <see cref="WebhookDefaults.RetryDelays"/> (tests use a small value).</summary>
    public double RetryDelayScale { get; set; } = 1.0;
}

/// <summary>Result of one POST to the receiver.</summary>
public sealed record WebhookSendResult(bool Succeeded, int? StatusCode, string? Error, int DurationMs);

/// <summary>
/// Sends one signed event to the receiver (1.29.0). The body is the event's
/// JSON; <c>X-QATrack-Signature</c> is <c>sha256=</c> + hex HMAC-SHA256 of
/// <c>"{X-QATrack-Timestamp}.{body}"</c> with the shared secret.
/// </summary>
public sealed class WebhookSender
{
    public const string HttpClientName = "webhooks";
    public const string EventHeader = "X-QATrack-Event";
    public const string DeliveryHeader = "X-QATrack-Delivery";
    public const string TimestampHeader = "X-QATrack-Timestamp";
    public const string SignatureHeader = "X-QATrack-Signature";

    /// <summary>The same JSON shape as the API: camelCase, enums as names.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IHttpClientFactory _http;
    private readonly TimeProvider _clock;

    public WebhookSender(IHttpClientFactory http, TimeProvider clock)
    {
        _http = http;
        _clock = clock;
    }

    /// <summary>The signature header value for a body sent at <paramref name="timestamp"/> (Unix seconds).</summary>
    public static string Sign(string secret, long timestamp, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body));
        return "sha256=" + Convert.ToHexString(mac).ToLowerInvariant();
    }

    /// <summary>POSTs the event; never throws for a failed delivery (that's in the result).</summary>
    public async Task<WebhookSendResult> SendAsync(string url, string secret, BoardEventDto boardEvent, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(boardEvent, Json);
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds();
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(EventHeader, boardEvent.Type);
        request.Headers.Add(DeliveryHeader, boardEvent.Id.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(SignatureHeader, Sign(secret, timestamp, body));

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await _http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            return response.IsSuccessStatusCode
                ? new WebhookSendResult(true, status, null, Elapsed())
                : new WebhookSendResult(false, status, $"The receiver answered {status} {response.ReasonPhrase}.".Trim(), Elapsed());
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new WebhookSendResult(false, null, "No answer in time (the receiver took too long).", Elapsed());
        }
        catch (HttpRequestException ex)
        {
            return new WebhookSendResult(false, null, Trim(ex.InnerException is PrivateAddressException ? ex.InnerException.Message : ex.Message), Elapsed());
        }

        int Elapsed() => (int)watch.ElapsedMilliseconds;
    }

    /// <summary>Why a URL can't be a webhook address, or null when it can.</summary>
    public static string? Validate(string url, WebhookOptions options)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return "Enter a full address, like https://hooks.example.com/qatrack.";
        }

        if (uri.Scheme != Uri.UriSchemeHttps && !(options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp))
        {
            return "The address must start with https://.";
        }

        if (uri.UserInfo.Length > 0)
        {
            return "Leave the user name and password out of the address.";
        }

        if (!options.AllowPrivateNetworks &&
            (uri.IsLoopback || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && !IsPublic(ip))))
        {
            return "That is a private or local address. Webhooks only go to public addresses.";
        }

        return null;
    }

    /// <summary>True for an address on the public internet (not loopback, private, link-local, CGNAT or multicast).</summary>
    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return false;
        }

        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224 ||
                     (b[0] == 100 && b[1] is >= 64 and <= 127) ||
                     (b[0] == 169 && b[1] == 254) ||
                     (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                     (b[0] == 192 && b[1] == 168) ||
                     (b[0] == 192 && b[1] == 0 && b[2] == 0) ||
                     (b[0] == 198 && b[1] is 18 or 19));
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !(ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast ||
                     (b[0] & 0xFE) == 0xFC);
        }

        return false;
    }

    /// <summary>
    /// The handler behind the webhook client: no redirects, and every connection
    /// goes to a public address - checked after DNS, so a name can't point at the
    /// server's own network.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(IOptionsMonitor<WebhookOptions> options) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var allowed = options.CurrentValue.AllowPrivateNetworks ? addresses : addresses.Where(IsPublic).ToArray();
            if (allowed.Length == 0)
            {
                throw new PrivateAddressException(context.DnsEndPoint.Host);
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    private static string Trim(string message) => message.Length <= 300 ? message : message[..300];

    private sealed class PrivateAddressException : Exception
    {
        public PrivateAddressException(string host)
            : base($"{host} is a private or local address. Webhooks only go to public addresses.")
        {
        }
    }
}
