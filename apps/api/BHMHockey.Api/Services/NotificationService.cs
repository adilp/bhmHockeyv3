using BHMHockey.Api.Data;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace BHMHockey.Api.Services;

public class NotificationService : INotificationService
{
    private readonly AppDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly ILogger<NotificationService> _logger;
    private readonly HttpClient _httpClient;
    private readonly INotificationPersistenceService _persistenceService;
    private const string ExpoPushUrl = "https://exp.host/--/api/v2/push/send";

    public NotificationService(
        AppDbContext context,
        IConfiguration configuration,
        ILogger<NotificationService> logger,
        IHttpClientFactory httpClientFactory,
        INotificationPersistenceService persistenceService)
    {
        _context = context;
        _configuration = configuration;
        _logger = logger;
        _httpClient = httpClientFactory.CreateClient("ExpoPush");
        _persistenceService = persistenceService;
    }

    public async Task SendPushNotificationAsync(
        string pushToken,
        string title,
        string body,
        object? data = null,
        Guid? userId = null,
        string? type = null,
        Guid? organizationId = null,
        Guid? eventId = null)
    {
        // Send push notification
        await SendBatchPushNotificationsAsync(new List<string> { pushToken }, title, body, data);

        // Persist to database if userId is provided
        if (userId.HasValue && !string.IsNullOrEmpty(type))
        {
            try
            {
                var dataDict = ConvertToDataDictionary(data);
                await _persistenceService.CreateAsync(
                    userId.Value,
                    type,
                    title,
                    body,
                    dataDict,
                    organizationId,
                    eventId);
            }
            catch (Exception ex)
            {
                // Don't fail the push notification if persistence fails
                _logger.LogError(ex, "Failed to persist notification for user {UserId}", userId);
            }
        }
    }

    private static Dictionary<string, string>? ConvertToDataDictionary(object? data)
    {
        if (data == null) return null;

        try
        {
            var json = JsonSerializer.Serialize(data);
            var dict = JsonSerializer.Deserialize<Dictionary<string, object>>(json);
            return dict?.ToDictionary(k => k.Key, v => v.Value?.ToString() ?? string.Empty);
        }
        catch
        {
            return null;
        }
    }

    public async Task SendBatchPushNotificationsAsync(List<string> pushTokens, string title, string body, object? data = null)
    {
        if (!pushTokens.Any())
        {
            _logger.LogInformation("No push tokens to send notifications to");
            return;
        }

        // Filter to only valid Expo push tokens
        var validTokens = pushTokens.Where(t => t.StartsWith("ExponentPushToken[")).Distinct().ToList();
        if (!validTokens.Any())
        {
            _logger.LogWarning("No valid Expo push tokens found in batch of {Count}", pushTokens.Count);
            return;
        }

        // Callers hand over one token per account. An account can be signed in
        // on several devices, so add the rest of each account's devices.
        validTokens = await IncludeAccountsOtherDevicesAsync(validTokens);

        _logger.LogInformation("Sending push notification to {Count} devices: {Title}", validTokens.Count, title);

        // Add Expo access token if configured
        var expoAccessToken = _configuration["Expo:AccessToken"];
        if (!string.IsNullOrEmpty(expoAccessToken))
        {
            _httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", expoAccessToken);
        }

        // Expo refuses a request carrying more than 100 messages, so a large
        // send goes out in several requests. One failing does not stop the rest.
        foreach (var chunk in validTokens.Chunk(MaxMessagesPerRequest))
        {
            // Build notification messages for each token
            var messages = chunk.Select(token => new
            {
                to = token,
                title = title,
                body = body,
                data = data,
                sound = "default",
                priority = "high"
            }).ToList();

            try
            {
                var json = JsonSerializer.Serialize(messages);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.PostAsync(ExpoPushUrl, content);
                var responseBody = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("Successfully sent {Count} push notifications", messages.Count);
                }
                else
                {
                    _logger.LogError("Failed to send {Count} push notifications. Status: {Status}, Response: {Response}",
                        messages.Count, response.StatusCode, responseBody);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending {Count} push notifications to Expo API", messages.Count);
            }
        }
    }

    /// <summary>Expo's limit on messages in one push request.</summary>
    public const int MaxMessagesPerRequest = 100;

    /// <summary>
    /// Each token given, plus every other device of the account that owns it
    /// (see <see cref="DevicePushTokens"/>). A token no account is recorded
    /// against is kept as it is. A failed lookup never stops the send.
    /// </summary>
    private async Task<List<string>> IncludeAccountsOtherDevicesAsync(List<string> tokens)
    {
        try
        {
            var ownerIds = await _context.DevicePushTokens
                .Where(d => tokens.Contains(d.Token))
                .Select(d => d.UserId)
                .Distinct()
                .ToListAsync();
            if (ownerIds.Count == 0)
            {
                return tokens;
            }

            var deviceTokens = await _context.DevicePushTokens
                .Where(d => ownerIds.Contains(d.UserId))
                .Select(d => d.Token)
                .ToListAsync();

            return tokens
                .Concat(deviceTokens.Where(t => t.StartsWith("ExponentPushToken[")))
                .Distinct()
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not look up accounts' other devices; sending to the tokens given");
            return tokens;
        }
    }

    public async Task NotifyOrganizationSubscribersAsync(
        Guid organizationId,
        string title,
        string body,
        object? data = null,
        string? type = null,
        Guid? eventId = null)
    {
        // Get all subscribers with notifications enabled
        var subscribers = await _context.OrganizationSubscriptions
            .Include(s => s.User)
            // A deleted account keeps its membership but is told nothing
            .Where(s => s.OrganizationId == organizationId && s.NotificationEnabled && s.User.IsActive)
            .Select(s => new { s.UserId, s.User.PushToken })
            .ToListAsync();

        var pushTokens = subscribers
            .Where(s => !string.IsNullOrEmpty(s.PushToken))
            .Select(s => s.PushToken!)
            .ToList();

        _logger.LogInformation("Found {Count} subscribers ({PushCount} with push tokens) for organization {OrgId}",
            subscribers.Count, pushTokens.Count, organizationId);

        // Send push notifications to those with tokens
        if (pushTokens.Any())
        {
            await SendBatchPushNotificationsAsync(pushTokens, title, body, data);
        }

        // Persist notifications for ALL subscribers (even those without push tokens)
        if (!string.IsNullOrEmpty(type) && subscribers.Any())
        {
            try
            {
                var dataDict = ConvertToDataDictionary(data);
                var userIds = subscribers.Select(s => s.UserId);
                await _persistenceService.CreateBatchAsync(
                    userIds,
                    type,
                    title,
                    body,
                    dataDict,
                    organizationId,
                    eventId);
            }
            catch (Exception ex)
            {
                // Don't fail if persistence fails
                _logger.LogError(ex, "Failed to persist notifications for organization {OrgId}", organizationId);
            }
        }
    }
}
