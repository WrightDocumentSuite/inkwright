using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Inkwright;
using Inkwright.Cjk;
using Inkwright.Fonts;
using Inkwright.Forms;
using Inkwright.Layout;
using Inkwright.Signing;

CjkCMaps.Register();

using PdfDocument document = PdfDocument.Create();
Report.Create()
    .Page(page => page.Content().Text("Native AOT package smoke"))
    .Render(document);

PdfForm.OpenOrCreate(document).Fill(new SmokeForm("ok"));

byte[] unsignedBytes = document.ToArray();
bool sha256Supported = PdfSignatureAlgorithms.IsSupported(HashAlgorithmName.SHA256);

using RSA key = RSA.Create(2048);
var request = new CertificateRequest(
    "CN=Inkwright Native AOT Smoke",
    key,
    HashAlgorithmName.SHA256,
    RSASignaturePadding.Pkcs1);
request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
request.CertificateExtensions.Add(
    new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));

DateTimeOffset now = DateTimeOffset.UtcNow;
using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
byte[] signedBytes = PdfSigner.Sign(document, new PdfSignatureOptions
{
    Certificate = certificate,
    FieldName = "AotSmokeSignature",
    Reason = "Exercise packaged CMS signing under Native AOT",
    SigningTime = now,
});

PdfSignatureInfo signature = PdfSignatureVerifier.Verify(signedBytes).Single();
if (document.Pages.Count != 1 ||
    !sha256Supported ||
    unsignedBytes.Length < 200 ||
    signedBytes.Length <= unsignedBytes.Length ||
    !signature.IsValid ||
    signature.FieldName != "AotSmokeSignature" ||
    signature.SignerCertificate?.Thumbprint != certificate.Thumbprint)
{
    throw new InvalidOperationException("The package smoke test produced an invalid document.");
}

// The built-in fonts have no Cyrillic: a report takes it from an installed font, and only a machine
// without fonts prints question marks.
bool fontInstalled = new[] { "Arial", "Liberation Sans", "DejaVu Sans" }.Any(family => SystemFonts.Find(family) is not null);
using PdfDocument national = PdfDocument.Load(
    Report.Create().Page(page => page.Content().Text("Привет, мир")).ToArray());
string printed = national.Pages[0].ExtractText().Trim();
if (printed != (fontInstalled ? "Привет, мир" : "??????, ???"))
    throw new InvalidOperationException($"The report printed '{printed}'; font installed: {fontInstalled}.");

Console.WriteLine(
    $"pages={document.Pages.Count};sha256={sha256Supported};signed={signature.IsValid};bytes={signedBytes.Length};cyrillic={fontInstalled}");

[PdfForm]
internal partial record SmokeForm([property: PdfField("value")] string Value);
