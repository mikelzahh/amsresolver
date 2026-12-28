using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace AMSResolver.Service;

[SupportedOSPlatform("windows")]
internal sealed partial class DatagramSnapshot(string mapName)
{
    public string? ReadMarker()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
            using var stream = map.CreateViewStream(0, 8192, MemoryMappedFileAccess.Read);
            var bytes = new byte[8192];
            stream.ReadExactly(bytes);
            var text = Encoding.UTF8.GetString(bytes);
            foreach (var record in text.Split('*'))
            {
                var match = Marker().Match(record.TrimStart('\0'));
                if (match.Success)
                    return match.Groups[1].Value;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The producer can remove or recreate the mapping between cycles.
        }
        return null;
    }

    [GeneratedRegex(@"\A(?=[^*\x00\r\n]*[0-9])([^*\x00\r\n]+? {6}[^*\x00\r\n]+?) {6}000 \z")]
    private static partial Regex Marker();
}

internal sealed class DatagramActivity(TimeSpan timeout, TimeProvider clock)
{
    private string? lastMarker;
    private long observedAt;
    private bool healthy;

    public bool? Observe(bool running, string? marker)
    {
        if (!running)
        {
            lastMarker = null;
            healthy = false;
            return null;
        }
        if (marker is null)
            return null;

        if (lastMarker != marker)
        {
            healthy = lastMarker is not null;
            lastMarker = marker;
            observedAt = clock.GetTimestamp();
        }
        else if (clock.GetElapsedTime(observedAt) >= timeout)
        {
            healthy = false;
            return false;
        }

        return healthy ? true : null;
    }
}
