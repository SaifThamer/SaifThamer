using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace InternalWorkflow.Client.Core;

public static class ServerLocator
{
    /// <summary>Broadcasts on every active network card and returns each server that answers.</summary>
    public static async Task<IReadOnlyList<(IPAddress Address, Discovery.Reply Reply)>> DiscoverAsync(int udpPort = Discovery.DefaultUdpPort, int waitMs = 1500, string? onlyFingerprint = null)
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var request = Discovery.Request(nonce);
        foreach (var target in BroadcastAddresses())
            try { await udp.SendAsync(request, new IPEndPoint(target, udpPort)); } catch (SocketException) { /* this card is down */ }
        var found = new List<(IPAddress, Discovery.Reply)>();
        using var stop = new CancellationTokenSource(waitMs);
        try
        {
            while (true)
            {
                var r = await udp.ReceiveAsync(stop.Token);
                if (Discovery.ParseResponse(r.Buffer, nonce) is not { } reply) continue;
                // A wrong fingerprint is ignored here as a convenience. The TLS check is what actually keeps impostors out.
                if (onlyFingerprint is not null && !string.Equals(reply.Fingerprint, onlyFingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                if (!found.Any(f => f.Item2.Fingerprint == reply.Fingerprint)) found.Add((r.RemoteEndPoint.Address, reply));
                if (onlyFingerprint is not null) return found;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException) { return found; }
    }

    static IEnumerable<IPAddress> BroadcastAddresses()
    {
        yield return IPAddress.Broadcast;
        yield return IPAddress.Loopback;
        NetworkInterface[] cards;
        try { cards = NetworkInterface.GetAllNetworkInterfaces(); } catch (NetworkInformationException) { cards = []; /* the general broadcast still goes out */ }
        foreach (var card in cards.Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            foreach (var a in card.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                byte[] ip = a.Address.GetAddressBytes(), mask = a.IPv4Mask.GetAddressBytes();
                yield return new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
            }
    }

    /// <summary>Tries the last working address, then discovery, then the address from the trust file. Every candidate must pass the certificate check.</summary>
    public static async Task<ApiClient?> ConnectAsync(TrustInfo trust, string? lastHost, int lastPort, int udpPort = Discovery.DefaultUdpPort)
    {
        if (lastHost is not null && await TryAsync(lastHost, lastPort, trust) is { } a) return a;
        foreach (var (address, reply) in await DiscoverAsync(udpPort, onlyFingerprint: trust.Fingerprint))
            if (await TryAsync(address.ToString(), reply.Port, trust) is { } b) return b;
        return trust.Host is { } host ? await TryAsync(host, trust.Port, trust) : null;
    }

    public static async Task<ApiClient?> TryAsync(string host, int port, TrustInfo trust)
    {
        var client = new ApiClient(host, port, trust);
        try { if ((await client.GetAsync<ServerInfo>("info", background: true)).ServerId == trust.ServerId) return client; }
        catch (Exception e) when (e is ApiException or UriFormatException) { }
        client.Dispose();
        return null;
    }

    /// <summary>
    /// Reads the certificate a server presents, without trusting it. The user must compare the fingerprint with the one shown
    /// on the server before the returned value is stored. Automatic updates stay off because no signing key was exchanged.
    /// </summary>
    public static async Task<TrustInfo> ProbeAsync(string host, int port)
    {
        using var tcp = new TcpClient();
        using var timeout = new CancellationTokenSource(5000);
        await tcp.ConnectAsync(host, port, timeout.Token);
        string? fingerprint = null;
        await using (var ssl = new SslStream(tcp.GetStream(), false, (_, c, _, _) => { fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(c!.GetRawCertData())); return true; }))
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, timeout.Token);
        using var client = new ApiClient(host, port, new TrustInfo("", "", fingerprint!, null));
        var info = await client.GetAsync<ServerInfo>("info");
        return new TrustInfo(info.ServerId, info.Name, fingerprint!, null, host, port);
    }
}

/// <summary>The live channel. It reconnects for as long as the session lasts.</summary>
public sealed class EventsClient : IAsyncDisposable
{
    readonly HubConnection _hub;
    bool _stopped;
    public event Action<NotificationDto>? Notification;
    public event Action<MessageDto>? Message;
    public event Action<Guid>? TransactionChanged;
    public event Action<Guid>? ConversationRead;
    public event Action<bool>? Online;
    /// <summary>Events sent while the line was down are gone, so views reload after a reconnect.</summary>
    public event Action? Reconnected;

    sealed class Forever : IRetryPolicy { public TimeSpan? NextRetryDelay(RetryContext c) => TimeSpan.FromSeconds(Math.Min(15, 1 + c.PreviousRetryCount * 2)); }

    public EventsClient(ApiClient api)
    {
        _hub = new HubConnectionBuilder().WithUrl(new Uri(api.BaseAddress, "hub"), o =>
        {
            o.AccessTokenProvider = () => Task.FromResult(api.Token);
            o.HttpMessageHandlerFactory = _ => ApiClient.CreateHandler(api.Trust.Fingerprint);
            o.WebSocketConfiguration = w => { w.RemoteCertificateValidationCallback = (_, c, _, _) => ApiClient.Matches(c, api.Trust.Fingerprint); w.Proxy = null; };
        }).WithAutomaticReconnect(new Forever()).AddJsonProtocol(j => j.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter())).Build();
        _hub.On<NotificationDto>(HubEvents.Notification, n => Notification?.Invoke(n));
        _hub.On<MessageDto>(HubEvents.Message, m => Message?.Invoke(m));
        _hub.On<Guid>(HubEvents.Changed, id => TransactionChanged?.Invoke(id));
        _hub.On<Guid>(HubEvents.ConversationRead, id => ConversationRead?.Invoke(id));
        // Asking who we are makes the API client notice the ended session and raise its own event.
        _hub.On(HubEvents.SessionEnded, async () => { try { await api.GetAsync<CurrentUserDto>("auth/me", background: true); } catch (ApiException) { } });
        _hub.Reconnecting += _ => { Online?.Invoke(false); return Task.CompletedTask; };
        _hub.Reconnected += _ => { Online?.Invoke(true); Reconnected?.Invoke(); return Task.CompletedTask; };
        _hub.Closed += async _ => { Online?.Invoke(false); if (!_stopped && api.Token is not null) { await Task.Delay(3000); await StartAsync(); Reconnected?.Invoke(); } };
    }

    public async Task StartAsync()
    {
        while (!_stopped && _hub.State == HubConnectionState.Disconnected)
        {
            try { await _hub.StartAsync(); Online?.Invoke(true); return; }
            catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException or OperationCanceledException or System.Net.WebSockets.WebSocketException) { Online?.Invoke(false); await Task.Delay(3000); }
        }
    }
    public async ValueTask DisposeAsync() { _stopped = true; await _hub.DisposeAsync(); }
}
