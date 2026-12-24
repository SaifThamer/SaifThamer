using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client.Core;

/// <summary><see cref="Code"/> is the server's error code, or "offline" when no answer arrived.</summary>
public sealed class ApiException(string code, string message, int status = 0) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool IsOffline => Code == "offline";
}

public sealed class ApiClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    readonly HttpClient _http;
    string? _token;

    public Uri BaseAddress => _http.BaseAddress!;
    public TrustInfo Trust { get; }
    public string? Token => _token;
    /// <summary>Raised when the server says the session is over (idle, revoked or expired).</summary>
    public event Action? SessionEnded;
    /// <summary>Raised with the outcome of every call, so the status bar follows reality instead of a timer.</summary>
    public event Action<bool>? Reachable;

    public ApiClient(string host, int port, TrustInfo trust)
    {
        Trust = trust;
        _http = new HttpClient(CreateHandler(trust.Fingerprint)) { BaseAddress = new UriBuilder("https", host, port).Uri, Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Accepts exactly one certificate: the one the administrator distributed. Names and public authorities play no part.</summary>
    public static bool Matches(X509Certificate? certificate, string fingerprint) =>
        certificate is not null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.GetRawCertData()), Convert.FromHexString(fingerprint));

    public static SocketsHttpHandler CreateHandler(string fingerprint) => new()
    {
        ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(10), UseProxy = false,
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, c, _, _) => Matches(c, fingerprint) }
    };

    public async Task<LoginResponse> LoginAsync(string user, string password, string machine, string version)
    {
        var r = await PostAsync<LoginResponse>("auth/login", new LoginRequest(user, password, machine, version));
        _token = r.Token;
        return r;
    }

    public async Task LogoutAsync()
    {
        try { if (_token is not null) await PostAsync("auth/logout", null); }
        catch (ApiException) { /* the session also ends by itself on the server */ }
        finally { _token = null; }
    }

    // --- JSON calls ---
    public Task<T> GetAsync<T>(string path, bool background = false) => CallAsync<T>(HttpMethod.Get, path, null, retry: true, background);
    /// <param name="retry">Only for requests that carry their own id, which the server recognises when they arrive twice.</param>
    public Task<T> PostAsync<T>(string path, object? body, bool retry = false, bool background = false) => CallAsync<T>(HttpMethod.Post, path, body, retry, background);
    public Task PostAsync(string path, object? body, bool retry = false, bool background = false) => CallAsync<Nothing>(HttpMethod.Post, path, body, retry, background);
    public Task<T> PutAsync<T>(string path, object? body, bool background = false) => CallAsync<T>(HttpMethod.Put, path, body, false, background);
    public Task PutAsync(string path, object? body, bool background = false) => CallAsync<Nothing>(HttpMethod.Put, path, body, false, background);
    public Task DeleteAsync(string path) => CallAsync<Nothing>(HttpMethod.Delete, path, null, false, false);
    sealed record Nothing;

    async Task<T> CallAsync<T>(HttpMethod method, string path, object? body, bool retry, bool background)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = Request(method, path, background);
                if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
                using var timeout = new CancellationTokenSource(path.StartsWith("admin/backups") ? TimeSpan.FromHours(4) : TimeSpan.FromSeconds(40));
                using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
                if (typeof(T) == typeof(Nothing) || response.StatusCode == HttpStatusCode.NoContent) return default!;
                return (await response.Content.ReadFromJsonAsync<T>(Json))!;
            }
            catch (ApiException e) when (e.IsOffline && retry && attempt < 3) { await Task.Delay(400 * attempt); }
        }
    }

    HttpRequestMessage Request(HttpMethod method, string path, bool background)
    {
        var request = new HttpRequestMessage(method, "api/" + path);
        if (_token is not null) request.Headers.Authorization = new("Bearer", _token);
        if (background) request.Headers.Add("X-Background", "1");
        return request;
    }

    async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption option, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, option, ct); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !(e is OperationCanceledException && option == HttpCompletionOption.ResponseHeadersRead && ct.IsCancellationRequested))
        {
            Reachable?.Invoke(false);
            throw new ApiException("offline", "The server did not answer: " + e.GetBaseException().Message);
        }
        Reachable?.Invoke(true);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            ApiError? error = null;
            try { error = await response.Content.ReadFromJsonAsync<ApiError>(Json, ct); } catch (Exception e) when (e is JsonException or NotSupportedException or IOException) { }
            error ??= new("server_error", $"HTTP {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.Unauthorized && error.Code == "session_ended" && _token is not null) { _token = null; SessionEnded?.Invoke(); }
            throw new ApiException(error.Code, error.Message, (int)response.StatusCode);
        }
    }

    // --- content ---
    public async Task<T> UploadAsync<T>(string path, string file, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // Office may still hold the document open, so share it as widely as possible.
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17, true);
                using var request = Request(HttpMethod.Post, path, false);
                request.Content = new StreamContent(new ProgressStream(stream, progress), 1 << 17);
                request.Content.Headers.ContentLength = stream.Length;
                using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
                return (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
            }
            catch (ApiException e) when (e.IsOffline && !ct.IsCancellationRequested && attempt < 3) { await Task.Delay(1000 * attempt, ct); }
        }
    }

    /// <summary>Downloads to a temporary name and checks the content against the server's checksum before the file appears.</summary>
    public async Task DownloadAsync(string path, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var request = Request(HttpMethod.Get, path, false);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var part = destination + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(part))
            {
                var buffer = new byte[1 << 17]; long done = 0; int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    hash.AppendData(buffer, 0, n);
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                    done += n;
                    if (response.Content.Headers.ContentLength is long and > 0 and var total) progress?.Report((double)done / total);
                }
            }
            if (response.Headers.ETag?.Tag.Trim('"') is { Length: 64 } expected && expected != Convert.ToHexString(hash.GetHashAndReset()))
                throw new ApiException("damaged_download", "The downloaded file is damaged. Try again.");
            File.Move(part, destination, overwrite: true);
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException) { throw new ApiException("offline", "The connection was lost during the download."); }
        finally { if (File.Exists(part)) File.Delete(part); }
    }

    public void Dispose() => _http.Dispose();

    sealed class ProgressStream(Stream inner, IProgress<double>? progress) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = await inner.ReadAsync(buffer, ct);
            if (inner.Length > 0) progress?.Report((double)inner.Position / inner.Length);
            return n;
        }
        public override int Read(byte[] b, int o, int c) => inner.Read(b, o, c);
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}
