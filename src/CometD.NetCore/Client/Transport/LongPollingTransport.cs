using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Common;

using Microsoft.Extensions.Logging;

using Newtonsoft.Json;

namespace CometD.NetCore.Client.Transport
{
    public class LongPollingTransport : HttpClientTransport, IDisposable
    {
        private const int MaxRedirects = 5;

        private readonly ILogger _logger;
        private readonly HttpClient _client;

        // false when the handler follows redirects itself, which would carry a Cookie header to another host
        private readonly bool _sendCookies;

        // Not running more than two simultaneous requests: the rest wait in the queue.
        private readonly List<TransportExchange> _transportQueue = new List<TransportExchange>();
        private readonly HashSet<TransportExchange> _transmissions = new HashSet<TransportExchange>();
        private readonly object _lockObject = new object();

        private bool _appendMessageType;

        public LongPollingTransport(
            IDictionary<string, object> options,
            NameValueCollection headers)
            : this(options, headers, (HttpMessageHandler)null, null)
        {
        }

        public LongPollingTransport(
            IDictionary<string, object> options,
            NameValueCollection headers,
            ILogger logger)
            : this(options, headers, (HttpMessageHandler)null, logger)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="LongPollingTransport"/> class that sends through <paramref name="handler"/>.
        /// </summary>
        /// <param name="options">The transport options.</param>
        /// <param name="headers">Headers added to every request.</param>
        /// <param name="handler">
        /// The message handler; the caller keeps ownership and it is not disposed by the transport.
        /// The transport manages cookies and follows redirects itself, so it turns off the handler's own cookie
        /// container and automatic redirects when the handler can still be changed, and logs a warning otherwise.
        /// A handler that keeps following redirects gets no <c>Cookie</c> header from the transport.
        /// A handler type without these settings must not follow redirects on its own.
        /// </param>
        /// <param name="logger">The logger.</param>
        public LongPollingTransport(
            IDictionary<string, object> options,
            NameValueCollection headers,
            HttpMessageHandler handler,
            ILogger logger = null)
            : base("long-polling", options, headers)
        {
            _logger = logger;

            var owned = handler == null;
            if (owned)
            {
                handler = new HttpClientHandler();
            }

            _sendCookies = ConfigureHandler(handler);
            _client = new HttpClient(handler, owned)
            {
                // only the per-request CancellationTokenSource bounds a request
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        public override bool IsSending
        {
            get
            {
                lock (_lockObject)
                {
                    return _transportQueue.Count > 0 || _transmissions.Any(t => t.IsSending);
                }
            }
        }

        // Test seam: the delay given to the last transmitted request's CancellationTokenSource.
        internal TimeSpan LastRequestTimeout { get; private set; }

        public override bool Accept(string version)
        {
            return true;
        }

        public override void Init()
        {
            base.Init();

            var uriRegex = new Regex("(^https?://(([^:/\\?#]+)(:(\\d+))?))?([^\\?#]*)(.*)?");
            var uriMatch = uriRegex.Match(Url);
            if (uriMatch.Success)
            {
                var afterPath = uriMatch.Groups[7].ToString();
                _appendMessageType = afterPath == null || afterPath.Trim().Length == 0;
            }
        }

        /// <summary>
        /// Cancels every queued and in-flight request; their listeners get <c>OnException</c>.
        /// The transport can be used again afterwards.
        /// </summary>
        public override void Abort()
        {
            List<TransportExchange> queued;
            List<TransportExchange> active;

            lock (_lockObject)
            {
                queued = _transportQueue.ToList();
                active = _transmissions.ToList();
                _transportQueue.Clear();
                _transmissions.Clear();
            }

            foreach (var exchange in active.Concat(queued))
            {
                exchange.Abort();
            }

            foreach (var exchange in queued)
            {
                _ = Task.Run(() =>
                {
                    Fail(exchange, CanceledError(exchange, null));
                    exchange.Dispose();
                });
            }
        }

        public override void Reset()
        {
        }

        public override void Send(ITransportListener listener, IList<IMutableMessage> messages, int requestTimeout)
        {
            _logger?.LogDebug($"send({messages.Count} message(s)");

            var url = Url;

            if (_appendMessageType
                && messages.Count == 1
                && messages[0].Meta)
            {
                var type = messages[0].Channel.Substring(ChannelFields.META.Length);
                if (url.EndsWith("/"))
                {
                    url = url.Substring(0, url.Length - 1);
                }

                url += type;
            }

            var uri = new Uri(url);

            long timeout = requestTimeout > 0 ? requestTimeout : DEFAULT_TIMEOUT;
            if (timeout < DEFAULT_TIMEOUT)
            {
                timeout = Math.Min(timeout + GetOption(MAX_NETWORK_DELAY_OPTION, 5000), int.MaxValue);
            }

            var content = JsonConvert.SerializeObject(ObjectConverter.ToListOfDictionary(messages));

            _logger?.LogDebug($"Send: {content}");

            var exchange = new TransportExchange(
                listener,
                messages,
                uri,
                Encoding.UTF8.GetBytes(content),
                TimeSpan.FromMilliseconds(timeout));

            lock (_lockObject)
            {
                _transportQueue.Add(exchange);
            }

            PerformNextRequest();
        }

        /// <summary>
        /// Cancels pending requests and releases the underlying <see cref="HttpClient"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                Abort();
                _client.Dispose();
            }
        }

