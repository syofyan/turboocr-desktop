using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Application.Ports;

public interface IImageTagService
{
    Task<ImageTagCatalog> GetTagsAsync(CancellationToken ct = default);
}
