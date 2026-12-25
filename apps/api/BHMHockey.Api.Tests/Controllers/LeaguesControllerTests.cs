using System.Security.Claims;
using BHMHockey.Api.Controllers;
using BHMHockey.Api.Models.DTOs;
using BHMHockey.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Controllers;

/// <summary>
/// Status codes of the league endpoints. A 401 signs the user out of the app, so a
/// signed-in caller never gets one: absence is 404, refusal 403, a rule 400 with
/// { message }.
/// </summary>
public class LeaguesControllerTests
{
    private readonly Mock<ILeagueService> _leagues = new();
    private readonly LeaguesController _sut;
    private readonly Guid _me = Guid.NewGuid();

    public LeaguesControllerTests()
    {
        _sut = new LeaguesController(_leagues.Object, Mock.Of<ILeagueScheduleService>(), Mock.Of<ILeagueLineupService>(), Mock.Of<ILogger<LeaguesController>>());
        _sut.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, _me.ToString()) }, "Test")),
            },
        };
    }

    private static LeagueSeasonDto Season() =>
        new(Guid.NewGuid(), Guid.NewGuid(), "S", new DateOnly(2027, 2, 28), 9, "Current", DateTime.UtcNow, null, true, null, new());

    [Fact]
    public async Task EachOutcomeMapsToItsStatusAndNeverTo401()
    {
        var team = Guid.NewGuid();
        var body = new AddLeagueTeamMemberRequest(Guid.NewGuid());

        _leagues.Setup(s => s.AddMemberAsync(team, body.UserId, _me)).ReturnsAsync(Season());
        (await _sut.AddMember(team, body)).Result.Should().BeOfType<OkObjectResult>();

        _leagues.Setup(s => s.AddMemberAsync(team, body.UserId, _me)).ReturnsAsync((LeagueSeasonDto?)null);
        (await _sut.AddMember(team, body)).Result.Should().BeOfType<NotFoundObjectResult>();

        _leagues.Setup(s => s.AddMemberAsync(team, body.UserId, _me)).ThrowsAsync(new UnauthorizedAccessException("Only the commissioner can x"));
        var denied = (await _sut.AddMember(team, body)).Result.Should().BeOfType<ObjectResult>().Subject;
        denied.StatusCode.Should().Be(403);

        _leagues.Setup(s => s.AddMemberAsync(team, body.UserId, _me)).ThrowsAsync(new InvalidOperationException("A rule"));
        var refused = (await _sut.AddMember(team, body)).Result.Should().BeOfType<BadRequestObjectResult>().Subject;
        refused.Value!.ToString().Should().Contain("A rule");
    }

    [Fact]
    public async Task SettingsReadsAnswerWithTheSettingsOr404()
    {
        var org = Guid.NewGuid();
        _leagues.Setup(s => s.GetSettingsAsync(org)).ReturnsAsync(new OrganizationSettingsDto(org, "League", 9, true, true, true, true));
        (await _sut.GetSettings(org)).Result.Should().BeOfType<OkObjectResult>();
        (await _sut.GetSettings(Guid.NewGuid())).Result.Should().BeOfType<NotFoundObjectResult>();
    }
}
