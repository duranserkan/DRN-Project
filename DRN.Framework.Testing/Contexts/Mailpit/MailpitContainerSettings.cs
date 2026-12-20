namespace DRN.Framework.Testing.Contexts.Mailpit;

public class MailpitContainerSettings : ContainerSettings
{
    public MailpitContainerSettings() : base((DefaultImage, DefaultVersion, DefaultDigest),
        (InitialDefaultImage, InitialDefaultVersion, InitialDefaultDigest)) { }

    private const string InitialDefaultImage = "axllent/mailpit";
    private const string InitialDefaultVersion = "v1.35.1";
    private const string InitialDefaultDigest = "sha256:1f1a10999bb1ff72519f4d2693b1e08d878dd90f3beeb6abb5ecf1889f960721";

    public static string DefaultImage { get; set; } = InitialDefaultImage;
    public static string DefaultVersion { get; set; } = InitialDefaultVersion;
    public static string DefaultDigest { get; set; } = InitialDefaultDigest;

    public ushort SmtpHostPort { get; init; }
    public ushort WebHostPort { get; init; }
}
