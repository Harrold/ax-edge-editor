namespace AxEdgeEditor.Core.Device;

/// <summary>
/// Joins a SysEx message that arrives in pieces (the ALSA sequencer splits long ones) back into one F0 … F7 message.
/// A piece starting with F0 starts a new message; anything before the first F0 is dropped.
/// </summary>
public sealed class SysExAssembler
{
    /// <summary>Longest message kept; a stream without F7 beyond this is dropped instead of growing forever.</summary>
    public const int MaxLength = 64 * 1024;

    private readonly List<byte> _buffer = [];
    private bool _inMessage;

    public event Action<byte[]>? Message;

    public void Feed(ReadOnlySpan<byte> piece)
    {
        if (piece.IsEmpty) return;
        if (piece[0] == 0xF0)
        {
            _buffer.Clear(); // an unfinished message before it is lost anyway
            _inMessage = true;
        }
        if (!_inMessage) return;

        _buffer.AddRange(piece);
        if (_buffer.Count > MaxLength)
        {
            Reset();
            return;
        }
        if (piece[^1] != 0xF7) return;

        var message = _buffer.ToArray();
        Reset();
        Message?.Invoke(message);
    }

    public void Reset()
    {
        _buffer.Clear();
        _inMessage = false;
    }
}
