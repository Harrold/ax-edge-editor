using AxEdgeEditor.App.ViewModels;
using AxEdgeEditor.Core.Model;

namespace AxEdgeEditor.App.Tests;

[Collection("ToneBrowser")] // the browser remembers its last library and category in static fields
public class ToneBrowserViewModelTests
{
    private static Library SampleLibrary() => new()
    {
        Programs = [],
        Tones = [new(1, "Big Lead", 34), new(2, "Warm Pad", 36), new(3, "Lead 2", 34)],
        PresetTones = [new(1, "AX Classic Lead", 34), new(2, "Stack Pad", 36), new(3, "Jazz Organ", 6)],
    };

    public ToneBrowserViewModelTests() => ToneBrowserViewModel.Forget();

    [Fact]
    public void Opens_on_the_parts_current_tone()
    {
        var vm = new ToneBrowserViewModel(SampleLibrary(), ToneRef.Preset(2), "t");

        Assert.Equal(ToneLibraryKind.Preset, vm.SelectedLibrary?.Kind);
        Assert.Null(vm.SelectedCategory?.Category);   // "All"
        Assert.Equal(ToneRef.Preset(2), vm.SelectedTone?.Ref);
        Assert.Equal(3, vm.Tones.Count);
    }

    [Fact]
    public void Categories_have_counts_and_All_first()
    {
        var vm = new ToneBrowserViewModel(SampleLibrary(), ToneRef.User(1), "t");

        Assert.Equal(51, vm.Categories.Count);
        Assert.Equal(3, vm.Categories[0].Count);
        Assert.Equal(2, vm.Categories.Single(c => c.Category == 34).Count);
        Assert.True(vm.Categories.Single(c => c.Category == 6).IsEmpty);
    }

    [Fact]
    public void Category_and_search_narrow_the_list_and_keep_a_visible_selection()
    {
        var vm = new ToneBrowserViewModel(SampleLibrary(), ToneRef.User(1), "t");

        vm.SelectedCategory = vm.Categories.Single(c => c.Category == 34);
        Assert.Equal(["Big Lead", "Lead 2"], vm.Tones.Select(t => t.Name));
        Assert.Equal(ToneRef.User(1), vm.SelectedTone?.Ref);

        vm.Search = "2";
        Assert.Equal("Lead 2", Assert.Single(vm.Tones).Name);
        Assert.Null(vm.SelectedTone);                 // the selected tone is filtered out
        Assert.False(vm.CanAccept);
    }

    [Fact]
    public void Switching_library_keeps_the_category_when_it_has_tones()
    {
        var vm = new ToneBrowserViewModel(SampleLibrary(), ToneRef.User(1), "t");
        vm.SelectedCategory = vm.Categories.Single(c => c.Category == 36);

        vm.SelectedLibrary = vm.Libraries.Single(l => l.Kind == ToneLibraryKind.Preset);

        Assert.Equal(36, vm.SelectedCategory?.Category);
        Assert.Equal("Stack Pad", Assert.Single(vm.Tones).Name);
    }

    [Fact]
    public void Empty_preset_library_explains_why()
    {
        var library = SampleLibrary();
        library.PresetTones = [];
        var vm = new ToneBrowserViewModel(library, ToneRef.Preset(5), "t");

        Assert.Equal(ToneLibraryKind.Preset, vm.SelectedLibrary?.Kind);
        Assert.True(vm.IsEmpty);
        Assert.Equal(AxEdgeEditor.App.Resources.Strings.TbNoPresets, vm.EmptyMessage);
    }

    [Fact]
    public void Remembers_the_category_for_the_next_tone_of_that_category()
    {
        var first = new ToneBrowserViewModel(SampleLibrary(), ToneRef.User(1), "t");
        first.SelectedCategory = first.Categories.Single(c => c.Category == 34);
        first.Remember();

        var again = new ToneBrowserViewModel(SampleLibrary(), ToneRef.User(3), "t");
        Assert.Equal(34, again.SelectedCategory?.Category);

        var other = new ToneBrowserViewModel(SampleLibrary(), ToneRef.User(2), "t"); // a pad: not in "Synth Lead"
        Assert.Null(other.SelectedCategory?.Category);
        Assert.Equal(ToneRef.User(2), other.SelectedTone?.Ref);
    }

    [Fact]
    public void Part_tone_setter_changes_the_model_once()
    {
        var program = ProgramData.Partial([]);
        var part = new PartViewModel(program.Parts[0], SampleLibrary());
        var changes = 0;
        program.Changed += _ => changes++;

        part.Tone = ToneRef.Preset(3);
        part.Tone = ToneRef.Preset(3);   // same tone: no edit

        Assert.Equal(ToneRef.Preset(3), program.Parts[0].Tone);
        Assert.Equal("Jazz Organ", part.ToneName);
        Assert.True(changes > 0);
        var after = changes;
        part.Tone = ToneRef.Preset(3);
        Assert.Equal(after, changes);
    }
}
