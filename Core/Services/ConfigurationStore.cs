using System.Text.Json;
using System.Text.Json.Serialization;
using PlcRegisterTool.Core.Models;

namespace PlcRegisterTool.Core.Services;

public interface IConfigurationStore
{
    Task<AppConfiguration> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppConfiguration configuration, CancellationToken cancellationToken = default);
}

public sealed class JsonConfigurationStore(string path) : IConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<AppConfiguration> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(path))
                return AppConfiguration.Empty;
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<AppConfiguration>(stream, JsonOptions, cancellationToken)
                ?? AppConfiguration.Empty;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("本地配置文件损坏，已保留原文件，未创建空配置覆盖它。", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        var tempPath = $"{path}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(stream, configuration, JsonOptions, cancellationToken);
            File.Move(tempPath, path, true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
            _gate.Release();
        }
    }
}
