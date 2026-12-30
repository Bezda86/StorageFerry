// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Net;

namespace StorageFerry.Core.Updates;

/// <summary>
/// The only place of the application that calls the internet (CLAUDE.md, rule 14; docs/rozbor_m5.md, 4): the files of a
/// release on GitHub, without a login. A request says nothing but the name of the application. GitHub redirects it to its
/// storage; every address must be HTTPS.
/// </summary>
public sealed class GitHubReleases : IReleaseSource
{
    /// <summary>GitHub redirects twice.</summary>
    private const int MaxRedirects = 5;

    private readonly Lazy<HttpClient> _http;

    public GitHubReleases()
        : this(CreateHandler)
    {
    }

    /// <summary>The same with the network given by the caller, so the tests can answer.</summary>
    internal GitHubReleases(Func<HttpMessageHandler> network)
    {
        _http = new Lazy<HttpClient>(() =>
        {
            // The time limits are in UpdateService: one for the whole list, for a package one for each piece of it.
            var http = new HttpClient(network()) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("StorageFerry");
            return http;
        });
    }

    public string Name => "GitHub";

    public Task<Stream> OpenListAsync(CancellationToken cancellationToken) => OpenAsync(ReleaseAddress.List, cancellationToken);

    public Task<Stream> OpenPackageAsync(Release release, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        return OpenAsync(ReleaseAddress.Of(release), cancellationToken);
    }

    /// <summary>
    /// The proxy of Windows with the account of Windows, which a company may require. No cookies, no other login, no
    /// identifiers for tracing, and the redirects are followed only by <see cref="OpenAsync"/>.
    /// </summary>
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        DefaultProxyCredentials = CredentialCache.DefaultCredentials,
    };

    private async Task<Stream> OpenAsync(string address, CancellationToken cancellationToken)
    {
        var at = new Uri(address);
        for (var redirects = 0; ; redirects++)
        {
            var response = await _http.Value.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (redirects < MaxRedirects && RedirectOf(response, at) is { } next)
            {
                response.Dispose();
                at = next;
                continue;
            }

            try
            {
                // A redirect that is not followed is an error like any other answer without the file. The stream closes the
                // connection when it is disposed of.
                return await response.EnsureSuccessStatusCode().Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }

    /// <summary>The address the answer redirects to when it is HTTPS too; otherwise null.</summary>
    private static Uri? RedirectOf(HttpResponseMessage response, Uri from) =>
        response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
        && response.Headers.Location is { } location
        && new Uri(from, location) is { } next && next.Scheme == Uri.UriSchemeHttps
            ? next
            : null;
}
