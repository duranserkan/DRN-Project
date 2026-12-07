namespace DRN.Framework.Testing.Contexts;

public abstract class ContainerSettings
{
    private readonly (string Image, string Version, string Digest) _defaults;
    private readonly (string Image, string Version, string Digest) _initial;

    private protected ContainerSettings((string Image, string Version, string Digest) defaults,
        (string Image, string Version, string Digest) initial)
    {
        _defaults = defaults;
        _initial = initial;
        Image = defaults.Image;
        Version = defaults.Version;
    }

    private protected ContainerSettings(ContainerSettings source)
    {
        _defaults = source._defaults;
        _initial = source._initial;
        Image = source.Image;
        Version = source.Version;
        Digest = source.Digest;
    }

    public string? Image { get; init; }
    public string? Version { get; init; }
    public string? Digest { get; init; }

    public string GetImageTag() => ContainerImageTag.Resolve((Image, Version, Digest), _defaults, _initial);
}
