using System.Net.Http;

namespace Kunai.Infrastructure
{
    // Automatic redirection can forward arbitrary headers such as X-Api-Key to a different server.
    // Downloads only use GET, so a cross-origin hop needs just the range and its validator.
    internal sealed class MissionRedirectHandler(Uri origin, HttpMessageHandler inner, string? browserCookie = null) : DelegatingHandler(inner)
    {
        internal static bool SameOrigin(Uri left, Uri right) =>
            left.Scheme == right.Scheme && left.IdnHost.Equals(right.IdnHost, StringComparison.OrdinalIgnoreCase)
            && left.Port == right.Port;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            for (var hop = 0; ; hop++)
            {
                using var next = new HttpRequestMessage(HttpMethod.Get, uri);
                if (SameOrigin(origin, uri))
                {
                    foreach (var header in request.Headers.NonValidated)
                    {
                        next.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }
                else
                {
                    next.Headers.Range = request.Headers.Range;
                    next.Headers.IfRange = request.Headers.IfRange;
                }

                // A browser cookie may be path-scoped. Even same-host redirects and replacement
                // probes must not inherit it. Each new range starts again at the original URL.
                if (browserCookie is not null && hop == 0 && uri.Scheme == "https" && uri.IsDefaultPort
                    && uri.OriginalString == origin.OriginalString)
                {
                    next.Headers.Add("Cookie", browserCookie);
                }

                var response = await base.SendAsync(next, token).ConfigureAwait(false);
                if ((int)response.StatusCode is not (300 or 301 or 302 or 303 or 307 or 308)
                    || response.Headers.Location is not { } location)
                {
                    return response;
                }

                response.Dispose();
                if (hop >= 49 || !Uri.TryCreate(uri, location, out var target)
                    || target.Scheme is not ("http" or "https") || target.UserInfo.Length != 0
                    || (uri.Scheme == "https" && target.Scheme != "https"))
                {
                    throw new InvalidDataException("Invalid download redirect.");
                }

                uri = target;
            }
        }
    }
}
