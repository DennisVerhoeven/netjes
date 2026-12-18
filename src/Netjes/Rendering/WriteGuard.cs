using System.Collections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace Netjes.Rendering;

// Install before the first loader so even a retained reference reports the attempt before the server rejects it.
internal sealed class WriteGuard : IHttpResponseFeature, IDisposable
{
    private readonly HttpContext _http;
    private readonly IHttpResponseFeature _response;
    private readonly IResponseCookiesFeature? _cookies;
    private readonly ISession? _session;
    private IHeaderDictionary _headers;
    public string Pattern { get; }
    public string? Changed { get; private set; }
    public bool Retried { get; set; }

    public WriteGuard(HttpContext http, string pattern)
    {
        _http = http;
        Pattern = pattern;
        _response = http.Features.GetRequiredFeature<IHttpResponseFeature>();
        var cookies = http.Response.Cookies;
        _cookies = http.Features.Get<IResponseCookiesFeature>();
        _session = http.Features.Get<ISessionFeature>()?.Session;
        _headers = new HeaderGuard(_response.Headers, Check);
        http.Features.Set<IHttpResponseFeature>(this);
        http.Features.Set<IResponseCookiesFeature>(new CookieGuard(cookies, Check));
        if (_session != null) http.Session = new SessionGuard(_session, Check);
    }

    private void Check(string name)
    {
        if (!HasStarted || !PageRenderer.SendingParts(_http)) return;
        Changed ??= name;
        throw new InvalidOperationException("The response has already started.");
    }

    public void Dispose()
    {
        _http.Features.Set(_response);
        _http.Features.Set(_cookies);
        if (_session != null) _http.Session = _session;
        _http.Features.Set<WriteGuard>(null);
    }

    public bool HasStarted => _response.HasStarted;
    public int StatusCode { get => _response.StatusCode; set { Check("status"); _response.StatusCode = value; } }
    public string? ReasonPhrase { get => _response.ReasonPhrase; set { Check("reason"); _response.ReasonPhrase = value; } }
    public Stream Body { get => _http.Response.Body; set => _http.Response.Body = value; }
    public IHeaderDictionary Headers
    {
        get => _headers;
        set { Check("headers"); _response.Headers = value; _headers = new HeaderGuard(value, Check); }
    }

    public void OnStarting(Func<object, Task> callback, object state)
    {
        Check("OnStarting");
        _response.OnStarting(callback, state);
    }

    public void OnCompleted(Func<object, Task> callback, object state) => _response.OnCompleted(callback, state);

    private sealed class CookieGuard(IResponseCookies inner, Action<string> check) : IResponseCookiesFeature, IResponseCookies
    {
        public IResponseCookies Cookies => this;

        public void Append(string key, string value)
        {
            check("Set-Cookie");
            inner.Append(key, value);
        }

        public void Append(string key, string value, CookieOptions options)
        {
            check("Set-Cookie");
            inner.Append(key, value, options);
        }

        public void Append(ReadOnlySpan<KeyValuePair<string, string>> values, CookieOptions options)
        {
            check("Set-Cookie");
            inner.Append(values, options);
        }

        public void Delete(string key)
        {
            check("Set-Cookie");
            inner.Delete(key);
        }

        public void Delete(string key, CookieOptions options)
        {
            check("Set-Cookie");
            inner.Delete(key, options);
        }
    }

    private sealed class HeaderGuard(IHeaderDictionary inner, Action<string> check) : IHeaderDictionary
    {
        public StringValues this[string key] { get => inner[key]; set { check(key); inner[key] = value; } }
        public long? ContentLength { get => inner.ContentLength; set { check("Content-Length"); inner.ContentLength = value; } }
        public ICollection<string> Keys => inner.Keys;
        public ICollection<StringValues> Values => inner.Values;
        public int Count => inner.Count;
        public bool IsReadOnly => inner.IsReadOnly;
        public bool ContainsKey(string key) => inner.ContainsKey(key);
        public bool TryGetValue(string key, out StringValues value) => inner.TryGetValue(key, out value);
        public bool Contains(KeyValuePair<string, StringValues> item) => inner.Contains(item);
        public void CopyTo(KeyValuePair<string, StringValues>[] array, int index) => inner.CopyTo(array, index);
        public IEnumerator<KeyValuePair<string, StringValues>> GetEnumerator() => inner.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Add(string key, StringValues value) => Add(new(key, value));
        public void Add(KeyValuePair<string, StringValues> item) { check(item.Key); inner.Add(item); }
        public bool Remove(string key) { check(key); return inner.Remove(key); }
        public bool Remove(KeyValuePair<string, StringValues> item) { check(item.Key); return inner.Remove(item); }
        public void Clear() { check("headers"); inner.Clear(); }
    }

    private sealed class SessionGuard(ISession inner, Action<string> check) : ISession
    {
        public string Id => inner.Id;
        public bool IsAvailable => inner.IsAvailable;
        public IEnumerable<string> Keys => inner.Keys;
        public void Clear() { check("session"); inner.Clear(); }
        public void Remove(string key) { check("session"); inner.Remove(key); }
        public Task LoadAsync(CancellationToken cancellationToken) => inner.LoadAsync(cancellationToken);
        public Task CommitAsync(CancellationToken cancellationToken) => inner.CommitAsync(cancellationToken);
        public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? value) => inner.TryGetValue(key, out value);
        public void Set(string key, byte[] value) { check("session"); inner.Set(key, value); }
    }
}
