namespace TranscribeCppSharp.Voiceprint.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp.Voiceprint;
using Xunit;

public sealed class EncryptedVaultStoresTests
{
    private const string KeyName = "voiceprints";

    [Fact]
    public async Task VoiceprintsAndUnknownSpeakersAreEncryptedAtRest()
    {
        string directory = NewDirectory();
        string voiceprintPath = Path.Combine(directory, "voiceprints.json");
        string unknownPath = Path.Combine(directory, "unknown-speakers.json");
        var vault = new FakeVault();
        try
        {
            var voiceprints = new EncryptedJsonVoiceprintStore(voiceprintPath, vault);
            var unknowns = new EncryptedJsonUnknownSpeakerStore(unknownPath, vault);

            await voiceprints.AddOrUpdateAsync(Print("person-1", "Alice"));
            await unknowns.AddOrUpdateAsync(Pending("unknown-1", "Alice source"));

            byte[] voiceBytes = File.ReadAllBytes(voiceprintPath);
            byte[] unknownBytes = File.ReadAllBytes(unknownPath);
            Assert.True(VaultCipher.HasMagic(voiceBytes));
            Assert.True(VaultCipher.HasMagic(unknownBytes));
            Assert.DoesNotContain("Alice", Encoding.UTF8.GetString(voiceBytes), StringComparison.Ordinal);
            Assert.DoesNotContain("unknown-1", Encoding.UTF8.GetString(unknownBytes), StringComparison.Ordinal);
            await AssertActiveVaultKeyAsync(vault, KeyName);

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                Assert.Equal(ownerOnly, File.GetUnixFileMode(voiceprintPath));
                Assert.Equal(ownerOnly, File.GetUnixFileMode(unknownPath));
            }

            Voiceprint loaded = Assert.Single(await new EncryptedJsonVoiceprintStore(voiceprintPath, vault).LoadAsync());
            Assert.Equal("Alice", loaded.DisplayName);
            UnknownSpeaker loadedUnknown = Assert.Single(await new EncryptedJsonUnknownSpeakerStore(unknownPath, vault).LoadAsync());
            Assert.Equal("unknown-1", loadedUnknown.UnknownId);
            Assert.DoesNotContain(
                Directory.EnumerateFiles(directory),
                file => file.EndsWith(".tmp", StringComparison.Ordinal) || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task LegacyPlaintextFilesAreMigratedToEncryptedFormat()
    {
        string directory = NewDirectory();
        string voiceprintPath = Path.Combine(directory, "voiceprints.json");
        string unknownPath = Path.Combine(directory, "unknown-speakers.json");
        var vault = new FakeVault();
        try
        {
            await new JsonVoiceprintStore(voiceprintPath).AddOrUpdateAsync(Print("person-1", "Alice"));
            await new JsonUnknownSpeakerStore(unknownPath).AddOrUpdateAsync(Pending("unknown-1", "Pending Alice"));
            Assert.False(VaultCipher.HasMagic(File.ReadAllBytes(voiceprintPath)));

            Voiceprint loaded = Assert.Single(await new EncryptedJsonVoiceprintStore(voiceprintPath, vault).LoadAsync());
            UnknownSpeaker loadedUnknown = Assert.Single(await new EncryptedJsonUnknownSpeakerStore(unknownPath, vault).LoadAsync());

            Assert.Equal("Alice", loaded.DisplayName);
            Assert.Equal("unknown-1", loadedUnknown.UnknownId);
            Assert.True(VaultCipher.HasMagic(File.ReadAllBytes(voiceprintPath)));
            Assert.True(VaultCipher.HasMagic(File.ReadAllBytes(unknownPath)));
            Assert.DoesNotContain("Alice", Encoding.UTF8.GetString(File.ReadAllBytes(voiceprintPath)), StringComparison.Ordinal);
            await AssertActiveVaultKeyAsync(vault, KeyName);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task LegacyPlaintextFailsClosedWhenTheVaultIsUnavailable()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        try
        {
            await new JsonVoiceprintStore(path).AddOrUpdateAsync(Print("person-1", "Alice"));
            byte[] before = File.ReadAllBytes(path);

            await Assert.ThrowsAsync<VoiceprintVaultException>(() =>
                new EncryptedJsonVoiceprintStore(path, new UnavailableVault()).LoadAsync().AsTask());

            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.False(VaultCipher.HasMagic(File.ReadAllBytes(path)));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task TamperedEncryptedFileIsRejected()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        var vault = new FakeVault();
        try
        {
            var store = new EncryptedJsonVoiceprintStore(path, vault);
            await store.AddOrUpdateAsync(Print("person-1", "Alice"));
            byte[] bytes = File.ReadAllBytes(path);
            bytes[^1] ^= 0x5A;
            await File.WriteAllBytesAsync(path, bytes);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync().AsTask());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task WrongOrMissingVaultKeyFailsInsteadOfReturningPartialData()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        var vault = new FakeVault();
        try
        {
            await new EncryptedJsonVoiceprintStore(path, vault).AddOrUpdateAsync(Print("person-1", "Alice"));

            byte[] keyId = VaultCipher.ReadKeyId(File.ReadAllBytes(path));
            var wrongKeyVault = new FakeVault();
            await wrongKeyVault.SetAsync(
                VaultKeyRing.ActiveSecretName(KeyName),
                keyId);
            await wrongKeyVault.SetAsync(
                VaultKeyRing.KeySecretName(KeyName, keyId),
                Enumerable.Repeat((byte)0x42, VaultCipher.KeySize).ToArray());
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new EncryptedJsonVoiceprintStore(path, wrongKeyVault).LoadAsync().AsTask());

            var emptyVault = new FakeVault();
            await Assert.ThrowsAsync<VoiceprintVaultException>(() =>
                new EncryptedJsonVoiceprintStore(path, emptyVault).LoadAsync().AsTask());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task UnavailableVaultFailsClosedOnWriteAndCreatesNoPlaintextFile()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        try
        {
            var store = new EncryptedJsonVoiceprintStore(path, new UnavailableVault());
            await Assert.ThrowsAsync<VoiceprintVaultException>(() =>
                store.AddOrUpdateAsync(Print("person-1", "Alice")).AsTask());
            Assert.False(File.Exists(path));
            await Assert.ThrowsAsync<VoiceprintVaultException>(() =>
                new EncryptedJsonUnknownSpeakerStore(Path.Combine(directory, "unknown.json"), new UnavailableVault())
                    .AddOrUpdateAsync(Pending("unknown-1", "x")).AsTask());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task ConcurrentEncryptedWritersDoNotLoseUpdates()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        var vault = new FakeVault();
        try
        {
            var first = new EncryptedJsonVoiceprintStore(path, vault);
            var second = new EncryptedJsonVoiceprintStore(path, vault);
            await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(index => (index % 2 == 0 ? first : second)
                    .AddOrUpdateAsync(Print($"p{index}", $"Person {index}")).AsTask()));

            Voiceprint[] loaded = (await first.LoadAsync()).OrderBy(item => item.PersonId, StringComparer.Ordinal).ToArray();
            Assert.Equal(20, loaded.Length);
            Assert.Contains(loaded, item => item.PersonId == "p0");
            Assert.Contains(loaded, item => item.PersonId == "p19");
            Assert.True(VaultCipher.HasMagic(File.ReadAllBytes(path)));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task InvalidInputsAreRejectedBeforeTouchingTheVault()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        var vault = new CountingVault();
        try
        {
            var store = new EncryptedJsonVoiceprintStore(path, vault);
            Voiceprint valid = Print("person-1", "Alice");
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.AddOrUpdateAsync(valid with { PersonId = " " }).AsTask());
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.AddOrUpdateAsync(valid with { DisplayName = string.Empty }).AsTask());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                store.AddOrUpdateAsync(valid with { Dimension = 0 }).AsTask());
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                store.AddOrUpdateAsync(valid with { Embeddings = null! }).AsTask());

            Assert.Equal(0, vault.Calls);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task RemovingEntriesKeepsTheFileEncryptedAndRemovesOnlyTheTarget()
    {
        string directory = NewDirectory();
        string voicepath = Path.Combine(directory, "voiceprints.json");
        string unknownPath = Path.Combine(directory, "unknown.json");
        var vault = new FakeVault();
        try
        {
            var voices = new EncryptedJsonVoiceprintStore(voicepath, vault);
            await voices.AddOrUpdateAsync(Print("p1", "Alice"));
            await voices.AddOrUpdateAsync(Print("p2", "Bob"));
            Assert.True(await voices.RemoveAsync("p1"));
            Assert.False(await voices.RemoveAsync("missing"));
            Assert.True(VaultCipher.HasMagic(File.ReadAllBytes(voicepath)));
            Assert.Equal("p2", Assert.Single(await voices.LoadAsync()).PersonId);

            var unknowns = new EncryptedJsonUnknownSpeakerStore(unknownPath, vault);
            await unknowns.AddOrUpdateAsync(Pending("u1", "one"));
            await unknowns.AddOrUpdateAsync(Pending("u2", "two"));
            Assert.True(await unknowns.RemoveAsync("u1"));
            Assert.False(await unknowns.RemoveAsync("missing"));
            Assert.True(VaultCipher.HasMagic(File.ReadAllBytes(unknownPath)));
            Assert.Equal("u2", Assert.Single(await unknowns.LoadAsync()).UnknownId);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task RotateKeyRewritesBothStoresAndDeletesTheOldKey()
    {
        string directory = NewDirectory();
        string voiceprintPath = Path.Combine(directory, "voiceprints.json");
        string unknownPath = Path.Combine(directory, "unknown-speakers.json");
        var vault = new FakeVault();
        try
        {
            var voiceprints = new EncryptedJsonVoiceprintStore(voiceprintPath, vault);
            var unknowns = new EncryptedJsonUnknownSpeakerStore(unknownPath, vault);
            await voiceprints.AddOrUpdateAsync(Print("person-1", "Alice"));
            await unknowns.AddOrUpdateAsync(Pending("unknown-1", "Pending"));

            byte[] oldKeyId = (await vault.TryGetAsync(VaultKeyRing.ActiveSecretName(KeyName)))
                ?? throw new InvalidOperationException("No active key.");
            byte[]? oldKey = await vault.TryGetAsync(VaultKeyRing.KeySecretName(KeyName, oldKeyId));
            Assert.NotNull(oldKey);

            string newKeyHex = await VoiceprintVaultMaintenance.RotateKeyAsync(
                vault,
                voiceprintPath,
                unknownPath,
                CancellationToken.None);

            byte[] newKeyId = (await vault.TryGetAsync(VaultKeyRing.ActiveSecretName(KeyName)))
                ?? throw new InvalidOperationException("No new active key.");
            Assert.Equal(newKeyHex, Convert.ToHexString(newKeyId).ToLowerInvariant());
            Assert.NotEqual(Convert.ToHexString(oldKeyId), Convert.ToHexString(newKeyId));
            Assert.Null(await vault.TryGetAsync(VaultKeyRing.KeySecretName(KeyName, oldKeyId)));
            Assert.NotNull(await vault.TryGetAsync(VaultKeyRing.KeySecretName(KeyName, newKeyId)));
            Assert.Equal(newKeyId, VaultCipher.ReadKeyId(File.ReadAllBytes(voiceprintPath)));
            Assert.Equal(newKeyId, VaultCipher.ReadKeyId(File.ReadAllBytes(unknownPath)));
            Assert.Equal("Alice", Assert.Single(await voiceprints.LoadAsync()).DisplayName);
            Assert.Equal("unknown-1", Assert.Single(await unknowns.LoadAsync()).UnknownId);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task OversizedStoreFileIsRejectedBeforeReadingIt()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        var vault = new FakeVault();
        try
        {
            OwnerOnlyJsonFile.EnsureDirectory(directory);
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                stream.SetLength(EncryptedJsonFile<Voiceprint>.MaxDocumentBytes + 1);
            }

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new EncryptedJsonVoiceprintStore(path, vault).LoadAsync().AsTask());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task StoreWaitsForTheExclusiveVaultLock()
    {
        string directory = NewDirectory();
        string path = Path.Combine(directory, "voiceprints.json");
        var vault = new FakeVault();
        try
        {
            VoiceprintVaultLock held = await VoiceprintVaultLock.AcquireAsync(path, CancellationToken.None);
            Task<Voiceprint> pending = new EncryptedJsonVoiceprintStore(path, vault)
                .AddOrUpdateAsync(Print("person-1", "Alice"))
                .AsTask();
            await Task.Delay(150);
            Assert.False(pending.IsCompleted);

            held.Dispose();
            Assert.Equal("Alice", (await pending).DisplayName);
            Assert.Single(await new EncryptedJsonVoiceprintStore(path, vault).LoadAsync());
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task OsVaultSecretStoreRoundTripsWhenOptedIn()
    {
        if (Environment.GetEnvironmentVariable("TRANSCRIBE_OS_VAULT_TEST") != "1")
        {
            return;
        }

        string name = "test-" + Guid.NewGuid().ToString("N");
        byte[] secret = Enumerable.Range(1, VaultCipher.KeySize).Select(i => (byte)i).ToArray();
        try
        {
            Assert.Null(await OsVaultSecretStore.Instance.TryGetAsync(name));
            await OsVaultSecretStore.Instance.SetAsync(name, secret);
            byte[] stored = await OsVaultSecretStore.Instance.TryGetAsync(name) ?? throw new InvalidOperationException("secret missing");
            Assert.Equal(secret, stored);
            Assert.True(await OsVaultSecretStore.Instance.DeleteAsync(name));
            Assert.Null(await OsVaultSecretStore.Instance.TryGetAsync(name));

            string keyName = "test-store-" + Guid.NewGuid().ToString("N");
            string directory = NewDirectory();
            string path = Path.Combine(directory, "voiceprints.json");
            try
            {
                var encryptedStore = new EncryptedJsonVoiceprintStore(path, OsVaultSecretStore.Instance, keyName);
                await encryptedStore.AddOrUpdateAsync(Print("person-1", "Alice"));
                Assert.True(VaultCipher.HasMagic(File.ReadAllBytes(path)));
                Assert.Equal("Alice", Assert.Single(await encryptedStore.LoadAsync()).DisplayName);
                Assert.True(await encryptedStore.ClearAsync());
                Assert.False(File.Exists(path));
                await VaultKeyRing.DeleteActiveKeyAsync(OsVaultSecretStore.Instance, keyName);
            }
            finally
            {
                Delete(directory);
                try
                {
                    await VaultKeyRing.DeleteActiveKeyAsync(OsVaultSecretStore.Instance, keyName);
                }
                catch (VoiceprintVaultException)
                {
                    // Already deleted or vault unavailable.
                }
            }
        }
        finally
        {
            try
            {
                await OsVaultSecretStore.Instance.DeleteAsync(name);
            }
            catch (VoiceprintVaultException)
            {
                // Best-effort cleanup on systems without a vault.
            }
        }
    }

    private static async Task AssertActiveVaultKeyAsync(FakeVault vault, string keyName)
    {
        byte[]? keyId = await vault.TryGetAsync(VaultKeyRing.ActiveSecretName(keyName), CancellationToken.None);
        Assert.NotNull(keyId);
        Assert.Equal(VaultCipher.KeyIdSize, keyId.Length);
        byte[]? key = await vault.TryGetAsync(VaultKeyRing.KeySecretName(keyName, keyId), CancellationToken.None);
        Assert.NotNull(key);
        Assert.Equal(VaultCipher.KeySize, key.Length);
    }

    private static Voiceprint Print(string personId, string name) => new(
        personId,
        name,
        "model-v1",
        Dimension: 2,
        Embeddings: [[1f, 0f]],
        CreatedAt: DateTimeOffset.UnixEpoch,
        SourceSampleCount: 1);

    private static UnknownSpeaker Pending(string unknownId, string displayName) => new(
        unknownId,
        "model-v1",
        Dimension: 2,
        Embeddings: [[1f, 0f]],
        Sources: [],
        FirstSeen: DateTimeOffset.UnixEpoch,
        LastSeen: DateTimeOffset.UnixEpoch,
        UnknownSpeakerStatus.Pending,
        PersonId: null,
        DisplayName: displayName,
        SourceSampleCount: 1);

    private static string NewDirectory()
        => Path.Combine(Path.GetTempPath(), "tcsharp-encrypted-store-" + Guid.NewGuid().ToString("N"));

    private static void Delete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A failed cleanup must not mask the test result.
        }
    }

    private sealed class FakeVault : IVaultSecretStore
    {
        private readonly Dictionary<string, byte[]> secrets = new(StringComparer.Ordinal);
        private readonly object gate = new();

        public ValueTask<byte[]?> TryGetAsync(string name, CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                return new ValueTask<byte[]?>(secrets.TryGetValue(name, out byte[]? value) ? (byte[])value.Clone() : null);
            }
        }

        public ValueTask SetAsync(string name, byte[] secret, CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                secrets[name] = (byte[])secret.Clone();
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                return new ValueTask<bool>(secrets.Remove(name));
            }
        }
    }

    private sealed class CountingVault : IVaultSecretStore
    {
        public int Calls { get; private set; }

        public ValueTask<byte[]?> TryGetAsync(string name, CancellationToken cancellationToken = default)
        {
            Calls++;
            return new ValueTask<byte[]?>(Array.Empty<byte>());
        }

        public ValueTask SetAsync(string name, byte[] secret, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
        {
            Calls++;
            return new ValueTask<bool>(false);
        }
    }

    private sealed class UnavailableVault : IVaultSecretStore
    {
        public ValueTask<byte[]?> TryGetAsync(string name, CancellationToken cancellationToken = default)
            => throw new VoiceprintVaultException("OS vault unavailable in this test.");

        public ValueTask SetAsync(string name, byte[] secret, CancellationToken cancellationToken = default)
            => throw new VoiceprintVaultException("OS vault unavailable in this test.");

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
            => throw new VoiceprintVaultException("OS vault unavailable in this test.");
    }
}
