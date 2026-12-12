namespace DRN.Framework.Hosting.Endpoints;

public interface IEndpointAccessor
{
    IReadOnlyList<Endpoint> Endpoints { get; }
    IReadOnlyList<ApiEndpoint> ApiEndpoints { get; }
    IReadOnlyList<PageEndpoint> PageEndpoints { get; }
    IReadOnlyDictionary<string, PageEndpoint> PageEndpointByPaths { get; }
    IEndpointHelper EndpointHelper { get; }
    Type ProgramType { get; }
}

public class EndpointAccessor(
    IEndpointHelper endpointHelper,
    IReadOnlyList<Endpoint> endpoints,
    IReadOnlyList<ApiEndpoint> apiEndpoints,
    IReadOnlyList<PageEndpoint> pageEndpoints,
    Type programType) : IEndpointAccessor
{
    public IReadOnlyList<Endpoint> Endpoints { get; private set; } = endpoints;
    public IReadOnlyList<ApiEndpoint> ApiEndpoints { get; private set; } = apiEndpoints;
    public IReadOnlyList<PageEndpoint> PageEndpoints { get; private set; } = pageEndpoints;
    public IReadOnlyDictionary<string, PageEndpoint> PageEndpointByPaths { get; private set; } =
        pageEndpoints.ToDictionary(page => page.ActionDescriptor.RelativePath, StringComparer.Ordinal);
    public IEndpointHelper EndpointHelper { get; } = endpointHelper;
    public Type ProgramType { get; } = programType;

    // A built hook may already hold the singleton when endpoint mapping finishes.
    internal void Bind(IReadOnlyList<Endpoint> mapped, IReadOnlyList<ApiEndpoint> controllers, IReadOnlyList<PageEndpoint> pages)
    {
        Endpoints = mapped;
        ApiEndpoints = controllers;
        PageEndpoints = pages;
        PageEndpointByPaths = pages.ToDictionary(page => page.ActionDescriptor.RelativePath, StringComparer.Ordinal);
    }
}
