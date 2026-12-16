namespace TranscribeCppSharp.Voiceprint;

using System;

/// <summary>
/// Raised when the operating-system vault or its voiceprint encryption key is
/// unavailable or cannot be used. The app fails closed instead of writing
/// voiceprints in plaintext.
/// </summary>
public sealed class VoiceprintVaultException : Exception
{
    /// <summary>Creates an exception with a user-readable message.</summary>
    public VoiceprintVaultException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an exception with a user-readable message and an inner cause.</summary>
    public VoiceprintVaultException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
