namespace DRN.Framework.Testing.Contexts.Mailpit;

public class MailpitContainerSettings
{
    private const string InitialDefaultImage = "axllent/mailpit";
    private const string InitialDefaultVersion = "v1.34.1";
    private const string InitialDefaultDigest = "sha256:1c0beb8db617aa61841cfcbb166529a6c246f606059038e3b0bf08d609fbfb3d";

    public static string DefaultImage { get; set; } = InitialDefaultImage;
    public static string DefaultVersion { get; set; } = InitialDefaultVersion;
    public static string DefaultDigest { get; set; } = InitialDefaultDigest;

    public string? Image { get; init; } = DefaultImage;
    public string? Version { get; init; } = DefaultVersion;
    public string? Digest { get; init; }

    public ushort SmtpHostPort { get; init; }
    public ushort WebHostPort { get; init; }

    public string GetImageTag() => ContainerImageTag.Resolve((Image, Version, Digest), (DefaultImage, DefaultVersion, DefaultDigest),
        (InitialDefaultImage, InitialDefaultVersion, InitialDefaultDigest));
}
