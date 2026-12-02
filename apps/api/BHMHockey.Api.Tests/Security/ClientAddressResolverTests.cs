using System.Net;
using BHMHockey.Api.Security;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Moq;
using Xunit;

namespace BHMHockey.Api.Tests.Security;

/// <summary>
/// Working out who is calling from behind DigitalOcean's proxy. Getting this
/// wrong in one direction lets a caller pick their own address; in the other
/// it makes every user share one. Both are tested.
/// </summary>
public class ClientAddressResolverTests
{
    private const string ProxyPeer = "100.127.5.9";      // what the app sees as the connection in production
    private const string RealCaller = "203.0.113.77";

    private sealed class RecordingLogger : ILogger<ClientAddressResolver>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private readonly RecordingLogger _logger = new();

    private ClientAddressResolver Resolver(string environment = "Production", LoginSecurityOptions? options = null)
    {
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns(environment);
        return new ClientAddressResolver(Options.Create(options ?? new LoginSecurityOptions()), env.Object, _logger);
    }

    private static HttpContext Request(string? peer, params (string Name, string[] Values)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = peer == null ? null : IPAddress.Parse(peer);
        foreach (var (name, values) in headers)
        {
            context.Request.Headers[name] = new StringValues(values);
        }
        return context;
    }

    // ---- the normal case in production ---------------------------------------

