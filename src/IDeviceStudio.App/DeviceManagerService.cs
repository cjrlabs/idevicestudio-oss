using IDeviceStudio.Core.Devices;
using Microsoft.Extensions.Hosting;

namespace IDeviceStudio.App;

/// <summary>Starts the device manager with the host and shuts it down cleanly on exit.</summary>
internal sealed class DeviceManagerService(IDeviceManager manager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        manager.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await manager.DisposeAsync().ConfigureAwait(false);
}
