namespace MediaFileOrganizer.Core;

public interface IMediaOrganizer
{
    Task<OrganizationPlan> PreviewAsync(OrganizationOptions options, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<TransferReport> CopyAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<TransferReport> MoveAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default);
}

public sealed class OrganizationException(string message) : Exception(message);
