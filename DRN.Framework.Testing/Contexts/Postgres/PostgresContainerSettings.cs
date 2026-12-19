using DRN.Framework.EntityFramework.Context;
using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Testing.Contexts.Postgres;

public class PostgresContainerSettings : ContainerSettings
{
    public PostgresContainerSettings() : base((DefaultImage, DefaultVersion, DefaultDigest),
        (InitialDefaultImage, InitialDefaultVersion, InitialDefaultDigest)) { }

    private PostgresContainerSettings(PostgresContainerSettings source) : base(source) { }

    private const string InitialDefaultImage = "postgres";
    private const string InitialDefaultVersion = "19.0-alpine3.25";
    private const string InitialDefaultDigest = "sha256:6b82e2d3451fb17269ec8993e3aaad8e02f8d729c8c207a0a3cb83a3e938b6b8";

    public static string DefaultImage { get; set; } = InitialDefaultImage;
    public static string DefaultVersion { get; set; } = InitialDefaultVersion;
    public static string DefaultDigest { get; set; } = InitialDefaultDigest;
    public static string DefaultPassword { get; set; } = "drn";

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

    public PostgresContainerSettings Clone(int? hostPort = null) =>
        new(this)
        {
            Database = Database,
            Username = Username,
            Password = Password,
            HostPort = hostPort ?? HostPort,
            Reuse = Reuse,
            ContainerName = ContainerName
        };
}
