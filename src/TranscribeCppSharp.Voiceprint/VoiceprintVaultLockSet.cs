namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;

/// <summary>Multiple acquired vault locks, released in reverse order.</summary>
internal sealed class VoiceprintVaultLockSet : IDisposable
{
    private readonly IReadOnlyList<VoiceprintVaultLock> locks;

    public VoiceprintVaultLockSet(IReadOnlyList<VoiceprintVaultLock> locks)
    {
        this.locks = locks;
    }

    public void Dispose()
    {
        for (int index = locks.Count - 1; index >= 0; index--)
        {
            locks[index].Dispose();
        }
    }
}
