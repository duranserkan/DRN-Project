using DRN.Framework.EntityFramework.Context;
using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Testing.Contexts.Postgres;

public class PostgresContainerSettings
{
    private const string InitialDefaultImage = "postgres";
    private const string InitialDefaultVersion = "19.0-alpine3.24";
    private const string InitialDefaultDigest = "sha256:cac45fb483caee3668946088a1c0532db89d5285c28dbfeac889b4068296e06f";

    public static string DefaultImage { get; set; } = InitialDefaultImage;
    public static string DefaultVersion { get; set; } = InitialDefaultVersion;
    public static string DefaultDigest { get; set; } = InitialDefaultDigest;
    public static string DefaultPassword { get; set; } = "drn";

    public string? Image { get; init; } = DefaultImage;
    public string? Version { get; init; } = DefaultVersion;
    public string? Digest { get; init; }

    public string? Database { get; init; } = DbContextConventions.DefaultDatabase;
    public bool HasDatabase => !string.IsNullOrWhiteSpace(Database);

    [Personal]
    public string? Username { get; init; } = DbContextConventions.DefaultUsername;
    [Sensitive(false, Justification = "Username configuration presence flag.")]
    public bool HasUsername => !string.IsNullOrWhiteSpace(Username);

    [Sensitive]
    public string? Password { get; init; } = DefaultPassword;
    [Sensitive(false, Justification = "Password configuration presence flag.")]
    public bool HasPassword => !string.IsNullOrWhiteSpace(Password);

    public int HostPort { get; init; }
    public bool HasValidHostPort => HostPort is >= 0 and < 65535;

    public bool Reuse { get; init; }

    public string ContainerName { get; set; } = string.Empty;

    public bool HasContainerName => !string.IsNullOrWhiteSpace(ContainerName);

    public string GetImageTag() => ContainerImageTag.Resolve((Image, Version, Digest), (DefaultImage, DefaultVersion, DefaultDigest),
        (InitialDefaultImage, InitialDefaultVersion, InitialDefaultDigest));

    public PostgresContainerSettings Clone(int? hostPort = null) =>
        new()
        {
            Image = Image,
            Version = Version,
            Digest = Digest,
            Database = Database,
            Username = Username,
            Password = Password,
            HostPort = hostPort ?? HostPort,
            Reuse = Reuse,
            ContainerName = ContainerName
        };
}
