using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.Application.Ports;

public interface IImageTagService
{
    Task<ImageTagCatalog> GetTagsAsync(CancellationToken ct = default);
}
