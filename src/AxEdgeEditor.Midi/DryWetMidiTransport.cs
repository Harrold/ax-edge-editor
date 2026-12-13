using AxEdgeEditor.Core.Device;
using AxEdgeEditor.Core.Diagnostics;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Multimedia;

namespace AxEdgeEditor.Midi;

/// <summary>USB (and any OS-visible) MIDI port via DryWetMIDI. Windows + macOS (Linux: <see cref="AlsaSeqMidiTransport"/>).</summary>
public sealed class DryWetMidiTransport : IMidiTransport, IMidiNoteSource
{
    private readonly InputDevice _input;
    private readonly OutputDevice _output;

    public string Name { get; }
    public event Action<byte[]>? SysExReceived;
    public event Action<MidiChannelMessage>? ChannelMessage;

    public DryWetMidiTransport(string inputName, string outputName)
    {
        Name = $"in='{inputName}' out='{outputName}'";
        Log.Info("Midi", $"opening {Name}");
        _input = InputDevice.GetByName(inputName);
        _output = OutputDevice.GetByName(outputName);

        _input.EventReceived += (_, e) =>
        {
            if (e.Event is SysExEvent sysEx)
            {
                // DryWetMIDI keeps F7 in Data but not F0.
                var msg = new byte[sysEx.Data.Length + 1];
                msg[0] = 0xF0;
                sysEx.Data.CopyTo(msg, 1);
                SysExReceived?.Invoke(msg);
            }
            else if (e.Event is NoteOnEvent on)
                ChannelMessage?.Invoke(new MidiChannelMessage((byte)(0x90 | on.Channel), (byte)on.NoteNumber, (byte)on.Velocity));
            else if (e.Event is NoteOffEvent off)
                ChannelMessage?.Invoke(new MidiChannelMessage((byte)(0x80 | off.Channel), (byte)off.NoteNumber, (byte)off.Velocity));
            else if (e.Event is ControlChangeEvent cc)
                ChannelMessage?.Invoke(new MidiChannelMessage((byte)(0xB0 | cc.Channel), (byte)cc.ControlNumber, (byte)cc.ControlValue));
        };
        _input.StartEventsListening();
        Log.Info("Midi", $"listening on {Name}");
    }

    public void SendSysEx(byte[] message)
    {
        if (message.Length < 2 || message[0] != 0xF0 || message[^1] != 0xF7)
            throw new ArgumentException("Not a complete SysEx message.");
        _output.SendEvent(new NormalSysExEvent(message[1..]));
    }

    /// <summary>First input/output port pair whose name contains "AX-Edge", or null when the unit isn't connected.</summary>
    public static (string Input, string Output)? FindAxEdge()
    {
        try
        {
            var input = InputNames().FirstOrDefault(n => n.Contains("AX-Edge", StringComparison.OrdinalIgnoreCase));
            var output = OutputNames().FirstOrDefault(n => n.Contains("AX-Edge", StringComparison.OrdinalIgnoreCase));
            return input is null || output is null ? null : (input, output);
        }
        catch (Exception)
        {
            return null; // no MIDI subsystem available
        }
    }

    public static IReadOnlyList<string> InputNames() => InputDevice.GetAll().Select(d => d.Name).ToList();
    public static IReadOnlyList<string> OutputNames() => OutputDevice.GetAll().Select(d => d.Name).ToList();

    public void Dispose()
    {
        _input.StopEventsListening();
        _input.Dispose();
        _output.Dispose();
    }
}

