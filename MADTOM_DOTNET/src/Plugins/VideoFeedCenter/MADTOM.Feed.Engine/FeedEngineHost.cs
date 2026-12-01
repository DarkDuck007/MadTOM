using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MADTOM.Identity;
using MADTOM.Ipc;
using MADTOM.Protocol.Core.V1;

namespace MADTOM.Feed.Engine;

public sealed class FeedEngineHost : IAsyncDisposable
{
    private readonly FeedManager _feedManager;
    private readonly TrustStore _trustStore;
    private readonly DeviceCertificate _hubCertificate;
    private readonly PairingServer _pairingServer;
    private readonly VideoFeedIpcService _feedIpcService;
    private readonly VideoSourceControlService _sourceControlService;

    private IHost? _host;
    private bool _isDisposed;

    public string LocalAddress { get; private set; } = string.Empty;

    public FeedManager FeedManager => _feedManager;
    public TrustStore TrustStore => _trustStore;
    public DeviceCertificate HubCertificate => _hubCertificate;
    public PairingServer PairingServer => _pairingServer;

    public FeedEngineHost(
        string? recordingsDir = null,
        string? trustStorePath = null,
        string? certPfxPath = null,
        string? hubHost = null,
        int tcpPort = 7443)
    {
        hubHost = !string.IsNullOrEmpty(hubHost) ? hubHost : PairingUtils.GetLocalLanIpAddress();
        _feedManager = new FeedManager(recordingsDir);
        _trustStore = new TrustStore(trustStorePath);

        var defaultPfx = certPfxPath ?? Path.Combine(Path.GetDirectoryName(TrustStore.GetDefaultStorePath())!, "hub_cert.pfx");
        _hubCertificate = DeviceCertificate.LoadOrCreate(defaultPfx, "MADTOM Hub");

        _pairingServer = new PairingServer(_trustStore, _hubCertificate);
        _feedIpcService = new VideoFeedIpcService(_feedManager, _pairingServer, hubHost, tcpPort);
        _sourceControlService = new VideoSourceControlService(_feedManager, _trustStore, hubHost);
    }

    public async Task StartAsync(int tcpPort = 7443, CancellationToken ct = default)
    {
        if (_host != null) return;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2);
            options.Listen(IPAddress.Any, tcpPort, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
                listen.UseHttps(https =>
                {
                    https.ServerCertificate = _hubCertificate.Certificate;
                    https.ClientCertificateMode = Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.AllowCertificate;
                    https.AllowAnyClientCertificate();
                });
            });
        });

        builder.Services.AddGrpc();
        builder.Services.AddSingleton(_feedManager);
        builder.Services.AddSingleton(_pairingServer);
        builder.Services.AddSingleton(_feedIpcService);
        builder.Services.AddSingleton(_sourceControlService);

        var app = builder.Build();
        app.MapGrpcService<VideoFeedIpcService>();
        app.MapGrpcService<VideoSourceControlService>();
        app.MapGrpcService<PairingServer>();
        _host = app;
        await _host.StartAsync(ct);

        var server = _host.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
        var addresses = server.Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>();
        LocalAddress = System.Linq.Enumerable.First(addresses!.Addresses, address => address.StartsWith("http://"));
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_host != null)
        {
            await _host.StopAsync(ct);
            _host.Dispose();
            _host = null;
        }

        await _feedManager.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        await StopAsync();
        _hubCertificate.Dispose();
    }
}