        // null when the handler has no such setting, false when it is on and can no longer be changed
        private static bool? TurnOff(HttpMessageHandler handler, string setting)
        {
            var property = handler?.GetType().GetProperty(setting, typeof(bool));
            if (property == null)
            {
                return null;
            }

            if (!(bool)property.GetValue(handler))
            {
                return true;
            }

            try
            {
                property.SetValue(handler, false);
                return true;
            }
            catch (TargetInvocationException)
            {
                // the handler has already sent a request
                return false;
            }
        }

        // The redirect target, or null when the response must not be followed.
        private static Uri RedirectTarget(HttpResponseMessage response, Uri current)
        {
            var status = (int)response.StatusCode;
            var location = response.Headers.Location;
            if (location == null || !(status == 301 || status == 302 || status == 303 || status == 307 || status == 308))
            {
                return null;
            }

            var target = new Uri(current, location);
            var allowed = target.Scheme == Uri.UriSchemeHttps
                || (target.Scheme == Uri.UriSchemeHttp && current.Scheme == Uri.UriSchemeHttp);
            return allowed ? target : null;
        }

        private static bool IsHostBound(string header)
            => header.IndexOf("Authorization", StringComparison.OrdinalIgnoreCase) >= 0
                || header.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
                || header.Equals("Host", StringComparison.OrdinalIgnoreCase);

        private static Exception CanceledError(TransportExchange exchange, Exception inner)
            => exchange.Aborted
                ? new WebException("The request was aborted.", inner, WebExceptionStatus.RequestCanceled, null)
                : new WebException("The request timed out.", inner, WebExceptionStatus.Timeout, null);

        private bool ConfigureHandler(HttpMessageHandler handler)
        {
            while (handler is DelegatingHandler delegating)
            {
                handler = delegating.InnerHandler;
            }

            var redirectsOff = TurnOff(handler, "AllowAutoRedirect") ?? TurnOff(handler, "AutomaticRedirection");
            var cookiesOff = TurnOff(handler, "UseCookies");
            if (redirectsOff != true || cookiesOff == false)
            {
                _logger?.LogWarning(
                    "The supplied HTTP handler could not be fully configured: automatic redirects off: {RedirectsOff}, handler cookies off: {CookiesOff}. Cookies are not sent through a handler that redirects on its own.",
                    redirectsOff,
                    cookiesOff);
            }

            return redirectsOff != false;
        }

        private void PerformNextRequest()
        {
            TransportExchange next;

            lock (_lockObject)
            {
                if (_transportQueue.Count == 0 || _transmissions.Count > 1)
                {
                    return;
                }

                next = _transportQueue[0];
                _transportQueue.RemoveAt(0);
                _transmissions.Add(next);
            }

            _ = Task.Run(() => TransmitAsync(next));
        }

        private async Task TransmitAsync(TransportExchange exchange)
        {
            try
            {
                exchange.Token.ThrowIfCancellationRequested();

                exchange.Listener.OnSending(ObjectConverter.ToListOfIMessage(exchange.Messages));

                LastRequestTimeout = exchange.Timeout;
                exchange.CancelAfterTimeout();

                using var response = await SendFollowingRedirectsAsync(exchange).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    var error = new WebException(
                        $"The remote server returned an error: ({status}) {response.ReasonPhrase}.",
                        null,
                        WebExceptionStatus.ProtocolError,
                        null);
                    error.Data["StatusCode"] = status;
                    throw error;
                }

                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                _logger?.LogDebug("Received message(s).");

                try
                {
                    exchange.Messages = DictionaryMessage.ParseMessages(body);
                }
                catch (Exception e)
                {
                    _logger?.LogError($"Failed to parse the messages json: {e}");
                }

                exchange.Listener.OnMessages(exchange.Messages);
            }
            catch (Exception e)
            {
                var error = e;
                if (exchange.Token.IsCancellationRequested)
                {
                    _logger?.LogDebug(exchange.Aborted ? "Aborted" : "Timeout");
                    error = CanceledError(exchange, e);
                }
                else if (e is HttpRequestException)
                {
                    var status = e.InnerException is SocketException
                        ? WebExceptionStatus.ConnectFailure
                        : WebExceptionStatus.UnknownError;
                    error = new WebException(e.Message, e, status, null);
                }

                // cancellation can resume inline on the thread calling Abort; report from the pool instead
                await Task.Yield();
                Fail(exchange, error);
            }
            finally
            {
                lock (_lockObject)
                {
                    _transmissions.Remove(exchange);
                }

                exchange.Dispose();
                PerformNextRequest();
            }
        }

