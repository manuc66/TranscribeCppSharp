namespace TranscribeCppSharp.Voiceprint;

using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Default <see cref="IVaultSecretStore"/>: stores the voiceprint key in the
/// platform's OS-protected credential store.
/// </summary>
/// <remarks>
/// Windows uses user-scoped DPAPI in the per-user application data directory;
/// macOS uses the login Keychain through <c>/usr/bin/security</c>; Linux uses
/// libsecret/Secret Service (GNOME Keyring, KWallet's Secret Service, ...).
/// </remarks>
public sealed class OsVaultSecretStore : IVaultSecretStore
{
    private const string ServiceName = "org.transcribecppsharp.Voiceprint";
    private const string LinuxSchemaName = "org.transcribecppsharp.Voiceprint";
    private const string LinuxAttributeName = "key";

    /// <summary>The process-wide OS vault store.</summary>
    public static OsVaultSecretStore Instance { get; } = new();

    private OsVaultSecretStore()
    {
    }

    /// <inheritdoc />
    public ValueTask<byte[]?> TryGetAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<byte[]?>(Task.Run(() => GetSecret(name), cancellationToken));
    }

    /// <inheritdoc />
    public ValueTask SetAsync(string name, byte[] secret, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(secret);
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask(Task.Run(() => StoreSecret(name, secret), cancellationToken));
    }

    /// <inheritdoc />
    public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<bool>(Task.Run(() => DeleteSecret(name), cancellationToken));
    }

    private static byte[]? GetSecret(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsDpapi.GetSecret(name);
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacKeychain.GetSecret(name);
        }

        if (OperatingSystem.IsLinux())
        {
            return LinuxSecretService.GetSecret(name);
        }

        throw new VoiceprintVaultException(
            $"No OS credential vault is supported on {RuntimeInformation.OSDescription}.");
    }

    private static void StoreSecret(string name, byte[] secret)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsDpapi.StoreSecret(name, secret);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.StoreSecret(name, secret);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            LinuxSecretService.StoreSecret(name, secret);
            return;
        }

        throw new VoiceprintVaultException(
            $"No OS credential vault is supported on {RuntimeInformation.OSDescription}.");
    }

    private static bool DeleteSecret(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsDpapi.DeleteSecret(name);
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacKeychain.DeleteSecret(name);
        }

        if (OperatingSystem.IsLinux())
        {
            return LinuxSecretService.DeleteSecret(name);
        }

        throw new VoiceprintVaultException(
            $"No OS credential vault is supported on {RuntimeInformation.OSDescription}.");
    }

    private static string SecretText(byte[] secret) => Convert.ToBase64String(secret);

    private static byte[] ParseSecretText(string text)
    {
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException ex)
        {
            throw new VoiceprintVaultException("The secret stored in the OS vault is not valid base64.", ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsDpapi
    {
        private const int CryptProtectUiForbidden = 0x1;
        private const string ProtectDescription = "TranscribeCppSharp voiceprint key";

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        public static byte[]? GetSecret(string name)
        {
            string path = FilePath(name);
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] protectedBytes = File.ReadAllBytes(path);
            try
            {
                return Unprotect(protectedBytes, Entropy(name));
            }
            catch (Exception ex) when (ex is Win32Exception or CryptographicException)
            {
                throw new VoiceprintVaultException("The voiceprint key stored in Windows DPAPI could not be decrypted.", ex);
            }
        }

        public static void StoreSecret(string name, byte[] secret)
        {
            string path = FilePath(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] protectedBytes = Protect(secret, Entropy(name));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, protectedBytes);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        public static bool DeleteSecret(string name)
        {
            string path = FilePath(name);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }

        private static byte[] Protect(byte[] value, byte[] entropy)
            => Transform(value, entropy, protect: true);

        private static byte[] Unprotect(byte[] value, byte[] entropy)
            => Transform(value, entropy, protect: false);

        private static byte[] Transform(byte[] value, byte[] entropy, bool protect)
        {
            IntPtr valuePtr = Marshal.AllocHGlobal(value.Length);
            IntPtr entropyPtr = Marshal.AllocHGlobal(entropy.Length);
            IntPtr outputPtr = IntPtr.Zero;
            IntPtr descriptionPtr = IntPtr.Zero;
            try
            {
                Marshal.Copy(value, 0, valuePtr, value.Length);
                Marshal.Copy(entropy, 0, entropyPtr, entropy.Length);
                var inputBlob = new DataBlob { Size = value.Length, Data = valuePtr };
                var entropyBlob = new DataBlob { Size = entropy.Length, Data = entropyPtr };
                var outputBlob = default(DataBlob);
                bool ok = protect
                    ? CryptProtectData(
                        ref inputBlob,
                        ProtectDescription,
                        ref entropyBlob,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        CryptProtectUiForbidden,
                        out outputBlob)
                    : CryptUnprotectData(
                        ref inputBlob,
                        out descriptionPtr,
                        ref entropyBlob,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        CryptProtectUiForbidden,
                        out outputBlob);
                if (!ok)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                outputPtr = outputBlob.Data;
                byte[] result = new byte[outputBlob.Size];
                Marshal.Copy(outputBlob.Data, result, 0, result.Length);
                return result;
            }
            finally
            {
                if (outputPtr != IntPtr.Zero)
                {
                    LocalFree(outputPtr);
                }

                if (descriptionPtr != IntPtr.Zero)
                {
                    LocalFree(descriptionPtr);
                }

                Marshal.Copy(new byte[value.Length], 0, valuePtr, value.Length);
                Marshal.FreeHGlobal(valuePtr);
                Marshal.FreeHGlobal(entropyPtr);
            }
        }

        private static byte[] Entropy(string name)
            => Encoding.UTF8.GetBytes(ServiceName + "|" + name);

        private static string FilePath(string name)
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ServiceName + "\n" + name))).ToLowerInvariant();
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TranscribeCppSharp",
                "voiceprint-vault");
            return Path.Combine(root, hash + ".dpapi");
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob dataIn,
            string? dataDescription,
            ref DataBlob optionalEntropy,
            IntPtr reserved,
            IntPtr promptStruct,
            int flags,
            out DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob dataIn,
            out IntPtr dataDescription,
            ref DataBlob optionalEntropy,
            IntPtr reserved,
            IntPtr promptStruct,
            int flags,
            out DataBlob dataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr memory);
    }

    [SupportedOSPlatform("macos")]
    private static class MacKeychain
    {
        private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
        private const uint Utf8Encoding = 0x08000100;
        private const int ErrSecSuccess = 0;
        private const int ErrSecItemNotFound = -25300;
        private const int ErrSecDuplicateItem = -25299;

        private static readonly IntPtr CoreFoundation = NativeLibrary.Load(CoreFoundationFramework);
        private static readonly IntPtr Security = NativeLibrary.Load(SecurityFramework);
        private static readonly IntPtr SecClass = Constant(Security, "kSecClass");
        private static readonly IntPtr SecClassGenericPassword = Constant(Security, "kSecClassGenericPassword");
        private static readonly IntPtr SecAttrService = Constant(Security, "kSecAttrService");
        private static readonly IntPtr SecAttrAccount = Constant(Security, "kSecAttrAccount");
        private static readonly IntPtr SecValueData = Constant(Security, "kSecValueData");
        private static readonly IntPtr SecReturnData = Constant(Security, "kSecReturnData");
        private static readonly IntPtr SecMatchLimit = Constant(Security, "kSecMatchLimit");
        private static readonly IntPtr SecMatchLimitOne = Constant(Security, "kSecMatchLimitOne");
        private static readonly IntPtr SecAttrSynchronizable = Constant(Security, "kSecAttrSynchronizable");
        private static readonly IntPtr SecAttrAccessible = Constant(Security, "kSecAttrAccessible");
        private static readonly IntPtr SecAttrAccessibleWhenUnlockedThisDeviceOnly =
            Constant(Security, "kSecAttrAccessibleWhenUnlockedThisDeviceOnly");

        private static readonly IntPtr CfBooleanTrue = Constant(CoreFoundation, "kCFBooleanTrue");
        private static readonly IntPtr CfBooleanFalse = Constant(CoreFoundation, "kCFBooleanFalse");
        private static readonly IntPtr DictionaryKeyCallbacks = NativeLibrary.GetExport(CoreFoundation, "kCFTypeDictionaryKeyCallBacks");
        private static readonly IntPtr DictionaryValueCallbacks = NativeLibrary.GetExport(CoreFoundation, "kCFTypeDictionaryValueCallBacks");

        public static byte[]? GetSecret(string name)
        {
            IntPtr query = CreateBaseQuery(name);
            IntPtr result = IntPtr.Zero;
            try
            {
                CFDictionaryAddValue(query, SecReturnData, CfBooleanTrue);
                CFDictionaryAddValue(query, SecMatchLimit, SecMatchLimitOne);
                int status = SecItemCopyMatching(query, out result);
                if (status == ErrSecItemNotFound)
                {
                    return null;
                }

                if (status != ErrSecSuccess)
                {
                    throw new VoiceprintVaultException($"macOS Keychain lookup failed with status {status}.");
                }

                if (result == IntPtr.Zero)
                {
                    return null;
                }

                nint length = CFDataGetLength(result);
                if (length <= 0 || length > int.MaxValue)
                {
                    throw new VoiceprintVaultException($"macOS Keychain returned an invalid key length ({length}).");
                }

                byte[] secret = new byte[(int)length];
                IntPtr bytes = CFDataGetBytePtr(result);
                Marshal.Copy(bytes, secret, 0, secret.Length);
                return secret;
            }
            finally
            {
                if (result != IntPtr.Zero)
                {
                    CFRelease(result);
                }

                CFRelease(query);
            }
        }

        public static void StoreSecret(string name, byte[] secret)
        {
            IntPtr query = CreateBaseQuery(name);
            IntPtr attributes = CreateBaseQuery(name);
            IntPtr updates = CreateDictionary();
            IntPtr data = CFDataCreate(IntPtr.Zero, secret, secret.Length);
            try
            {
                CFDictionaryAddValue(attributes, SecValueData, data);
                CFDictionaryAddValue(attributes, SecAttrAccessible, SecAttrAccessibleWhenUnlockedThisDeviceOnly);
                CFDictionaryAddValue(updates, SecValueData, data);
                int status = SecItemAdd(attributes, IntPtr.Zero);
                if (status == ErrSecDuplicateItem)
                {
                    status = SecItemUpdate(query, updates);
                }

                if (status != ErrSecSuccess)
                {
                    throw new VoiceprintVaultException($"macOS Keychain could not save the voiceprint key (status {status}).");
                }
            }
            finally
            {
                CFRelease(data);
                CFRelease(updates);
                CFRelease(attributes);
                CFRelease(query);
            }
        }

        public static bool DeleteSecret(string name)
        {
            IntPtr query = CreateBaseQuery(name);
            try
            {
                int status = SecItemDelete(query);
                if (status == ErrSecItemNotFound)
                {
                    return false;
                }

                if (status != ErrSecSuccess)
                {
                    throw new VoiceprintVaultException($"macOS Keychain could not delete the voiceprint key (status {status}).");
                }

                return true;
            }
            finally
            {
                CFRelease(query);
            }
        }

        private static IntPtr CreateBaseQuery(string name)
        {
            IntPtr dictionary = CreateDictionary();
            IntPtr servicePtr = Marshal.StringToCoTaskMemUTF8(ServiceName);
            IntPtr accountPtr = Marshal.StringToCoTaskMemUTF8(name);
            IntPtr service = IntPtr.Zero;
            IntPtr account = IntPtr.Zero;
            try
            {
                service = CFStringCreateWithCString(IntPtr.Zero, servicePtr, Utf8Encoding);
                account = CFStringCreateWithCString(IntPtr.Zero, accountPtr, Utf8Encoding);
                CFDictionaryAddValue(dictionary, SecClass, SecClassGenericPassword);
                CFDictionaryAddValue(dictionary, SecAttrService, service);
                CFDictionaryAddValue(dictionary, SecAttrAccount, account);
                CFDictionaryAddValue(dictionary, SecAttrSynchronizable, CfBooleanFalse);
                return dictionary;
            }
            catch
            {
                CFRelease(dictionary);
                throw;
            }
            finally
            {
                if (service != IntPtr.Zero)
                {
                    CFRelease(service);
                }

                if (account != IntPtr.Zero)
                {
                    CFRelease(account);
                }

                Marshal.FreeCoTaskMem(servicePtr);
                Marshal.FreeCoTaskMem(accountPtr);
            }
        }

        private static IntPtr CreateDictionary()
            => CFDictionaryCreateMutable(
                IntPtr.Zero,
                0,
                DictionaryKeyCallbacks,
                DictionaryValueCallbacks);

        private static IntPtr Constant(IntPtr framework, string name)
            => Marshal.ReadIntPtr(NativeLibrary.GetExport(framework, name));

        [DllImport(CoreFoundationFramework, EntryPoint = "CFStringCreateWithCString", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CFStringCreateWithCString(
            IntPtr allocator,
            IntPtr value,
            uint encoding);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataCreate", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionaryCreateMutable", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CFDictionaryCreateMutable(
            IntPtr allocator,
            nint capacity,
            IntPtr keyCallBacks,
            IntPtr valueCallBacks);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionaryAddValue", CallingConvention = CallingConvention.Cdecl)]
        private static extern void CFDictionaryAddValue(IntPtr dictionary, IntPtr key, IntPtr value);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionarySetValue", CallingConvention = CallingConvention.Cdecl)]
        private static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataGetLength", CallingConvention = CallingConvention.Cdecl)]
        private static extern nint CFDataGetLength(IntPtr data);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataGetBytePtr", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CFDataGetBytePtr(IntPtr data);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFRelease", CallingConvention = CallingConvention.Cdecl)]
        private static extern void CFRelease(IntPtr value);

        [DllImport(SecurityFramework, EntryPoint = "SecItemAdd", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SecItemAdd(IntPtr attributes, IntPtr result);

        [DllImport(SecurityFramework, EntryPoint = "SecItemCopyMatching", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

        [DllImport(SecurityFramework, EntryPoint = "SecItemUpdate", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

        [DllImport(SecurityFramework, EntryPoint = "SecItemDelete", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SecItemDelete(IntPtr query);
    }

    private static class LinuxSecretService
    {
        private const string LibSecret = "libsecret-1.so.0";
        private const string LibGlib = "libglib-2.0.so.0";
        private const int SecretSchemaAttributeString = 0;
        private const int SecretSchemaFlagsNone = 0;

        private static readonly Lazy<IntPtr> Schema = new(CreateSchema);

        public static byte[]? GetSecret(string name)
        {
            IntPtr table = IntPtr.Zero;
            IntPtr keyPtr = IntPtr.Zero;
            IntPtr valuePtr = IntPtr.Zero;
            IntPtr error = IntPtr.Zero;
            try
            {
                table = CreateAttributes(name, out keyPtr, out valuePtr);
                IntPtr result = SecretPasswordLookupvSync(Schema.Value, table, IntPtr.Zero, out error);
                if (result == IntPtr.Zero)
                {
                    if (error == IntPtr.Zero)
                    {
                        return null;
                    }

                    string message = ErrorMessage(ref error);
                    throw new VoiceprintVaultException($"Linux Secret Service lookup failed: {message}");
                }

                try
                {
                    string text = Marshal.PtrToStringUTF8(result) ?? string.Empty;
                    return text.Length == 0 ? null : ParseSecretText(text);
                }
                finally
                {
                    GFree(result);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException)
            {
                throw new VoiceprintVaultException(
                    "Linux Secret Service is unavailable (install libsecret and a Secret Service keyring such as GNOME Keyring or KWallet).",
                    ex);
            }
            finally
            {
                if (error != IntPtr.Zero)
                {
                    GErrorFree(error);
                }

                DestroyAttributes(table, keyPtr, valuePtr);
            }
        }

        public static void StoreSecret(string name, byte[] secret)
        {
            IntPtr table = IntPtr.Zero;
            IntPtr keyPtr = IntPtr.Zero;
            IntPtr valuePtr = IntPtr.Zero;
            IntPtr labelPtr = IntPtr.Zero;
            IntPtr passwordPtr = IntPtr.Zero;
            IntPtr error = IntPtr.Zero;
            try
            {
                table = CreateAttributes(name, out keyPtr, out valuePtr);
                labelPtr = Marshal.StringToCoTaskMemUTF8("TranscribeCppSharp voiceprint key");
                string passwordText = SecretText(secret);
                passwordPtr = Marshal.StringToCoTaskMemUTF8(passwordText);
                int stored = SecretPasswordStorevSync(
                    Schema.Value,
                    table,
                    IntPtr.Zero,
                    labelPtr,
                    passwordPtr,
                    IntPtr.Zero,
                    out error);
                if (stored == 0)
                {
                    string message = error == IntPtr.Zero ? "unknown error" : ErrorMessage(ref error);
                    throw new VoiceprintVaultException($"Linux Secret Service could not save the voiceprint key: {message}");
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException)
            {
                throw new VoiceprintVaultException(
                    "Linux Secret Service is unavailable (install libsecret and a Secret Service keyring such as GNOME Keyring or KWallet).",
                    ex);
            }
            finally
            {
                if (error != IntPtr.Zero)
                {
                    GErrorFree(error);
                }

                if (labelPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(labelPtr);
                }

                if (passwordPtr != IntPtr.Zero)
                {
                    for (int index = 0; index < SecretText(secret).Length; index++)
                    {
                        Marshal.WriteByte(passwordPtr, index, 0);
                    }

                    Marshal.FreeCoTaskMem(passwordPtr);
                }

                DestroyAttributes(table, keyPtr, valuePtr);
            }
        }

        public static bool DeleteSecret(string name)
        {
            IntPtr table = IntPtr.Zero;
            IntPtr keyPtr = IntPtr.Zero;
            IntPtr valuePtr = IntPtr.Zero;
            IntPtr error = IntPtr.Zero;
            try
            {
                table = CreateAttributes(name, out keyPtr, out valuePtr);
                int cleared = SecretPasswordClearvSync(Schema.Value, table, IntPtr.Zero, out error);
                if (cleared == 0)
                {
                    string message = error == IntPtr.Zero ? "unknown error" : ErrorMessage(ref error);
                    throw new VoiceprintVaultException($"Linux Secret Service could not delete the voiceprint key: {message}");
                }

                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException)
            {
                throw new VoiceprintVaultException(
                    "Linux Secret Service is unavailable (install libsecret and a Secret Service keyring such as GNOME Keyring or KWallet).",
                    ex);
            }
            finally
            {
                if (error != IntPtr.Zero)
                {
                    GErrorFree(error);
                }

                DestroyAttributes(table, keyPtr, valuePtr);
            }
        }

        private static IntPtr CreateSchema()
        {
            // Static process-lifetime SecretSchema layout:
            // const gchar* name; SecretSchemaFlags flags; attributes[32] { name*, type }.
            const int SchemaSize = 16 + (32 * 16);
            IntPtr schema = Marshal.AllocHGlobal(SchemaSize);
            Marshal.Copy(new byte[SchemaSize], 0, schema, SchemaSize);
            IntPtr schemaName = Marshal.StringToCoTaskMemUTF8(LinuxSchemaName);
            IntPtr attributeName = Marshal.StringToCoTaskMemUTF8(LinuxAttributeName);
            Marshal.WriteIntPtr(schema, 0, schemaName);
            Marshal.WriteInt32(schema, 8, SecretSchemaFlagsNone);
            Marshal.WriteIntPtr(schema, 16, attributeName);
            Marshal.WriteInt32(schema, 24, SecretSchemaAttributeString);
            return schema;
        }

        private static IntPtr CreateAttributes(string name, out IntPtr keyPtr, out IntPtr valuePtr)
        {
            try
            {
                IntPtr glib = NativeLibrary.Load(LibGlib);
                IntPtr hash = NativeLibrary.GetExport(glib, "g_str_hash");
                IntPtr equal = NativeLibrary.GetExport(glib, "g_str_equal");
                IntPtr table = GHashTableNew(hash, equal);
                keyPtr = Marshal.StringToCoTaskMemUTF8(LinuxAttributeName);
                valuePtr = Marshal.StringToCoTaskMemUTF8(name);
                GHashTableInsert(table, keyPtr, valuePtr);
                return table;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new VoiceprintVaultException(
                    "Linux Secret Service is unavailable (install libsecret-1 and glib).",
                    ex);
            }
        }

        private static void DestroyAttributes(IntPtr table, IntPtr keyPtr, IntPtr valuePtr)
        {
            if (table != IntPtr.Zero)
            {
                GHashTableDestroy(table);
            }

            if (keyPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(keyPtr);
            }

            if (valuePtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(valuePtr);
            }
        }

        private static string ErrorMessage(ref IntPtr error)
        {
            IntPtr pointer = error;
            error = IntPtr.Zero;
            try
            {
                // GError: GQuark domain (4 bytes), gint code (4 bytes), gchar* message.
                IntPtr message = Marshal.ReadIntPtr(pointer, 8);
                return Marshal.PtrToStringUTF8(message) ?? "unknown error";
            }
            finally
            {
                GErrorFree(pointer);
            }
        }

        [DllImport(LibSecret, EntryPoint = "secret_password_lookupv_sync", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SecretPasswordLookupvSync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

        [DllImport(LibSecret, EntryPoint = "secret_password_storev_sync", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern int SecretPasswordStorevSync(
            IntPtr schema,
            IntPtr attributes,
            IntPtr collection,
            IntPtr label,
            IntPtr password,
            IntPtr cancellable,
            out IntPtr error);

        [DllImport(LibSecret, EntryPoint = "secret_password_clearv_sync", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern int SecretPasswordClearvSync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

        [DllImport(LibGlib, EntryPoint = "g_hash_table_new", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr GHashTableNew(IntPtr hashFunc, IntPtr equalFunc);

        [DllImport(LibGlib, EntryPoint = "g_hash_table_insert", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern void GHashTableInsert(IntPtr table, IntPtr key, IntPtr value);

        [DllImport(LibGlib, EntryPoint = "g_hash_table_destroy", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern void GHashTableDestroy(IntPtr table);

        [DllImport(LibGlib, EntryPoint = "g_free", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern void GFree(IntPtr memory);

        [DllImport(LibGlib, EntryPoint = "g_error_free", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        private static extern void GErrorFree(IntPtr error);
    }
}
