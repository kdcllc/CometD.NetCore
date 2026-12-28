using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;

namespace CometD.NetCore.Client.Transport
{
    public abstract class HttpClientTransport : ClientTransport
    {
        private readonly object _headerLock = new object();
        private readonly object _cookieLock = new object();

        private CookieCollection _cookieCollection;
        private WebHeaderCollection _headerCollection;

        protected HttpClientTransport(string name, IDictionary<string, object> options, NameValueCollection headers)
            : base(name, options)
        {
            SetHeaderCollection(new WebHeaderCollection());
            AddHeaders(headers);
        }

        public string Url
        {
            get; set;
        }

        public void SetCookieCollection(CookieCollection cookieCollection)
        {
            _cookieCollection = cookieCollection;
        }

        public void SetHeaderCollection(WebHeaderCollection headerCollection)
        {
            lock (_headerLock)
            {
                _headerCollection = headerCollection;
            }
        }

        /// <summary>
        /// Sets a request header, replacing any existing value (for example <c>Authorization</c>).
        /// Safe to call while requests are in flight; requests not yet transmitted use the new value.
        /// </summary>
        /// <param name="name">The header name.</param>
        /// <param name="value">The header value.</param>
        public void SetHeader(string name, string value)
        {
            lock (_headerLock)
            {
                if (_headerCollection == null)
                {
                    _headerCollection = new WebHeaderCollection();
                }

                _headerCollection.Set(name, value);
            }
        }

        internal IList<KeyValuePair<string, string>> SnapshotHeaders()
        {
            lock (_headerLock)
            {
                var headers = _headerCollection;
                return headers == null
                    ? new List<KeyValuePair<string, string>>()
                    : headers.AllKeys.Select(k => new KeyValuePair<string, string>(k, headers[k])).ToList();
            }
        }

        internal IList<Cookie> SnapshotCookies()
        {
            lock (_cookieLock)
            {
                return _cookieCollection?.Cast<Cookie>().ToList() ?? new List<Cookie>();
            }
        }

        protected internal void AddCookie(Cookie cookie)
        {
            lock (_cookieLock)
            {
                _cookieCollection?.Add(cookie);
            }
        }

        protected internal void AddHeaders(NameValueCollection headers)
        {
            if (headers == null)
            {
                return;
            }

            lock (_headerLock)
            {
                _headerCollection?.Add(headers);
            }
        }

        protected CookieCollection GetCookieCollection()
        {
            return _cookieCollection;
        }

        protected WebHeaderCollection GetHeaderCollection()
        {
            lock (_headerLock)
            {
                return _headerCollection;
            }
        }
    }
}
