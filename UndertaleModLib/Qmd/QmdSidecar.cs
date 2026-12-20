using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UndertaleModLib.Qmd;

/// <summary>Loads and saves compressed <c>&lt;data.win&gt;.qmd</c> sidecar files.</summary>
public static class QmdSidecar
{
    public const string Extension = ".qmd";
    public const int CurrentFormatVersion = 1;
    public const string DisplayName = "QMD Sidecar";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string GetSidecarPath(string dataFilePath)
    {
        if (string.IsNullOrWhiteSpace(dataFilePath))
            return null;
        return dataFilePath + Extension;
    }

    /// <summary>
    /// Loads the sidecar for <paramref name="dataFilePath"/> into <paramref name="data"/>.
    /// Returns true when a sidecar was loaded; false when it is absent or invalid.
    /// <paramref name="error"/> is null when the file is simply absent.
    /// </summary>
    public static bool TryLoad(UndertaleData data, string dataFilePath, out string error)
    {
        error = null;
        if (data is null)
            throw new ArgumentNullException(nameof(data));

        string sidecarPath = GetSidecarPath(dataFilePath);
        if (sidecarPath is null || !File.Exists(sidecarPath))
            return false;

        try
        {
            byte[] raw = File.ReadAllBytes(sidecarPath);
            byte[] json = IsGZip(raw) ? Decompress(raw) : raw;
            if (json.Length == 0)
                throw new InvalidDataException("QMD sidecar is empty.");

            QmdFileModel file = JsonSerializer.Deserialize<QmdFileModel>(json, JsonOptions);
            if (file is null)
                throw new InvalidDataException("QMD sidecar has no root object.");
            if (file.FormatVersion < 1 || file.FormatVersion > CurrentFormatVersion)
                throw new InvalidDataException($"Unsupported QMD format version {file.FormatVersion}.");
            if (file.Codes is null)
                file.Codes = new();
            if (file.Qm is null)
                file.Qm = new QmdQmInfo();

            data.ToolInfo.Qmd.LoadFrom(file);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Saves the QMD sidecar next to <paramref name="dataFilePath"/>, replacing any existing file.</summary>
    public static void Save(UndertaleData data, string dataFilePath, bool? enableQmSugar = null)
    {
        if (data is null)
            throw new ArgumentNullException(nameof(data));
        string sidecarPath = GetSidecarPath(dataFilePath);
        if (sidecarPath is null)
            throw new ArgumentException("A data file path is required to save a QMD sidecar.", nameof(dataFilePath));

        data.ToolInfo.Qmd.RefreshQmInfo(data, enableQmSugar);
        QmdFileModel file = data.ToolInfo.Qmd.Snapshot();
        byte[] json = SerializeFile(file);

        string directory = Path.GetDirectoryName(sidecarPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = sidecarPath + ".tmp";
        try
        {
            using (FileStream fileStream = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (GZipStream gzip = new(fileStream, CompressionLevel.Optimal, leaveOpen: false))
            {
                gzip.Write(json, 0, json.Length);
                gzip.Flush();
                fileStream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, sidecarPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    internal static byte[] SerializeFile(QmdFileModel file)
        => JsonSerializer.SerializeToUtf8Bytes(file, JsonOptions);

    internal static QmdFileModel DeserializeFile(byte[] raw)
    {
        byte[] json = IsGZip(raw) ? Decompress(raw) : raw;
        return JsonSerializer.Deserialize<QmdFileModel>(json, JsonOptions);
    }

    private static bool IsGZip(byte[] bytes)
        => bytes is not null && bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;

    private static byte[] Decompress(byte[] compressed)
    {
        using MemoryStream input = new(compressed, writable: false);
        using GZipStream gzip = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
