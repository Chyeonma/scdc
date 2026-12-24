using System.Net.Mail;

namespace SCDC.Modules.Identity.Infrastructure.Email;

internal sealed class IdentityEmailOptions
{
    public const string SectionName = "Modules:Identity:Email";
    public bool Enabled { get; init; }
    public string PublicOrigin { get; init; } = "http://localhost:3000";
    public string KeyRingPath { get; init; } = ".identity-email-keys";
    public string KeyCertificatePath { get; init; } = "";
    public string KeyCertificatePassword { get; init; } = "";
    public string KeyCertificatePasswordFile { get; init; } = "";
    public EmailDecryptionCertificate[] DecryptionCertificates { get; init; } = [];
    public string SenderAddress { get; init; } = "";
    public string AppPassword { get; init; } = "";
    public string AppPasswordFile { get; init; } = "";
    public int PollSeconds { get; init; } = 2;
    public int BatchSize { get; init; } = 10;
    public int LeaseSeconds { get; init; } = 30;
    public int SendTimeoutSeconds { get; init; } = 10;
    public int MaxAttempts { get; init; } = 5;

    public bool HasValidOrigin(bool development) =>
        Uri.TryCreate(PublicOrigin, UriKind.Absolute, out var origin)
        && (origin.Scheme == Uri.UriSchemeHttps || development && origin.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(origin.UserInfo)
        && string.IsNullOrEmpty(origin.Query)
        && string.IsNullOrEmpty(origin.Fragment)
        && origin.AbsolutePath == "/";

    public bool HasCredentials()
    {
        try
        {
            return MailAddress.TryCreate(SenderAddress,out var address) && address.Address==SenderAddress
                && (!string.IsNullOrWhiteSpace(AppPassword) ^ !string.IsNullOrWhiteSpace(AppPasswordFile))
                && !string.IsNullOrWhiteSpace(ReadAppPassword());
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){return false;}
    }

    public bool UsesSecretFilesOutsideDevelopment() => string.IsNullOrEmpty(AppPassword)
        && string.IsNullOrEmpty(KeyCertificatePassword) && Path.IsPathRooted(KeyCertificatePath)
        && Path.IsPathRooted(KeyRingPath)
        && (!Enabled || Path.IsPathRooted(AppPasswordFile))
        && (KeyCertificatePasswordFile.Length==0 || Path.IsPathRooted(KeyCertificatePasswordFile))
        && DecryptionCertificates.All(c=>Path.IsPathRooted(c.Path) && (c.PasswordFile.Length==0 || Path.IsPathRooted(c.PasswordFile)));

    public string ReadAppPassword() => string.IsNullOrWhiteSpace(AppPasswordFile)
        ? AppPassword : File.ReadAllText(AppPasswordFile).Trim();

    public string ReadCertificatePassword() => string.IsNullOrWhiteSpace(KeyCertificatePasswordFile)
        ? KeyCertificatePassword : ReadCertificatePasswordFile(KeyCertificatePasswordFile);

    internal static string ReadCertificatePasswordFile(string path)=>path.Length==0 ? "" : File.ReadAllText(path).TrimEnd('\r','\n');
}

internal sealed class EmailDecryptionCertificate
{
    public string Path { get; init; }="";
    public string PasswordFile { get; init; }="";
}
