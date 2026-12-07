using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Emcgo.Generation;

namespace Emcgo.Persistence;

public sealed class SettingsStore
{
    private static readonly object WriteLock = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Emcgo.ApiSettings.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string directory;
    private readonly string path;

    public SettingsStore(string? directory = null)
    {
        this.directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Emcgo");
        path = Path.Combine(this.directory, "settings.json");
    }

    public ApiSettings Load()
    {
        lock (WriteLock)
        {
            if (!File.Exists(path))
                return new ApiSettings();
            if (new FileInfo(path).Length > 256 * 1024)
                throw new InvalidDataException("The saved settings file is too large.");
            StoredSettings stored;
            try
            {
                stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(path), JsonOptions)
                    ?? throw new InvalidDataException("The saved settings file is empty.");
            }
            catch (JsonException)
            {
                throw new InvalidDataException("The saved settings file is invalid JSON.");
            }
            if (stored.Version != 1 || stored.Settings is null)
                throw new InvalidDataException("The saved settings format is not supported.");

            if (!string.IsNullOrEmpty(stored.ApiKeyCiphertext))
            {
                byte[]? plaintext = null;
                try
                {
                    plaintext = ProtectedData.Unprotect(Convert.FromBase64String(stored.ApiKeyCiphertext), Entropy, DataProtectionScope.CurrentUser);
                    stored.Settings.ApiKey = Encoding.UTF8.GetString(plaintext);
                }
                catch (Exception exception) when (exception is CryptographicException or FormatException)
                {
                    throw new InvalidDataException("The saved API key cannot be decrypted for this Windows user. Re-enter the API key.");
                }
                finally
                {
                    if (plaintext is not null)
                        CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            if (PromptService.IsPreviousDefaultTemplate(stored.Settings.PromptTemplate))
                stored.Settings.PromptTemplate = ApiSettings.DefaultPromptTemplate;
            return stored.Settings;
        }
    }

    public void Save(ApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.Clone();
        var plaintext = Encoding.UTF8.GetBytes(snapshot.ApiKey ?? "");
        string? encrypted = null;
        try
        {
            if (plaintext.Length > 0)
                encrypted = Convert.ToBase64String(ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var json = JsonSerializer.Serialize(new StoredSettings { Settings = snapshot, ApiKeyCiphertext = encrypted }, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > 256 * 1024)
            throw new InvalidDataException("The settings are too large to save.");
        lock (WriteLock)
        {
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    var bytes = Encoding.UTF8.GetBytes(json);
                    output.Write(bytes);
                    output.Flush(flushToDisk: true);
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, destinationBackupFileName: null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }

    private sealed class StoredSettings
    {
        public int Version { get; set; } = 1;
        public ApiSettings? Settings { get; set; }
        public string? ApiKeyCiphertext { get; set; }
    }
}
