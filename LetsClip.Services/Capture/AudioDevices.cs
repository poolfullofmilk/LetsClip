using System.Diagnostics;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NLog;

namespace LetsClip.Services.Capture;

public static partial class AudioDevices
{
    // An Empty Id Follows The Windows Default Device
    public const string AutomaticId = "";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // PKEY_Devices_AudioDevice_RawProcessingSupported
    private static readonly PropertyKey s_rawSupported = new(
        new Guid("8943b373-388c-4395-b557-bc6dbaffafdb"),
        2
    );

    static AudioDevices()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static IReadOnlyList<AudioDeviceInfo> Playback()
    {
        return List(DataFlow.Render);
    }

    public static IReadOnlyList<AudioDeviceInfo> Microphones()
    {
        return List(DataFlow.Capture);
    }

    public static IDisposable WatchChanges(Action changed)
    {
        var enumerator = new MMDeviceEnumerator();
        var notifications = enumerator.CreateNotificationClient(useSynchronizationContext: false);
        notifications.DeviceAdded += (_, _) => changed();
        notifications.DeviceRemoved += (_, _) => changed();
        notifications.DeviceStateChanged += (_, _) => changed();
        notifications.DefaultDeviceChanged += (_, _) => changed();
        return new DeviceWatch(enumerator, notifications);
    }

    public static bool IsOutputPlaying()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (
                !enumerator.TryGetDefaultAudioEndpoint(
                    DataFlow.Render,
                    Role.Console,
                    out var output
                )
            )
            {
                return false;
            }

            using (output)
            {
                return output.AudioMeterInformation.MasterPeakValue > 0;
            }
        }
        catch (Exception)
        {
            // A Sound Never Ends LetsClip, Unknown Reads As Idle
            return false;
        }
    }

    public static IReadOnlyDictionary<int, bool> SoundingProcesses()
    {
        // Every Process With Sound On Any Output, True While Heard
        Dictionary<int, bool> processes = [];
        using var enumerator = new MMDeviceEnumerator();
        using var endpoints = enumerator.EnumerateAudioEndPoints(
            DataFlow.Render,
            DeviceState.Active
        );
        foreach (var endpoint in endpoints)
        {
            try
            {
                using (endpoint)
                {
                    using var manager = endpoint.AudioSessionManager;
                    using var sessions = manager.Sessions;
                    for (var index = 0; index < sessions.Count; index++)
                    {
                        using var session = sessions[index];
                        var process = (int)session.GetProcessID;
                        var volume = session.SimpleAudioVolume;
                        var isPlaying =
                            session.AudioMeterInformation.MasterPeakValue > 0
                            && !volume.Mute
                            && volume.Volume > 0;
                        processes[process] = isPlaying || processes.GetValueOrDefault(process);
                    }
                }
            }
            catch (COMException)
            {
                // An Output Pulled Out Meanwhile, The Others Still Count
            }
        }

        // Windows' Own Sounds Have No Process
        processes.Remove(0);
        return processes;
    }

    public static WasapiRecorderBuilder WithRawWhereOffered(
        this WasapiRecorderBuilder builder,
        MMDevice microphone
    )
    {
        // Outside Windows' Voice Processing, Which A Call Uses And Costs
        // A Fifth Of A Core, Where The Device Offers That
        return microphone.Properties.TryGetValue(s_rawSupported, out bool raw) && raw
            ? builder.WithRawMode()
            : builder;
    }

    public static MMDevice? Find(MMDeviceEnumerator enumerator, string id)
    {
        // The Picked Device While Active, Else None, The Caller Owns It
        try
        {
            var device = id.Length > 0 ? enumerator.GetDevice(id) : null;
            if (device is { State: DeviceState.Active })
            {
                return device;
            }

            device?.Dispose();
            return null;
        }
        catch (COMException)
        {
            // A Device Windows No Longer Knows
            return null;
        }
    }

    private static List<AudioDeviceInfo> List(DataFlow flow)
    {
        try
        {
            // Each Device Read Once, Then Let Go
            using var enumerator = new MMDeviceEnumerator();
            var defaultId = enumerator.TryGetDefaultAudioEndpoint(
                flow,
                Role.Console,
                out var current
            )
                ? current.ID
                : null;
            current?.Dispose();
            using var endpoints = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
            List<AudioDeviceInfo> devices =
            [
                .. endpoints
                    .Select(device =>
                    {
                        using (device)
                        {
                            var (name, adapter) = NamesOf(
                                device.FriendlyName,
                                device.DeviceFriendlyName
                            );
                            return new AudioDeviceInfo(
                                device.ID,
                                name,
                                adapter,
                                device.ID == defaultId
                            );
                        }
                    })
                    .OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(device => device.Adapter, StringComparer.CurrentCultureIgnoreCase),
            ];
            s_logger.Debug(
                $"Found Audio Devices: Kind={flow}, List=[{string.Join("; ", devices.Select(device => $"{device.Name} ({device.Adapter}){(device.IsDefault ? " Default" : "")}"))}]"
            );
            return devices;
        }
        catch (COMException exception)
        {
            // No Audio Service Means No Devices, Never A Crash
            s_logger.Warn($"Failed To List Audio Devices: Error={exception.GetType().Name}");
            return [];
        }
    }

    private static (string Name, string? Adapter) NamesOf(string friendlyName, string? adapterName)
    {
        // Windows' Own Split, Microphone Array With Its Adapter Beside It
        var suffix = $" ({adapterName})";
        var endpoint =
            adapterName is { Length: > 0 }
            && friendlyName.EndsWith(suffix, StringComparison.Ordinal)
                ? friendlyName[..^suffix.Length]
                : friendlyName;
        var name = Formatter.CleanName(endpoint) ?? friendlyName;
        var adapter = Formatter.CleanName(adapterName);
        return (name, adapter == name ? null : adapter);
    }

    private sealed class DeviceWatch(
        MMDeviceEnumerator enumerator,
        MMDeviceNotificationClient notifications
    ) : IDisposable
    {
        public void Dispose()
        {
            notifications.Dispose();
            enumerator.Dispose();
            GC.SuppressFinalize(this);
        }
    }

    private static bool SelfTestPasses()
    {
        return NamesOf(
                "Microphone Array (Intel® Smart Sound Technologie voor digitale microfoons)",
                "Intel® Smart Sound Technologie voor digitale microfoons"
            ) == ("Microphone Array", "Intel Smart Sound Technologie voor digitale microfoons")
            && NamesOf("Headphones (G522)", "G522") == ("Headphones", "G522")
            && NamesOf("Luidsprekers (Realtek(R) Audio)", "Realtek(R) Audio")
                == ("Luidsprekers", "Realtek Audio")
            && NamesOf("Speakers", null) == ("Speakers", null)
            && NamesOf("Odd (Name)", "Other") == ("Odd (Name)", "Other");
    }
}
