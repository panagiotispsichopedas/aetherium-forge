using System.Runtime.InteropServices;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Recognises errors that mean the GPU device was lost (IMPLEMENTATION_GUIDE §9a, device-hang recovery): <c>887A0006</c>
/// (<c>DXGI_ERROR_DEVICE_HUNG</c>, usually the TDR watchdog after a command ran about 2 s), <c>887A0005</c> (<c>DXGI_ERROR_DEVICE_REMOVED</c>)
/// and <c>887A0007</c> (<c>DXGI_ERROR_DEVICE_RESET</c>).
/// </summary>
/// <remarks>
/// ONNX Runtime's DirectML provider reports these as an <c>OnnxRuntimeException</c> whose message carries the <c>HRESULT</c> in hex; other
/// callers may surface a <see cref="COMException"/> with the <c>HRESULT</c> set. Both are checked, including inner exceptions. A lost
/// device makes every session on it unusable: the session must be disposed and created again.
/// </remarks>
public static class DeviceLostErrors
{
    /// <summary><c>DXGI_ERROR_DEVICE_REMOVED</c>.</summary>
    public const int DeviceRemoved = unchecked((int)0x887A0005);

    /// <summary><c>DXGI_ERROR_DEVICE_HUNG</c>.</summary>
    public const int DeviceHung = unchecked((int)0x887A0006);

    /// <summary><c>DXGI_ERROR_DEVICE_RESET</c>.</summary>
    public const int DeviceReset = unchecked((int)0x887A0007);

    private static readonly string[] _markers =
    [
        "887A0005",
        "887A0006",
        "887A0007",
        "DXGI_ERROR_DEVICE_REMOVED",
        "DXGI_ERROR_DEVICE_HUNG",
        "DXGI_ERROR_DEVICE_RESET",
    ];

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="exception"/> or an inner exception reports a lost device.
    /// </summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns><see langword="true"/> for a hung, removed or reset device.</returns>
    public static bool IsDeviceLost(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is GpuHangException)
            {
                return false;
            }

            if (current.HResult is DeviceRemoved or DeviceHung or DeviceReset)
            {
                return true;
            }

            var message = current.Message;
            foreach (var marker in _markers)
            {
                if (message.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
