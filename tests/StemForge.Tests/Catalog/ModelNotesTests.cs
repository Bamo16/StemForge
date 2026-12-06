namespace StemForge.Tests.Catalog;

public sealed class ModelNotesTests
{
    public static TheoryData<string> Filenames => [.. ModelNotes.Load().Keys];

    [Theory]
    [MemberData(nameof(Filenames))]
    public void Note_IsWellFormed(string filename)
    {
        var note = ModelNotes.For(filename);

        Assert.NotNull(note);
        Assert.Matches(@"^[A-Za-z0-9][A-Za-z0-9_.\-]*\.(ckpt|onnx|yaml|pth)$", filename);
        Assert.False(string.IsNullOrWhiteSpace(note.Summary));
        Assert.NotEmpty(note.Links);
        Assert.All(
            note.Links,
            link =>
            {
                Assert.False(string.IsNullOrWhiteSpace(link.Label));
                Assert.True(Uri.TryCreate(link.Url, UriKind.Absolute, out var uri));
                Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
            }
        );
    }

    [Fact]
    public void For_EveryDrumPickerModel_HasANote()
    {
        string[] drumModels =
        [
            "BS-Roformer-SW.ckpt",
            "htdemucs_ft.yaml",
            "htdemucs.yaml",
            "hdemucs_mmi.yaml",
            "htdemucs_6s.yaml",
            "kuielab_a_drums.onnx",
            "kuielab_b_drums.onnx",
        ];

        Assert.All(drumModels, filename => Assert.NotNull(ModelNotes.For(filename)));
    }

    [Fact]
    public void For_EveryBuiltInPresetModel_HasANote()
    {
        var models = PresetCatalog.BuiltIn.SelectMany(preset => preset.Models ?? []).Distinct().ToList();

        Assert.NotEmpty(models);
        Assert.All(models, filename => Assert.NotNull(ModelNotes.For(filename)));
    }

    [Fact]
    public void For_SpecialPurposeModels_HaveANote()
    {
        string[] special =
        [
            "MDX23C-DrumSep-aufr33-jarredou.ckpt",
            "model_bs_roformer_ep_937_sdr_10.5309.ckpt",
            "dereverb_mel_band_roformer_anvuew_sdr_19.1729.ckpt",
            "dereverb-echo_mel_band_roformer_sdr_13.4843_v2.ckpt",
            "bs_roformer_male_female_by_aufr33_sdr_7.2889.ckpt",
            "mel_band_roformer_crowd_aufr33_viperx_sdr_8.7144.ckpt",
            "mel_band_roformer_bleed_suppressor_v1.ckpt",
        ];

        Assert.All(special, filename => Assert.NotNull(ModelNotes.For(filename)));
    }

    [Fact]
    public void For_IgnoresCase_AndAnswersNullForAModelWithoutANote()
    {
        Assert.NotNull(ModelNotes.For("bs-roformer-sw.CKPT"));
        Assert.Null(ModelNotes.For("UVR-MDX-NET-Voc_FT.onnx"));
    }
}
