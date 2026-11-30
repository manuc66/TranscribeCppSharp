namespace TranscribeCppSharp.UI.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using TranscribeCppSharp.UI.Models;

/// <summary>One saved local voice, with a two-step destructive confirmation.</summary>
public partial class VoiceprintProfileViewModel : ObservableObject
{
    public VoiceprintProfileViewModel(VoiceprintProfile profile)
    {
        PersonId = profile.PersonId;
        DisplayName = profile.DisplayName;
        SampleCount = profile.SampleCount;
        CreatedAt = profile.CreatedAt;
    }

    public string PersonId { get; }
    public string DisplayName { get; }
    public int SampleCount { get; }
    public DateTimeOffset CreatedAt { get; }
    public string SampleText => SampleCount == 1 ? "1 sample" : $"{SampleCount} samples";
    public string CreatedText => CreatedAt.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture);
    public string RemoveLabel => ConfirmRemove ? "Confirm removal" : "Remove";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveLabel))]
    private bool _confirmRemove;
}
