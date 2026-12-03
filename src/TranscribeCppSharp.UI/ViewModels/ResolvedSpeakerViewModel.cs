namespace TranscribeCppSharp.UI.ViewModels;

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.Voiceprint;

/// <summary>A speaker suggestion with an optional name the reader may save.</summary>
public partial class ResolvedSpeakerViewModel : ObservableObject
{
    public ResolvedSpeakerViewModel(ResolvedSpeaker speaker)
    {
        SpeakerId = speaker.SpeakerId;
        Decision = speaker.Decision;
        PersonId = speaker.PersonId;
        DisplayName = speaker.DisplayName;
        UnknownId = speaker.UnknownId;
        Score = speaker.Score;
        Margin = speaker.Margin;
        TalkTime = speaker.TalkTime;
    }

    public int SpeakerId { get; }
    public SpeakerIdentityDecision Decision { get; }
    public string? PersonId { get; }
    public string? DisplayName { get; }
    public string? UnknownId { get; }
    public double Score { get; }
    public double Margin { get; }
    public TimeSpan TalkTime { get; }

    public string SpeakerLabel => $"Speaker {SpeakerId}";
    public bool IsKnown => Decision == SpeakerIdentityDecision.Known;
    public bool IsAmbiguous => Decision == SpeakerIdentityDecision.Ambiguous;
    public bool CanName => !IsKnown;
    public bool HasUsableSample => TalkTime >= TimeSpan.FromSeconds(1);
    public string SampleProblem => HasUsableSample
        ? string.Empty
        : "This speaker has less than one second of attributed speech; there is nothing usable to enroll.";
    public bool ShowSampleProblem => CanName && !HasUsableSample;
    public string TalkTimeText => TalkTime.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
    public string StatusLabel => Decision switch
    {
        SpeakerIdentityDecision.Known => "Recognized",
        SpeakerIdentityDecision.Ambiguous => "Possible match",
        _ => "Not recognized",
    };
    public string StatusHint => Decision switch
    {
        SpeakerIdentityDecision.Known => DisplayName ?? "A saved voice matched",
        SpeakerIdentityDecision.Ambiguous => DisplayName is { Length: > 0 } candidate
            ? $"Could be {candidate}; not applied automatically"
            : "More than one saved voice may fit",
        _ => "No saved voice matched confidently",
    };
    public string ScoreHint => double.IsFinite(Score)
        ? $"Cosine {Score:0.000} · margin {Margin:0.000}. This is a similarity score, not a probability."
        : "No usable match score.";

    [ObservableProperty]
    private string _newName = string.Empty;

    public bool CanSaveName => CanName && HasUsableSample && !string.IsNullOrWhiteSpace(NewName);

    partial void OnNewNameChanged(string value) => OnPropertyChanged(nameof(CanSaveName));
}
