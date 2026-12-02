using BHMHockey.Api.Security;
using BHMHockey.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace BHMHockey.Api.Controllers;

/// <summary>
/// Shows the caller which network address the server takes them to be coming
/// from. The login limits are counted per address, and behind the hosting
/// proxy that address is read from a header; if it were read wrongly every
/// caller would look like the same one, or like none. Calling this from a
/// known connection and comparing the answer settles it without reading logs.
/// For app admins and organization admins, and only ever about the caller.
/// </summary>
[ApiController]
[Route("api/auth/admin")]
[Authorize]
public class ClientAddressDiagnosticsController : ControllerBase
{
    private readonly IClientAddressResolver _clientAddress;
    private readonly IOptions<LoginSecurityOptions> _options;
    private readonly IOrganizationAdminService _organizationAdminService;

    public ClientAddressDiagnosticsController(
        IClientAddressResolver clientAddress,
        IOptions<LoginSecurityOptions> options,
        IOrganizationAdminService organizationAdminService)
    {
        _clientAddress = clientAddress;
        _options = options;
        _organizationAdminService = organizationAdminService;
    }

    public record ClientAddressResponse(
        bool Determined,          // false: per-address limits are being skipped for this caller
        string? Address,          // what the limits are counted by (an IPv6 address as its /64)
        string Header,            // the header the address is read from
        int HeaderValueCount,     // how many values that header carried on this request
        int ProxyHops);           // how many proxies the server is configured to expect

    [HttpGet("client-address")]
    public async Task<ActionResult<ClientAddressResponse>> GetClientAddress()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Unauthorized(new { message = "User ID not found in token" });
        }

        var isAppAdmin = User.FindFirst(ClaimTypes.Role)?.Value == "Admin";
        if (!isAppAdmin && !await _organizationAdminService.IsAdminOfAnyOrganizationAsync(userId))
        {
            return Forbid();
        }

        var options = _options.Value;
        var header = (options.ClientAddressHeader ?? string.Empty).Trim();
        var valueCount = header.Length == 0
            ? 0
            : Request.Headers[header]
                .SelectMany(line => (line ?? string.Empty).Split(','))
                .Count(part => part.Trim().Length > 0);

        var resolved = _clientAddress.Resolve(HttpContext);
        return Ok(new ClientAddressResponse(
            resolved != null,
            resolved?.Key,
            header,
            valueCount,
            Math.Max(1, options.ClientAddressProxyHops)));
    }
}
