using TranscribeCppSharp.Interop;

namespace TranscribeCppSharp.UI.Models;

/// <summary>
/// One choice of the transcript-style picker: the native value and the words the
/// reader sees. The enum members carry the <c>TranscriptStyle</c> prefix, which is
/// noise in a ComboBox, so the label lives here (same shape as
/// <see cref="BackendOption"/>).
/// </summary>
/// <param name="Value">The style passed to the run.</param>
/// <param name="Label">Text shown in the picker. Never empty.</param>
public sealed record TranscriptStyleOption(TranscriptStyle Value, string Label);
