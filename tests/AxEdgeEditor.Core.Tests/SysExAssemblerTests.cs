using AxEdgeEditor.Core.Device;

namespace AxEdgeEditor.Core.Tests;

public class SysExAssemblerTests
{
    private static (SysExAssembler Assembler, List<byte[]> Got) Create()
    {
        var assembler = new SysExAssembler();
        var got = new List<byte[]>();
        assembler.Message += got.Add;
        return (assembler, got);
    }

    [Fact]
    public void Whole_message_passes_through()
    {
        var (assembler, got) = Create();
        assembler.Feed([0xF0, 0x7E, 0x7F, 0x06, 0x01, 0xF7]);
        Assert.Equal([0xF0, 0x7E, 0x7F, 0x06, 0x01, 0xF7], Assert.Single(got));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(256)]
    public void Pieces_are_joined(int pieceSize)
    {
        var (assembler, got) = Create();
        var msg = new byte[600];
        msg[0] = 0xF0;
        for (var i = 1; i < msg.Length - 1; i++) msg[i] = (byte)(i % 128);
        msg[^1] = 0xF7;

        foreach (var piece in msg.Chunk(pieceSize)) assembler.Feed(piece);

        Assert.Equal(msg, Assert.Single(got));
    }

    [Fact]
    public void Pieces_before_the_first_F0_are_dropped()
    {
        var (assembler, got) = Create();
        assembler.Feed([0x10, 0x20, 0xF7]);
        assembler.Feed([0xF0, 0x41, 0xF7]);
        Assert.Equal([0xF0, 0x41, 0xF7], Assert.Single(got));
    }

    [Fact]
    public void A_new_F0_drops_the_unfinished_message()
    {
        var (assembler, got) = Create();
        assembler.Feed([0xF0, 0x41, 0x10]);
        assembler.Feed([0xF0, 0x42, 0xF7]);
        Assert.Equal([0xF0, 0x42, 0xF7], Assert.Single(got));
    }

    [Fact]
    public void Endless_message_is_dropped()
    {
        var (assembler, got) = Create();
        assembler.Feed([0xF0]);
        var filler = new byte[1024];
        for (var i = 0; i <= SysExAssembler.MaxLength / filler.Length; i++) assembler.Feed(filler);
        assembler.Feed([0xF7]);
        Assert.Empty(got);

        assembler.Feed([0xF0, 0x41, 0xF7]); // and the next one still works
        Assert.Single(got);
    }
}
