namespace DRN.Framework.Testing.Contexts.Mailpit;

public class MailpitContainerSettings : ContainerSettings
{
    public MailpitContainerSettings() : base((DefaultImage, DefaultVersion, DefaultDigest),
        (InitialDefaultImage, InitialDefaultVersion, InitialDefaultDigest)) { }

    private const string InitialDefaultImage = "axllent/mailpit";
    private const string InitialDefaultVersion = "v1.34.1";
    private const string InitialDefaultDigest = "sha256:1c0beb8db617aa61841cfcbb166529a6c246f606059038e3b0bf08d609fbfb3d";

    public static string DefaultImage { get; set; } = InitialDefaultImage;
    public static string DefaultVersion { get; set; } = InitialDefaultVersion;
    public static string DefaultDigest { get; set; } = InitialDefaultDigest;

    public ushort SmtpHostPort { get; init; }
    public ushort WebHostPort { get; init; }
}
