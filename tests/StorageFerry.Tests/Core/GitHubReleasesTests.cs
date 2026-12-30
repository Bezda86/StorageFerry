// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Net;
using System.Text;
using StorageFerry.Core.Updates;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The only class that calls the internet (docs/rozbor_m5.md, 4; CLAUDE.md, rule 14): which addresses, what a request says
/// and which redirects it follows. The network answers from the test, nothing leaves the computer.
/// </summary>
public sealed class GitHubReleasesTests
{
    private const string Page = "https://github.com/Bezda86/StorageFerry/releases/";
    private const string ListAddress = Page + "latest/download/StorageFerry-releases.json";
    private const string Storage = "https://release-assets.githubusercontent.com/soubor?sig=1";

    private static readonly Release Package = new(new Version(1, 0, 1), new ReleaseFile("StorageFerry-1.0.1-full.nupkg", 5, new string('0', 64)));

    private readonly FakeNetwork _network = new();

    private GitHubReleases Source => new(() => _network);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> TextOf(Task<Stream> opened)
    {
        using var reader = new StreamReader(await opened);
        return await reader.ReadToEndAsync(Token);
    }

    [Fact]
    public async Task TheListAndThePackage_AreAtTheirAddresses()
    {
        _network.Answers[ListAddress] = Content("seznam");
        _network.Answers[Page + "download/v1.0.1/StorageFerry-1.0.1-full.nupkg"] = Content("balíček");

        Assert.Equal("seznam", await TextOf(Source.OpenListAsync(Token)));
        Assert.Equal("balíček", await TextOf(Source.OpenPackageAsync(Package, Token)));
    }

    /// <summary>GitHub redirects twice, once with an address without the server; no request says more than the name of the application.</summary>
    [Fact]
    public async Task Redirects_AreFollowed_AndNoRequestSaysMore()
    {
        _network.Answers[ListAddress] = Redirect("/Bezda86/StorageFerry/releases/download/v1.0.1/StorageFerry-releases.json");
        _network.Answers[Page + "download/v1.0.1/StorageFerry-releases.json"] = Redirect(Storage, HttpStatusCode.TemporaryRedirect);
        _network.Answers[Storage] = Content("seznam");

        Assert.Equal("seznam", await TextOf(Source.OpenListAsync(Token)));

        Assert.Equal([ListAddress, Page + "download/v1.0.1/StorageFerry-releases.json", Storage], _network.Requests.Select(request => request.Address));
        Assert.All(_network.Requests, request => Assert.Equal("GET, User-Agent: StorageFerry", request.Said));
    }

    /// <summary>Only HTTPS: a redirect elsewhere is not followed, it is an error like any other answer without the file.</summary>
    [Theory]
    [InlineData("http://github.com/Bezda86/StorageFerry/releases/")]
    [InlineData("ftp://192.0.2.1/seznam")]
    [InlineData("file:///C:/Test/seznam.json")]
    public async Task ARedirectWithoutHttps_IsNotFollowed(string address)
    {
        _network.Answers[ListAddress] = Redirect(address);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Source.OpenListAsync(Token));

        Assert.Equal(HttpStatusCode.Found, error.StatusCode);
        Assert.Equal([ListAddress], _network.Requests.Select(request => request.Address));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task AtMostFiveRedirects_AreFollowed(int redirects, bool opened)
    {
        var from = ListAddress;
        for (var i = 1; i <= redirects; i++)
        {
            var next = $"https://example.com/{i}";
            _network.Answers[from] = Redirect(next);
            from = next;
        }
        _network.Answers[from] = Content("seznam");

        if (opened)
            Assert.Equal("seznam", await TextOf(Source.OpenListAsync(Token)));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => Source.OpenListAsync(Token));

        Assert.Equal(6, _network.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ProxyAuthenticationRequired)]
    public async Task AnAnswerWithoutTheFile_IsAnError(HttpStatusCode status)
    {
        _network.Answers[ListAddress] = () => new HttpResponseMessage(status) { Content = new StringContent("<html>") };

        Assert.Equal(status, (await Assert.ThrowsAsync<HttpRequestException>(() => Source.OpenListAsync(Token))).StatusCode);
    }

    /// <summary>
    /// The connection itself: the redirects are followed only by the class, no cookies, no login except for a proxy of the
    /// company, no numbers for tracing, and the certificate of the server is checked as always.
    /// </summary>
    [Fact]
    public void TheConnection_HasNoLoginAndNoCookies()
    {
        using var handler = GitHubReleases.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.False(handler.PreAuthenticate);
        Assert.Null(handler.ActivityHeadersPropagator);
        Assert.True(handler.UseProxy);
        Assert.Null(handler.Proxy);
        Assert.Same(CredentialCache.DefaultCredentials, handler.DefaultProxyCredentials);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
        Assert.Null(handler.SslOptions.ClientCertificates);
    }

    private static Func<HttpResponseMessage> Content(string text) =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };

    private static Func<HttpResponseMessage> Redirect(string address, HttpStatusCode status = HttpStatusCode.Found) => () =>
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(address, UriKind.RelativeOrAbsolute);
        return response;
    };

    /// <summary>Answers by the address and records each request with everything it says.</summary>
    private sealed class FakeNetwork : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Answers { get; } = [];

        public List<(string Address, string Said)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.AbsoluteUri;
            var said = request.Headers.Select(header => $"{header.Key}: {string.Join(", ", header.Value)}");
            Requests.Add((address, string.Join(", ", said.Prepend(request.Method.Method)) + (request.Content is null ? string.Empty : ", obsah")));
            return Task.FromResult(Answers[address]());
        }
    }
}
