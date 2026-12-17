namespace DepotTithe.Core.Storage;

public interface IDirectoryInspector
{
    VolumeStorageInfo? InspectVolume(string path);
    FileStorageSnapshot InspectFile(string filePath, string? rootPath = null);
    DirectoryInspectionSummary InspectDirectory(string rootPath, CancellationToken cancellationToken = default);
}
