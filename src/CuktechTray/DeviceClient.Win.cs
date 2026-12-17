using CuktechMible;
using ProbeCs;

namespace CuktechTray;

internal sealed partial class DeviceClient
{
    private static partial async Task<IMibleTransport> OpenTransportAsync(ulong address, CancellationToken ct)
    {
        WinRtMibleLink.Diag = static s => LogSink.Write(s);
        return await WinRtMibleLink.ConnectAsync(address, ct).ConfigureAwait(false);
    }
}
