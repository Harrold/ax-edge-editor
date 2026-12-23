using AxEdgeEditor.App.Resources;
using AxEdgeEditor.App.Services;
using AxEdgeEditor.App.ViewModels;
using AxEdgeEditor.Core.Device;
using AxEdgeEditor.Core.Model;

namespace AxEdgeEditor.App.Tests;

[Collection("ToneBrowser")] // the browser remembers its last library and category in static fields
public class ExpansionToneBrowserTests
{
    private static readonly ToneRef Pizz = new(93, 0, 1);

    private static Library SampleLibrary() => new()
    {
        Programs = [],
        Tones = [new(1, "Big Lead", 34), new(2, "Warm Pad", 36)],
        PresetTones = [new(1, "AX Classic Lead", 34)],
        ExpansionTones = new(
        [
            new("EXZ009", "SymphStr", "Symphonique Strings",
                [new(1, new(93, 0, 0), "Full Strings", 24), new(2, Pizz, "Pizz Section", 24), new(3, new(93, 0, 2), "Tutti Pad", 36)]),
            new("EXZ013", "GrandPno", "Concert Grand", [new(1, new(93, 1, 0), "Concert Grand", 1)]),
            new("EXZ099", "Empty", "", []),
        ], "EXZ009:SymphStr|EXZ013:GrandPno|EXZ099:Empty"),
    };

    public ExpansionToneBrowserTests() => ToneBrowserViewModel.Forget();

    [Fact]
    public void The_browser_lists_each_expansion_and_opens_on_the_parts_expansion_tone()
    {
        var vm = new ToneBrowserViewModel(SampleLibrary(), Pizz, "t");

        // an expansion without tones is left out
        Assert.Equal([Strings.TbUserTones, Strings.TbPresetTones, "Symphonique Strings", "Concert Grand"], vm.Libraries.Select(l => l.Label));
        Assert.Equal(Localization.Format(Strings.TbExpansionRange, "EXZ009"), vm.Libraries[2].Range);
        Assert.Equal(3, vm.Libraries[2].Count);
        Assert.Equal(ToneLibraryId.OfExpansion("EXZ009"), vm.SelectedLibrary?.Id);
        Assert.Equal(Pizz, vm.SelectedTone?.Ref);
        Assert.Equal(2, vm.Categories.Single(c => c.Category == 24).Count);

        vm.SelectedLibrary = vm.Libraries[3];
        vm.SelectedTone = vm.Tones.Single();
        Assert.Equal(new ToneRef(93, 1, 0), vm.SelectedTone.Ref);
        vm.Remember();

        // opened again on a tone it doesn't know, it returns to the last expansion
        var again = new ToneBrowserViewModel(SampleLibrary(), new ToneRef(99, 0, 0), "t");
        Assert.Equal(ToneLibraryId.OfExpansion("EXZ013"), again.SelectedLibrary?.Id);
    }

    [Fact]
    public void A_part_shows_the_expansion_tone_it_plays()
    {
        var program = ProgramData.Partial([]);
        program.Parts[0].Tone = Pizz;
        var editor = new ProgramEditorViewModel(1, program, SampleLibrary(), session: null);
        var part = editor.Parts[0];

        Assert.Equal("Pizz Section", part.ToneName);
        Assert.Equal("EXZ009 002", part.ToneId);
        Assert.StartsWith("Symphonique Strings · ", part.ToneKind);
        Assert.False(part.ShowEditTone);
    }

    [Fact]
    public async Task The_virtual_unit_lists_its_expansion_tones_without_touching_the_cache()
    {
        var file = Path.Combine(Path.GetTempPath(), $"axedge-exp-{Guid.NewGuid():N}.json");
        Environment.SetEnvironmentVariable("AXEDGE_EXPANSION_TONES", file);
        ExpansionToneLibrary.Reset();
        try
        {
            using var session = new AxEdgeSession(new VirtualAxEdge([]) { Latency = TimeSpan.Zero }, writesEnabled: false);
            var list = await ExpansionToneLibrary.EnsureAsync(session);
            Assert.Equal(5, list.Count);
            Assert.Equal("Demo Strings", list.Find(new ToneRef(93, 0, 0))?.Tone.Name);
            Assert.False(File.Exists(file));
            Assert.Equal(0, ExpansionToneLibrary.Cached.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AXEDGE_EXPANSION_TONES", null);
            ExpansionToneLibrary.Reset();
        }
    }
}
