using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Testing.Contexts.RabbitMQ;

public class RabbitMQContainerSettings : ContainerSettings
{
    public RabbitMQContainerSettings() : base((DefaultImage, DefaultVersion, DefaultDigest),
        (InitialDefaultImage, InitialDefaultVersion, InitialDefaultDigest)) { }

    private const string InitialDefaultImage = "rabbitmq";
    private const string InitialDefaultVersion = "4.4.1-management-alpine";
    private const string InitialDefaultDigest = "sha256:74a59d9520d8b80f11871ba942e8a63645050b6500b5b74c22475c91ac4ad089";

    public static string DefaultImage { get; set; } = InitialDefaultImage;
    public static string DefaultVersion { get; set; } = InitialDefaultVersion;
    public static string DefaultDigest { get; set; } = InitialDefaultDigest;

    [Personal]
    public string? Username { get; init; }
    [Sensitive(false, Justification = "Username configuration presence flag.")]
    public bool HasUsername => !string.IsNullOrWhiteSpace(Username);

    [Sensitive]
    public string? Password { get; init; }
    [Sensitive(false, Justification = "Password configuration presence flag.")]
    public bool HasPassword => !string.IsNullOrWhiteSpace(Password);
}
