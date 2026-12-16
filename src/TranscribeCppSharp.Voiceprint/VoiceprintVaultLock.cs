namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Cross-process exclusive lock for one vault store directory. Uses an
/// in-process semaphore plus an OS advisory byte-range lock on a sibling
/// <c>.voiceprint-vault.lock</c> file, acquired in sorted path order for
/// multi-store operations.
/// </summary>
internal sealed class VoiceprintVaultLock : IDisposable
{
    private const string LockFileName = ".voiceprint-vault.lock";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessGates = new(StringComparer.Ordinal);

    private readonly SemaphoreSlim processGate;
    private readonly FileStream stream;
    private bool disposed;

    private VoiceprintVaultLock(SemaphoreSlim processGate, FileStream stream)
    {
        this.processGate = processGate;
        this.stream = stream;
    }

    public static async ValueTask<VoiceprintVaultLock> AcquireAsync(
        string storePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        string lockPath = LockPath(storePath);
        SemaphoreSlim gate = ProcessGates.GetOrAdd(lockPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await AcquireFileLockAsync(gate, lockPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    public static async ValueTask<VoiceprintVaultLockSet> AcquireSetAsync(
        IEnumerable<string> storePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storePaths);
        string[] lockPaths = storePaths
            .Select(LockPath)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var locks = new List<VoiceprintVaultLock>(lockPaths.Length);
        try
        {
            foreach (string lockPath in lockPaths)
            {
                SemaphoreSlim gate = ProcessGates.GetOrAdd(lockPath, static _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    locks.Add(await AcquireFileLockAsync(gate, lockPath, cancellationToken).ConfigureAwait(false));
                }
                catch
                {
                    gate.Release();
                    throw;
                }
            }

            return new VoiceprintVaultLockSet(locks);
        }
        catch
        {
            for (int index = locks.Count - 1; index >= 0; index--)
            {
                locks[index].Dispose();
            }

            throw;
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                stream.Unlock(0, 1);
            }
            else
            {
                UnixFlock.Unlock(stream);
            }
        }
        catch (IOException)
        {
            // Closing the stream below releases the OS lock anyway.
        }
        finally
        {
            stream.Dispose();
            processGate.Release();
        }
    }

    private static async ValueTask<VoiceprintVaultLock> AcquireFileLockAsync(
        SemaphoreSlim gate,
        string lockPath,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(directory))
        {
            OwnerOnlyJsonFile.EnsureDirectory(directory);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileStream? stream = null;
            var options = new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.ReadWrite,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            stream = new FileStream(lockPath, options);
            bool acquired = OperatingSystem.IsWindows()
                ? TryLockWindows(stream)
                : UnixFlock.TryLock(stream);
            if (acquired)
            {
                return new VoiceprintVaultLock(gate, stream);
            }

            stream.Dispose();
            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryLockWindows(FileStream stream)
    {
        try
        {
            stream.Lock(0, 1);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string LockPath(string storePath)
    {
        string fullPath = Path.GetFullPath(storePath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Store path has no directory.", nameof(storePath));
        return Path.Combine(directory, LockFileName);
    }

    [UnsupportedOSPlatform("windows")]
    private static class UnixFlock
    {
        private const int LockExclusiveNonBlocking = 2 | 4;
        private const int LockUnlock = 8;
        private const int Eintr = 4;
        private const int Eagain = 11;
        private const int EwouldblockMac = 35;

        public static bool TryLock(FileStream stream)
        {
            int fd = stream.SafeFileHandle.DangerousGetHandle().ToInt32();
            while (true)
            {
                if (Flock(fd, LockExclusiveNonBlocking) == 0)
                {
                    return true;
                }

                int error = Marshal.GetLastWin32Error();
                if (error is Eagain or EwouldblockMac)
                {
                    return false;
                }

                if (error == Eintr)
                {
                    continue;
                }

                throw new IOException($"flock failed with errno {error}.");
            }
        }

        public static void Unlock(FileStream stream)
        {
            int fd = stream.SafeFileHandle.DangerousGetHandle().ToInt32();
            _ = Flock(fd, LockUnlock);
        }

        [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
        private static extern int Flock(int fileDescriptor, int operation);
    }
}
