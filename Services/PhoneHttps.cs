using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace BudgetApp.Services;

/// <summary>
/// Phone mode: the home network gets HTTPS only, so passwords and sign-in tokens are encrypted on the Wi-Fi.
/// This PC's browser keeps using plain http://localhost (traffic that never leaves the PC).
///
/// The certificate is this PC's own (no certificate authority is involved): it's made once and kept in the Windows
/// certificate store for the current user. The phone app pins it: the first time, you compare its security code with the
/// one on the Settings page, and from then on the phone only talks to this exact certificate.
/// </summary>
public static class PhoneHttps
{
    public const int Port = 5193;
    const string Subject = "CN=Budget app phone link";

    /// <summary>True when started with the phone launch profile (PhoneMode=true).</summary>
    public static bool Enabled(IConfiguration config) => config.GetValue<bool>("PhoneMode");

    /// <summary>
    /// http on localhost for this PC, https on each of the PC's home-network addresses for phones. Same port for both,
    /// so one firewall rule covers it. If the PC's address changes (new router, no DHCP reservation), restart the app.
    /// </summary>
    public static void Listen(KestrelServerOptions k)
    {
        k.ListenLocalhost(Port);
        var cert = Certificate();
        foreach (var ip in LanAddresses())
            k.Listen(ip, Port, o => o.UseHttps(cert));
    }

    /// <summary>The code to compare on the phone: the start of the certificate's SHA-256 fingerprint, e.g. "3F9A 12BC 77E0 5D41".</summary>
    public static string SecurityCode() => Code(Certificate().GetCertHashString(HashAlgorithmName.SHA256));

    public static string Code(string sha256Hex) => string.Join(' ', Enumerable.Range(0, 4).Select(i => sha256Hex.Substring(i * 4, 4))).ToUpperInvariant();

    public static List<IPAddress> LanAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(u => u.Address)
        .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254."))
        .Distinct().ToList();

    static X509Certificate2? _cert;

    /// <summary>This PC's certificate, made the first time it's needed.</summary>
    public static X509Certificate2 Certificate()
    {
        if (_cert is not null) return _cert;
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        _cert = store.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, Subject, validOnly: false)
            .Where(c => c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(30))
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
        if (_cert is null)
        {
            _cert = Create();
            store.Add(_cert);
        }
        return _cert;
    }

    static X509Certificate2 Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // server authentication
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Environment.MachineName);
        foreach (var ip in LanAddresses()) names.AddIpAddress(ip);
        req.CertificateExtensions.Add(names.Build());

        using var made = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
        // Re-import so Windows keeps the private key (a freshly made key only lives in memory).
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null,
            X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);
    }
}
