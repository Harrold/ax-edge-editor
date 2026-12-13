using AxEdgeEditor.Core.Device;
using AxEdgeEditor.Core.Diagnostics;

namespace AxEdgeEditor.Midi;

public enum MidiConnectionKind { Usb, Bluetooth }

/// <summary>Steps of opening a Bluetooth connection, for showing progress (USB opens at once).</summary>
public enum ConnectStep { RemovingOldPairing, Connecting, Pairing, OpeningMidi }

/// <summary>
/// A device the editor can connect to. USB: an input + output port pair (DryWetMIDI).
/// Bluetooth: a BLE MIDI device reached directly over GATT – by its Bluetooth address (found by scanning)
/// or by its Windows device id (when it's paired in Windows).
/// </summary>
public sealed record MidiDeviceInfo(string Name, MidiConnectionKind Kind, string InputId, string OutputId)
{
    public ulong? BleAddress { get; init; }
    public bool PairedInWindows { get; init; }

    public bool LooksLikeAxEdge => Name.Contains("AX-Edge", StringComparison.OrdinalIgnoreCase)
                                   || Name.Contains("AX Edge", StringComparison.OrdinalIgnoreCase);

    /// <summary>Stable key for remembering the last used device.</summary>
    public string Key => $"{Kind}:{Name}";

    public async Task<IMidiTransport> OpenAsync(Action<ConnectStep>? step = null)
    {
        switch (Kind)
        {
            case MidiConnectionKind.Usb when OperatingSystem.IsLinux():
                return new AlsaSeqMidiTransport(InputId, OutputId);
            case MidiConnectionKind.Usb:
                return new DryWetMidiTransport(InputId, OutputId);
#if WINDOWS
            case MidiConnectionKind.Bluetooth when BleAddress is { } address:
                // the AX-Edge only talks MIDI on the connection it was paired on
                return await BleGattMidiTransport.OpenWithPairingAsync(address, Name, step: step);
            case MidiConnectionKind.Bluetooth:
                return await BleGattMidiTransport.OpenAsync(InputId, Name);
#endif
            default:
                await Task.CompletedTask;
                throw new PlatformNotSupportedException("Bluetooth MIDI is only supported on Windows for now.");
        }
    }
}

/// <summary>
/// Finds MIDI devices: USB ports via DryWetMIDI (WinMM, CoreMIDI) or the ALSA sequencer on Linux,
/// and (on Windows) Bluetooth LE MIDI devices.
/// </summary>
public static class MidiDevices
{
    /// <summary>How long to listen for Bluetooth advertisements.</summary>
    public static TimeSpan BluetoothScanTime { get; set; } = TimeSpan.FromSeconds(3);

    public static async Task<IReadOnlyList<MidiDeviceInfo>> FindAllAsync()
    {
        var result = new List<MidiDeviceInfo>();

        // USB / classic ports: pair inputs and outputs with the same name
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // an ALSA port is input and output at once, addressed as client:port
                foreach (var (id, name) in AlsaSeqMidiTransport.Ports())
                    result.Add(new MidiDeviceInfo(name, MidiConnectionKind.Usb, id, id));
            }
            else
            {
                var outs = DryWetMidiTransport.OutputNames();
                foreach (var input in DryWetMidiTransport.InputNames().Distinct())
                {
                    var output = outs.FirstOrDefault(o => o == input)
                                 ?? outs.FirstOrDefault(o => Similar(o, input));
                    if (output is not null) result.Add(new MidiDeviceInfo(input, MidiConnectionKind.Usb, input, output));
                }
            }
        }
        catch (Exception ex)
        {
            // no MIDI subsystem (on Linux e.g. no access to /dev/snd/seq)
            Log.Warn("Midi", $"listing MIDI ports failed: {ex.Message}");
        }

#if WINDOWS
        try
        {
            // Found by scanning (it advertises whenever nothing is connected to it); connecting pairs on the open link.
            foreach (var (address, name) in await BleGattMidiTransport.ScanAsync(BluetoothScanTime))
                result.Add(new MidiDeviceInfo(name, MidiConnectionKind.Bluetooth, "", "") { BleAddress = address });

            // Paired earlier but not seen in this scan: still offer it (connecting re-pairs on the open link).
            foreach (var (address, name) in await BleGattMidiTransport.FindPairedAddressesAsync())
                if (result.All(r => r.BleAddress != address))
                    result.Add(new MidiDeviceInfo(name, MidiConnectionKind.Bluetooth, "", "") { BleAddress = address, PairedInWindows = true });
        }
        catch (Exception)
        {
            // Bluetooth not available
        }
#else
        await Task.CompletedTask;
#endif
        // AX-Edge first
        return result.OrderByDescending(d => d.LooksLikeAxEdge).ThenBy(d => d.Kind).ThenBy(d => d.Name).ToList();
    }

    private static bool Similar(string a, string b) => Normalize(a) == Normalize(b);

    private static string Normalize(string s) =>
        new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant()
            .Replace("midiin", "").Replace("midiout", "").Replace("in", "").Replace("out", "");
}
