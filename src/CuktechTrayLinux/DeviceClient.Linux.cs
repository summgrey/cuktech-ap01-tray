using CuktechMible;
using CuktechTrayLinux;

namespace CuktechTray;

internal sealed partial class DeviceClient
{
    private static partial async Task<IMibleTransport> OpenTransportAsync(ulong address, CancellationToken ct)
    {
        BlueZMibleLink.Diag = static s => LogSink.Write(s);
        return await BlueZMibleLink.ConnectAsync(address, ct).ConfigureAwait(false);
    }
}
