namespace MediaFileOrganizer.Core;

public interface IMediaMetadataReader
{
    Task<MediaMetadataResult> ReadAsync(string path, CancellationToken cancellationToken = default);
}
