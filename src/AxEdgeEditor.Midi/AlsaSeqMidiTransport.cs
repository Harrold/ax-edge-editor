using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AxEdgeEditor.Core.Device;
using AxEdgeEditor.Core.Diagnostics;

namespace AxEdgeEditor.Midi;

/// <summary>
/// USB (and any other) MIDI port on Linux through the ALSA sequencer (libasound). Every Linux MIDI program shares this
/// layer, PipeWire included, so the editor and e.g. a DAW can use the AX-Edge at the same time.
/// A port is addressed as "client:port" (e.g. "36:0", as <c>aconnect -l</c> shows it).
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class AlsaSeqMidiTransport : IMidiTransport, IMidiNoteSource
{
    private const string ClientName = "AX Edge Editor";

    // Separate handles for input and output: an alsa-lib handle is not thread safe and input is read on its own thread.
    private readonly IntPtr _in;
    private readonly IntPtr _out;
    private readonly int _outPort;
    private readonly (byte Client, byte Port) _source;
    private readonly SysExAssembler _assembler = new();
    private readonly Thread _reader;
    private readonly object _sendLock = new();
    private readonly byte[] _event = new byte[Native.EventSize];
    private volatile bool _stop;

    public string Name { get; }
    public event Action<byte[]>? SysExReceived;
    public event Action<MidiChannelMessage>? ChannelMessage;

    public AlsaSeqMidiTransport(string inputId, string outputId)
    {
        Name = $"in={inputId} out={outputId}";
        Log.Info("Midi", $"opening ALSA {Name}");
        _source = ParseAddress(inputId);
        var dest = ParseAddress(outputId);
        _assembler.Message += m => SysExReceived?.Invoke(m);

        try
        {
            _in = Open(Native.OpenInput, nonBlocking: true);
            var inPort = Check(Native.snd_seq_create_simple_port(_in, "from AX-Edge",
                Native.CapWrite | Native.CapSubsWrite, Native.TypeMidiGeneric | Native.TypeApplication), "create input port");
            Check(Native.snd_seq_connect_from(_in, inPort, _source.Client, _source.Port), $"subscribe to {inputId}");

            _out = Open(Native.OpenOutput, nonBlocking: false);
            _outPort = Check(Native.snd_seq_create_simple_port(_out, "to AX-Edge",
                Native.CapRead | Native.CapSubsRead, Native.TypeMidiGeneric | Native.TypeApplication), "create output port");
            Check(Native.snd_seq_connect_to(_out, _outPort, dest.Client, dest.Port), $"connect to {outputId}");
        }
        catch
        {
            CloseHandles();
            throw;
        }

        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "ALSA MIDI in" };
        _reader.Start();
        Log.Info("Midi", $"listening on ALSA {Name}");
    }

    public void SendSysEx(byte[] message)
    {
        if (message.Length < 2 || message[0] != 0xF0 || message[^1] != 0xF7)
            throw new ArgumentException("Not a complete SysEx message.");
        lock (_sendLock)
        {
            ObjectDisposedException.ThrowIf(_stop, this);
            var pin = GCHandle.Alloc(message, GCHandleType.Pinned);
            try
            {
                var ev = _event.AsSpan();
                ev.Clear();
                ev[Native.OffType] = Native.EventSysEx;
                ev[Native.OffFlags] = Native.FlagLengthVariable;
                ev[Native.OffQueue] = Native.QueueDirect;
                ev[Native.OffSourcePort] = (byte)_outPort;
                ev[Native.OffDestClient] = Native.AddressSubscribers;
                ev[Native.OffDestPort] = Native.AddressUnknown;
                BinaryPrimitives.WriteUInt32LittleEndian(ev[Native.OffExtLen..], (uint)message.Length);
                BinaryPrimitives.WriteInt64LittleEndian(ev[Native.OffExtPtr..], pin.AddrOfPinnedObject());
                Check(Native.snd_seq_event_output_direct(_out, _event), "send SysEx");
            }
            finally
            {
                pin.Free();
            }
        }
    }

    private void ReadLoop()
    {
        var fds = new Native.PollFd[Math.Max(1, Native.snd_seq_poll_descriptors_count(_in, Native.PollIn))];
        var count = Native.snd_seq_poll_descriptors(_in, fds, (uint)fds.Length, Native.PollIn);
        while (!_stop)
        {
            // short timeout so Dispose doesn't wait long
            if (Native.poll(fds, (nuint)count, 200) < 0 && Marshal.GetLastPInvokeError() != Native.EINTR)
                Thread.Sleep(50);
            while (!_stop)
            {
                var result = Native.snd_seq_event_input(_in, out var ev);
                if (result == -Native.EAGAIN) break; // nothing more for now
                if (result == -Native.ENOSPC)
                {
                    Log.Warn("Midi", "ALSA input overrun, some MIDI data was lost");
                    _assembler.Reset();
                    continue;
                }
                if (result < 0)
                {
                    Log.Warn("Midi", $"ALSA input: {Native.Error(result)}");
                    break;
                }
                try
                {
                    Handle(ev);
                }
                catch (Exception ex)
                {
                    Log.Error("Midi", "handling ALSA input failed", ex);
                }
            }
        }
    }

    private void Handle(IntPtr ev)
    {
        // only what the unit sends (another program could connect to our port too)
        if (Marshal.ReadByte(ev, Native.OffSourceClient) != _source.Client
            || Marshal.ReadByte(ev, Native.OffSourcePort) != _source.Port)
            return;

        switch (Marshal.ReadByte(ev, Native.OffType))
        {
            case Native.EventSysEx:
                var length = Marshal.ReadInt32(ev, Native.OffExtLen);
                var data = Marshal.ReadIntPtr(ev, Native.OffExtPtr);
                if (length <= 0 || data == IntPtr.Zero) return;
                var piece = new byte[length];
                Marshal.Copy(data, piece, 0, length);
                _assembler.Feed(piece);
                break;
            case Native.EventNoteOn:
                ChannelMessage?.Invoke(new MidiChannelMessage((byte)(0x90 | Channel(ev)),
                    Marshal.ReadByte(ev, Native.OffNoteNote), Marshal.ReadByte(ev, Native.OffNoteVelocity)));
                break;
            case Native.EventNoteOff:
                ChannelMessage?.Invoke(new MidiChannelMessage((byte)(0x80 | Channel(ev)),
                    Marshal.ReadByte(ev, Native.OffNoteNote), Marshal.ReadByte(ev, Native.OffNoteVelocity)));
                break;
            case Native.EventController:
                ChannelMessage?.Invoke(new MidiChannelMessage((byte)(0xB0 | Channel(ev)),
                    (byte)Marshal.ReadInt32(ev, Native.OffControlParam), (byte)Marshal.ReadInt32(ev, Native.OffControlValue)));
                break;
        }

        static int Channel(IntPtr ev) => Marshal.ReadByte(ev, Native.OffChannel) & 0x0F;
    }

    /// <summary>MIDI ports another program can both read from and write to, as ("client:port", port name).</summary>
    public static IReadOnlyList<(string Id, string Name)> Ports()
    {
        var result = new List<(string, string)>();
        var seq = Open(Native.OpenOutput, nonBlocking: true, named: false);
        IntPtr client = IntPtr.Zero, port = IntPtr.Zero;
        try
        {
            var self = Native.snd_seq_client_id(seq);
            Check(Native.snd_seq_client_info_malloc(out client), "list clients");
            Check(Native.snd_seq_port_info_malloc(out port), "list ports");
            const uint both = Native.CapRead | Native.CapSubsRead | Native.CapWrite | Native.CapSubsWrite;

            Native.snd_seq_client_info_set_client(client, -1);
            while (Native.snd_seq_query_next_client(seq, client) >= 0)
            {
                var id = Native.snd_seq_client_info_get_client(client);
                if (id == Native.ClientSystem || id == self) continue;
                Native.snd_seq_port_info_set_client(port, id);
                Native.snd_seq_port_info_set_port(port, -1);
                while (Native.snd_seq_query_next_port(seq, port) >= 0)
                {
                    var caps = Native.snd_seq_port_info_get_capability(port);
                    if ((caps & both) != both || (caps & Native.CapNoExport) != 0) continue;
                    var name = Marshal.PtrToStringUTF8(Native.snd_seq_port_info_get_name(port)) ?? "";
                    result.Add(($"{id}:{Native.snd_seq_port_info_get_port(port)}", name.Trim()));
                }
            }
        }
        finally
        {
            if (port != IntPtr.Zero) Native.snd_seq_port_info_free(port);
            if (client != IntPtr.Zero) Native.snd_seq_client_info_free(client);
            Native.snd_seq_close(seq);
        }
        return result;
    }

    public void Dispose()
    {
        lock (_sendLock)
        {
            if (_stop) return;
            _stop = true;
        }
        _reader.Join(TimeSpan.FromSeconds(2));
        CloseHandles();
        Log.Info("Midi", $"closed ALSA {Name}");
    }

    private void CloseHandles()
    {
        if (_in != IntPtr.Zero) Native.snd_seq_close(_in);
        if (_out != IntPtr.Zero) Native.snd_seq_close(_out);
    }

    private static IntPtr Open(int streams, bool nonBlocking, bool named = true)
    {
        // the event layout below (pointer at offset 20, 28 bytes) is the 64-bit one
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("ALSA MIDI needs a 64-bit system.");
        Check(Native.snd_seq_open(out var seq, "default", streams, nonBlocking ? Native.NonBlock : 0), "open the ALSA sequencer");
        if (named) Native.snd_seq_set_client_name(seq, ClientName);
        return seq;
    }

    private static (byte Client, byte Port) ParseAddress(string id)
    {
        var parts = id.Split(':');
        if (parts.Length == 2 && byte.TryParse(parts[0], out var client) && byte.TryParse(parts[1], out var port))
            return (client, port);
        throw new ArgumentException($"Not an ALSA port address (client:port): '{id}'.");
    }

    private static int Check(int result, string what) =>
        result >= 0 ? result : throw new IOException($"ALSA: could not {what}: {Native.Error(result)}");

    /// <summary>libasound / libc. Offsets and constants checked against alsa/seq_event.h (64-bit little endian: x86-64, arm64).</summary>
    private static class Native
    {
        private const string Lib = "libasound.so.2";

        public const int OpenOutput = 1, OpenInput = 2, NonBlock = 1;
        public const uint CapRead = 1, CapWrite = 2, CapSubsRead = 32, CapSubsWrite = 64, CapNoExport = 128;
        public const uint TypeMidiGeneric = 2, TypeApplication = 1 << 20;
        public const int ClientSystem = 0;
        public const byte EventNoteOn = 6, EventNoteOff = 7, EventController = 10, EventSysEx = 130;
        public const byte FlagLengthVariable = 4, QueueDirect = 253, AddressSubscribers = 254, AddressUnknown = 253;
        public const short PollIn = 1;
        public const int EAGAIN = 11, EINTR = 4, ENOSPC = 28;

        // snd_seq_event_t: 28 bytes, packed
        public const int EventSize = 28;
        public const int OffType = 0, OffFlags = 1, OffQueue = 3, OffSourceClient = 12, OffSourcePort = 13,
            OffDestClient = 14, OffDestPort = 15;
        public const int OffExtLen = 16, OffExtPtr = 20; // data.ext (sysex)
        public const int OffChannel = 16, OffNoteNote = 17, OffNoteVelocity = 18; // data.note
        public const int OffControlParam = 20, OffControlValue = 24; // data.control

        [StructLayout(LayoutKind.Sequential)]
        public struct PollFd
        {
            public int Fd;
            public short Events;
            public short Revents;
        }

        public static string Error(int code) => Marshal.PtrToStringUTF8(snd_strerror(code)) ?? $"error {code}";

        [DllImport(Lib)] public static extern int snd_seq_open(out IntPtr seq, string name, int streams, int mode);
        [DllImport(Lib)] public static extern int snd_seq_close(IntPtr seq);
        [DllImport(Lib)] public static extern int snd_seq_client_id(IntPtr seq);
        [DllImport(Lib)] public static extern int snd_seq_set_client_name(IntPtr seq, string name);
        [DllImport(Lib)] public static extern int snd_seq_create_simple_port(IntPtr seq, string name, uint caps, uint type);
        [DllImport(Lib)] public static extern int snd_seq_connect_from(IntPtr seq, int myPort, int srcClient, int srcPort);
        [DllImport(Lib)] public static extern int snd_seq_connect_to(IntPtr seq, int myPort, int destClient, int destPort);
        [DllImport(Lib)] public static extern int snd_seq_poll_descriptors_count(IntPtr seq, short events);
        [DllImport(Lib)] public static extern int snd_seq_poll_descriptors(IntPtr seq, [Out] PollFd[] fds, uint space, short events);
        [DllImport(Lib)] public static extern int snd_seq_event_input(IntPtr seq, out IntPtr ev);
        [DllImport(Lib)] public static extern int snd_seq_event_output_direct(IntPtr seq, byte[] ev);
        [DllImport(Lib)] public static extern IntPtr snd_strerror(int error);

        [DllImport(Lib)] public static extern int snd_seq_client_info_malloc(out IntPtr info);
        [DllImport(Lib)] public static extern void snd_seq_client_info_free(IntPtr info);
        [DllImport(Lib)] public static extern void snd_seq_client_info_set_client(IntPtr info, int client);
        [DllImport(Lib)] public static extern int snd_seq_client_info_get_client(IntPtr info);
        [DllImport(Lib)] public static extern int snd_seq_query_next_client(IntPtr seq, IntPtr info);

        [DllImport(Lib)] public static extern int snd_seq_port_info_malloc(out IntPtr info);
        [DllImport(Lib)] public static extern void snd_seq_port_info_free(IntPtr info);
        [DllImport(Lib)] public static extern void snd_seq_port_info_set_client(IntPtr info, int client);
        [DllImport(Lib)] public static extern void snd_seq_port_info_set_port(IntPtr info, int port);
        [DllImport(Lib)] public static extern int snd_seq_port_info_get_port(IntPtr info);
        [DllImport(Lib)] public static extern uint snd_seq_port_info_get_capability(IntPtr info);
        [DllImport(Lib)] public static extern IntPtr snd_seq_port_info_get_name(IntPtr info);
        [DllImport(Lib)] public static extern int snd_seq_query_next_port(IntPtr seq, IntPtr info);

        [DllImport("libc", SetLastError = true)] public static extern int poll([In, Out] PollFd[] fds, nuint count, int timeout);
    }
}