    [Fact]
    public void BehindTheProxy_TheHeaderGivesTheCaller()
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { RealCaller })));

        resolved!.Key.Should().Be(RealCaller);
    }

    [Fact]
    public void TheHeaderNameIsNotCaseSensitive()
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("DO-Connecting-IP", new[] { RealCaller })));

        resolved!.Key.Should().Be(RealCaller);
    }

    [Fact]
    public void TwoCallers_ResolveToTwoAddresses()
    {
        var resolver = Resolver();

        var first = resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { "203.0.113.1" })));
        var second = resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { "203.0.113.2" })));

        first!.Key.Should().NotBe(second!.Key);
    }

    [Fact]
    public void ForwardedForIsIgnored_BecauseOnAppPlatformItHoldsTheProxyAddress()
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer,
            ("X-Forwarded-For", new[] { "198.51.100.1" }),
            ("do-connecting-ip", new[] { RealCaller })));

        resolved!.Key.Should().Be(RealCaller);
    }

    // ---- spoofing ---------------------------------------------------------------

    [Fact]
    public void ACallerSendingTheirOwnForwardedFor_ChangesNothing()
    {
        var resolver = Resolver();

        var honest = resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { RealCaller })));
        var spoofing = resolver.Resolve(Request(ProxyPeer,
            ("X-Forwarded-For", new[] { "1.2.3.4, 5.6.7.8" }),
            ("X-Real-IP", new[] { "1.2.3.4" }),
            ("do-connecting-ip", new[] { RealCaller })));

        spoofing!.Key.Should().Be(honest!.Key);
    }

    [Fact]
    public void ACallerSendingTheHeaderThemselves_IsIgnoredWhenTheProxyAppendsItsOwn_SameLine()
    {
        // The proxy's value is the last one; the caller's forged value sits in front of it
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { $"1.2.3.4, {RealCaller}" })));

        resolved!.Key.Should().Be(RealCaller);
    }

    [Fact]
    public void ACallerSendingTheHeaderThemselves_IsIgnoredWhenTheProxyAppendsItsOwn_SeparateLine()
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { "1.2.3.4", RealCaller })));

        resolved!.Key.Should().Be(RealCaller);
    }

    [Fact]
    public void WithTwoProxyHopsConfigured_TheAddressIsTheSecondFromTheEnd()
    {
        var options = new LoginSecurityOptions { ClientAddressHeader = "X-Forwarded-For", ClientAddressProxyHops = 2 };

        var resolved = Resolver(options: options).Resolve(Request(ProxyPeer,
            ("X-Forwarded-For", new[] { $"1.2.3.4, {RealCaller}, 198.51.100.200" })));

        resolved!.Key.Should().Be(RealCaller, "the last value is the inner proxy's view of the outer proxy");
    }

    [Fact]
    public void FewerValuesThanConfiguredHops_IsUndetermined_NotTheCallersOwnValue()
    {
        var options = new LoginSecurityOptions { ClientAddressHeader = "X-Forwarded-For", ClientAddressProxyHops = 2 };

        var resolved = Resolver(options: options).Resolve(Request(ProxyPeer, ("X-Forwarded-For", new[] { "1.2.3.4" })));

        resolved.Should().BeNull();
    }

    // ---- failing safe -----------------------------------------------------------

    [Fact]
    public void HeaderMissingInProduction_IsUndetermined_NeverTheProxyAddress()
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer));

        resolved.Should().BeNull("the connection's address is the proxy's - the same for every user");
    }

    [Fact]
    public void HeaderMissingInProduction_IsUndetermined_EvenWhenTheConnectionLooksPublic()
    {
        var resolved = Resolver().Resolve(Request("198.51.100.5"));

        resolved.Should().BeNull("a header is configured, so its absence means something is wrong");
    }

    [Theory]
    [InlineData("10.244.0.12")]
    [InlineData("172.16.9.1")]
    [InlineData("192.168.1.20")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.10.10")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void APrivateOrLoopbackAddressInTheHeader_IsUndeterminedInProduction(string internalAddress)
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { internalAddress })));

        resolved.Should().BeNull();
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("")]
    [InlineData("999.1.1.1")]
    [InlineData("unknown")]
    public void GarbageInTheHeader_IsUndetermined(string garbage)
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { garbage })));

        resolved.Should().BeNull();
    }

    [Fact]
    public void Undetermined_LogsOneWarning_HoweverManyRequests()
    {
        var resolver = Resolver();

        for (var i = 0; i < 25; i++)
        {
            resolver.Resolve(Request(ProxyPeer)).Should().BeNull();
        }

        _logger.Entries.Where(e => e.Level == LogLevel.Warning).Should().ContainSingle()
            .Which.Message.Should().Contain("could not be determined").And.Contain("do-connecting-ip");
    }

    [Fact]
    public void WorkingResolution_LogsOneConfirmation_WithoutAnyCallersAddress()
    {
        var resolver = Resolver();

        for (var i = 0; i < 25; i++)
        {
            resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { RealCaller })));
        }

        _logger.Entries.Where(e => e.Level == LogLevel.Warning).Should().BeEmpty();
        _logger.Entries.Where(e => e.Level == LogLevel.Information).Should().ContainSingle()
            .Which.Message.Should().Contain("do-connecting-ip").And.NotContain(RealCaller);
    }

    [Fact]
    public void WithNoHeaderConfigured_ThePublicConnectionAddressIsUsed()
    {
        var options = new LoginSecurityOptions { ClientAddressHeader = "" };

        var direct = Resolver(options: options).Resolve(Request("198.51.100.5", ("do-connecting-ip", new[] { "1.2.3.4" })));
        var proxied = Resolver(options: options).Resolve(Request(ProxyPeer));

        direct!.Key.Should().Be("198.51.100.5", "with no proxy configured, headers are not believed at all");
        proxied.Should().BeNull("a private connection address is a proxy we were not told about");
    }

    // ---- development --------------------------------------------------------------

    [Fact]
    public void InDevelopment_LoopbackIsFine_SoLocalRunsStillHaveLimits()
    {
        var resolved = Resolver("Development").Resolve(Request("127.0.0.1"));

        resolved!.Key.Should().Be("127.0.0.1");
        _logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void InDevelopment_TheHeaderIsHonouredWhenPresent()
    {
        var resolved = Resolver("Development").Resolve(Request("127.0.0.1", ("do-connecting-ip", new[] { RealCaller })));

        resolved!.Key.Should().Be(RealCaller);
    }

    // ---- shapes of address ----------------------------------------------------------

    [Theory]
    [InlineData("203.0.113.77:51234", "203.0.113.77")]
    [InlineData("[2001:db8:1:2:aaaa:bbbb:cccc:dddd]:443", "2001:db8:1:2::/64")]
    [InlineData("::ffff:203.0.113.77", "203.0.113.77")]
    public void PortsBracketsAndMappedAddresses_AreUnderstood(string headerValue, string expectedKey)
    {
        var resolved = Resolver().Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { headerValue })));

        resolved!.Key.Should().Be(expectedKey);
    }

    [Fact]
    public void IPv6CallersAreCountedByTheirSlash64_SoOneCustomerCannotRotateAddresses()
    {
        var resolver = Resolver();

        var one = resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { "2001:db8:aa:bb:1:2:3:4" })));
        var sameNetwork = resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { "2001:db8:aa:bb:ffff:eeee:dddd:cccc" })));
        var otherNetwork = resolver.Resolve(Request(ProxyPeer, ("do-connecting-ip", new[] { "2001:db8:aa:cc:1:2:3:4" })));

        sameNetwork!.Key.Should().Be(one!.Key);
        otherNetwork!.Key.Should().NotBe(one.Key);
    }

    [Fact]
    public void TheAnswerIsWorkedOutOncePerRequest()
    {
        var resolver = Resolver();
        var request = Request(ProxyPeer, ("do-connecting-ip", new[] { RealCaller }));

        var first = resolver.Resolve(request);
        request.Request.Headers["do-connecting-ip"] = "198.51.100.1";
        var second = resolver.Resolve(request);

        second.Should().BeSameAs(first);
    }
}
