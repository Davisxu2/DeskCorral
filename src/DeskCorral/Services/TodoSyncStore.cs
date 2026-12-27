using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskCorral.Models;

namespace DeskCorral.Services;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(TodoSyncDocument))]
[JsonSerializable(typeof(List<TodoSyncStateVersion>))]
internal sealed partial class TodoSyncJsonContext : JsonSerializerContext;

/// <param name="DocumentJson">文件里的原始记录，用来判断是否需要重新写入。</param>
public sealed record TodoSyncFile(string FileName, TodoSyncDocument Document, string DocumentJson);

/// <summary>某一时刻网盘文件夹里的内容。</summary>
/// <param name="UnreadableFiles">只同步了一半、被占用或已损坏的文件名；这些文件整份不用。</param>
/// <param name="HasNewerFormat">有文件来自更新版本的 DeskCorral，本版本不能参与同步。</param>
public sealed record TodoSyncFolderContent(
    IReadOnlyList<TodoSyncFile> Files,
    IReadOnlyList<string> UnreadableFiles,
    bool HasNewerFormat);

/// <summary>
/// 同步文件的读写：网盘文件夹里每台电脑各一个文件，只写自己的，读取全部；本机另存一份同步记录。
/// </summary>
public sealed class TodoSyncStore(string configDirectory)
{
    public const string StateFileName = "todo-sync-state.json";
    private const int FormatVersion = 1;

    private readonly string _statePath = Path.Combine(configDirectory, StateFileName);

    public static string FileNameFor(string deviceId) => $"todos-{deviceId}.json";

    public static string Serialize(TodoSyncDocument document) =>
        JsonSerializer.Serialize(document, TodoSyncJsonContext.Default.TodoSyncDocument);

    /// <summary>读取与指定版本配对的本机同步记录；没有、损坏或配不上时返回 null，暂时读不到则抛出异常。</summary>
    public TodoSyncDocument? LoadState(string? revision)
    {
        if (revision == null || !File.Exists(_statePath)) return null;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(_statePath), TodoSyncJsonContext.Default.ListTodoSyncStateVersion)?
                .Find(version => version.Revision == revision)?.Document;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SaveState(List<TodoSyncStateVersion> versions) =>
        new ConfigFileStore(_statePath).WriteAtomicUtf8(
            JsonSerializer.SerializeToUtf8Bytes(versions, TodoSyncJsonContext.Default.ListTodoSyncStateVersion));

    /// <summary>读取文件夹里所有电脑的文件，包括网盘生成的冲突副本。文件夹不存在时抛出异常，不当成清空。</summary>
    public static TodoSyncFolderContent ReadFolder(string folderPath)
    {
        var files = new List<TodoSyncFile>();
        var unreadableFiles = new List<string>();
        bool hasNewerFormat = false;

        foreach (string path in Directory.EnumerateFiles(folderPath, "*todos-*.json"))
        {
            string fileName = Path.GetFileName(path);
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(path));
                if (json.RootElement.GetProperty("formatVersion").GetInt32() > FormatVersion)
                {
                    hasNewerFormat = true;
                    continue;
                }

                string documentJson = json.RootElement.GetProperty("document").GetRawText();
                if (json.RootElement.GetProperty("checksum").GetString() != ChecksumOf(documentJson))
                {
                    unreadableFiles.Add(fileName);
                    continue;
                }
                var document = JsonSerializer.Deserialize(documentJson, TodoSyncJsonContext.Default.TodoSyncDocument)
                    ?? throw new JsonException("同步记录为空");
                files.Add(new TodoSyncFile(fileName, document, documentJson));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                           or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                unreadableFiles.Add(fileName);
            }
        }
        return new TodoSyncFolderContent(files, unreadableFiles, hasNewerFormat);
    }

    /// <summary>写入本机自己的文件：先写临时文件再替换，其他电脑不会读到写了一半的内容。</summary>
    public static void WriteOwnFile(string folderPath, TodoSyncDocument document)
    {
        string documentJson = Serialize(document);
        using var content = new MemoryStream();
        using (var writer = new Utf8JsonWriter(content))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteString("checksum", ChecksumOf(documentJson));
            writer.WritePropertyName("document");
            writer.WriteRawValue(documentJson);
            writer.WriteEndObject();
        }

        string path = Path.Combine(folderPath, FileNameFor(document.DeviceId));
        string temporaryPath = path + ".tmp";
        File.WriteAllBytes(temporaryPath, content.ToArray());
        File.Move(temporaryPath, path, overwrite: true);
    }

    private static string ChecksumOf(string documentJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(documentJson)));
}
