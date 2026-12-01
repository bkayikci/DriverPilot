using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace DriverPilot.Core.Install;

public sealed record SignatureInfo(bool IsValid, string? Signer, string Status);

/// <summary>Authenticode verification through WinVerifyTrust.</summary>
public static class SignatureVerifier
{
    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Signer names we accept for driver payloads (substring match on the certificate subject).</summary>
    public static readonly string[] TrustedPublishers =
    [
        "Microsoft", "Dell", "HP Inc", "Hewlett", "Lenovo", "NVIDIA", "Advanced Micro Devices", "Intel",
        "Realtek", "Micro-Star", "ASUSTeK", "GIGA-BYTE", "Qualcomm", "Broadcom", "MediaTek", "Synaptics",
        "ELAN", "Conexant", "Cirrus", "Waves", "Killer", "Rivet", "Marvell", "Logitech",
    ];

    public static SignatureInfo Verify(string file)
    {
        string? signer = null;
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            signer = new X509Certificate2(cert).GetNameInfo(X509NameType.SimpleName, false);
        }
        catch
        {
            // Unsigned files throw; WinVerifyTrust below gives the definitive answer.
        }

        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = file,
        };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0,
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x00000080, // WTD_REVOCATION_CHECK_NONE (offline-friendly)
            };
            var action = WintrustActionGenericVerifyV2;
            var hr = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            var status = hr switch
            {
                0 => "Geçerli imza",
                unchecked((int)0x800B0100) => "İmzasız dosya",
                unchecked((int)0x80096010) => "İmza bozuk",
                unchecked((int)0x800B0109) => "Güvenilmeyen kök sertifika",
                unchecked((int)0x800B0101) => "Sertifika süresi dolmuş",
                _ => $"Doğrulanamadı (0x{hr:X8})",
            };
            return new SignatureInfo(hr == 0, signer, status);
        }
        finally
        {
            Marshal.FreeHGlobal(pFile);
        }
    }

    /// <summary>
    /// Whole-word match at the start of the signer name, so "Intel Corporation" passes but
    /// "Intelligent Tools LLC" or "Not Microsoft Ltd" do not.
    /// </summary>
    public static bool IsTrustedPublisher(string? signer) =>
        !string.IsNullOrWhiteSpace(signer) &&
        TrustedPublishers.Any(p => System.Text.RegularExpressions.Regex.IsMatch(
            signer.Trim(), $@"^{System.Text.RegularExpressions.Regex.Escape(p)}\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