        // Redirects keep POST and the body for every status (301/302/303 too), because a Bayeux request is only valid as a POST.
        private async Task<HttpResponseMessage> SendFollowingRedirectsAsync(TransportExchange exchange)
        {
            var uri = exchange.Uri;
            for (var hops = 0; ; hops++)
            {
                using var request = CreateRequest(exchange, uri);
                var pending = _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, exchange.Token);
                exchange.IsSending = false;

                var response = await pending.ConfigureAwait(false);
                var next = hops < MaxRedirects ? RedirectTarget(response, uri) : null;
                if (next != null || response.IsSuccessStatusCode)
                {
                    StoreCookies(response, uri);
                }

                if (next == null)
                {
                    return response;
                }

                response.Dispose();
                uri = next;
            }
        }

        private void Fail(TransportExchange exchange, Exception error)
        {
            try
            {
                exchange.Listener.OnException(error, ObjectConverter.ToListOfIMessage(exchange.Messages));
            }
            catch (Exception e)
            {
                _logger?.LogError($"The transport listener failed: {e}");
            }
        }

        private HttpRequestMessage CreateRequest(TransportExchange exchange, Uri uri)
        {
            var content = new ByteArrayContent(exchange.Content);
            content.Headers.TryAddWithoutValidation("Content-Type", "application/json;charset=UTF-8");

            var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };

            var sameHost = string.Equals(uri.Host, exchange.Uri.Host, StringComparison.OrdinalIgnoreCase);
            foreach (var header in SnapshotHeaders())
            {
                if ((!sameHost && IsHostBound(header.Key))
                    || (!_sendCookies && header.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                {
                    // entity headers belong to the content
                    content.Headers.Remove(header.Key);
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            var cookies = _sendCookies ? CookieHeader(uri, exchange.Uri) : string.Empty;
            if (cookies.Length > 0)
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookies);
            }

            return request;
        }

        // CookieContainer applies the domain, path, expiry and secure rules for the request URI.
        private string CookieHeader(Uri uri, Uri origin)
        {
            var container = new CookieContainer();
            foreach (var cookie in SnapshotCookies())
            {
                if (string.IsNullOrEmpty(cookie.Domain))
                {
                    // a cookie set by name only belongs to the originally requested host
                    container.Add(origin, new Cookie(cookie.Name, cookie.Value, "/") { Expires = cookie.Expires });
                }
                else
                {
                    container.Add(cookie);
                }
            }

            return container.GetCookieHeader(uri);
        }

        private void StoreCookies(HttpResponseMessage response, Uri requestUri)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                return;
            }

            var uri = response.RequestMessage?.RequestUri ?? requestUri;
            var container = new CookieContainer();
            foreach (var value in values)
            {
                try
                {
                    container.SetCookies(uri, value);
                }
                catch (CookieException e)
                {
                    _logger?.LogDebug($"Ignored an invalid cookie: {e.Message}");
                }
            }

            foreach (Cookie cookie in container.GetCookies(uri))
            {
                AddCookie(cookie);
            }
        }

        private sealed class TransportExchange : IDisposable
        {
            private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();

            public TransportExchange(
                ITransportListener listener,
                IList<IMutableMessage> messages,
                Uri uri,
                byte[] content,
                TimeSpan timeout)
            {
                Listener = listener;
                Messages = messages;
                Uri = uri;
                Content = content;
                Timeout = timeout;
                Token = _cancellation.Token;
            }

            public ITransportListener Listener { get; }

            public IList<IMutableMessage> Messages { get; set; }

            public Uri Uri { get; }

            public byte[] Content { get; }

            public TimeSpan Timeout { get; }

            public CancellationToken Token { get; }

            public bool Aborted { get; private set; }

            public bool IsSending { get; set; } = true;

            public void CancelAfterTimeout() => _cancellation.CancelAfter(Timeout);

            public void Abort()
            {
                Aborted = true;
                try
                {
                    _cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // the request completed while it was being aborted
                }
            }

            public void Dispose() => _cancellation.Dispose();
        }
    }
}
