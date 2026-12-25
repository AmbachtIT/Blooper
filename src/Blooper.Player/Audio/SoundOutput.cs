using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Blooper.Player.Audio;

/// <summary>A Windows sound output: speakers, a headset, an audio interface.</summary>
public sealed record SoundDevice(string Id, string Name);

/// <summary>The sound output the song and the keyboard's sound play through: a chosen device, or Windows' default.</summary>
public static class SoundOutput
{
    public static IReadOnlyList<SoundDevice> Devices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = new List<SoundDevice>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device) devices.Add(new SoundDevice(device.ID, device.FriendlyName));
        return devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Opens the device (null: Windows' default) for the source, event driven in shared mode; it resamples when
    /// the device runs at another rate. A chosen device that is gone or does not open gives the default one.
    /// </summary>
    public static WasapiOut Open(ISampleProvider source, string? deviceId, int latencyMs)
    {
        if (deviceId is not null)
        {
            WasapiOut? chosen = null;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = enumerator.GetDevice(deviceId);
                if (device.State == DeviceState.Active)
                {
                    chosen = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latencyMs);
                    chosen.Init(source);
                    return chosen;
                }
            }
            catch (Exception) { chosen?.Dispose(); }
        }
        var output = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, latencyMs);
        try { output.Init(source); }
        catch (Exception) { output.Dispose(); throw; }
        return output;
    }
}
