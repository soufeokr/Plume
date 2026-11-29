using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Plume;

/// <summary>
/// Signe un paquet .msix avec un certificat, grâce à l'API de signature de Windows (mssign32.dll),
/// comme le fait l'outil SignTool du SDK Windows (absent des PC des utilisateurs).
/// D'après l'exemple de Microsoft « How to programmatically sign an app package ».
/// </summary>
static class AppxSigner
{
    const uint SIGNER_SUBJECT_FILE = 1;
    const uint SIGNER_CERT_STORE = 2;
    const uint SIGNER_CERT_POLICY_CHAIN_NO_ROOT = 8;
    const uint SIGNER_NO_ATTR = 0;
    const uint CALG_SHA_256 = 0x800C;

    [StructLayout(LayoutKind.Sequential)]
    struct SIGNER_FILE_INFO { public uint cbSize; public IntPtr pwszFileName; public IntPtr hFile; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIGNER_SUBJECT_INFO { public uint cbSize; public IntPtr pdwIndex; public uint dwSubjectChoice; public IntPtr pSignerFileInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIGNER_CERT_STORE_INFO { public uint cbSize; public IntPtr pSigningCert; public uint dwCertPolicy; public IntPtr hCertStore; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIGNER_CERT { public uint cbSize; public uint dwCertChoice; public IntPtr pCertStoreInfo; public IntPtr hwnd; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIGNER_SIGNATURE_INFO
    {
        public uint cbSize; public uint algidHash; public uint dwAttrChoice;
        public IntPtr pAttrAuthcode; public IntPtr psAuthenticated; public IntPtr psUnauthenticated;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIGNER_SIGN_EX2_PARAMS
    {
        public uint dwFlags; public IntPtr pSubjectInfo; public IntPtr pSigningCert; public IntPtr pSignatureInfo;
        public IntPtr pProviderInfo; public uint dwTimestampFlags; public IntPtr pszAlgorithmOid;
        public IntPtr pwszTimestampURL; public IntPtr pCryptAttrs; public IntPtr pSipData;
        public IntPtr pSignerContext; public IntPtr pCryptoPolicy; public IntPtr pReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct APPX_SIP_CLIENT_DATA { public IntPtr pSignerParams; public IntPtr pAppxSipState; }

    [DllImport("mssign32.dll", CharSet = CharSet.Unicode)]
    static extern int SignerSignEx2(
        uint dwFlags, IntPtr pSubjectInfo, IntPtr pSignerCert, IntPtr pSignatureInfo, IntPtr pProviderInfo,
        uint dwTimestampFlags, IntPtr pszTimestampAlgorithmOid, IntPtr pwszHttpTimeStamp,
        IntPtr psRequest, IntPtr pSipData, IntPtr ppSignerContext, IntPtr pCryptoPolicy, IntPtr pReserved);

    /// <summary>Signe le paquet sur place. Le certificat doit contenir sa clé privée.</summary>
    public static void Sign(string packagePath, X509Certificate2 certificate)
    {
        // Toutes les structures sont copiées en mémoire non managée : la signature d'un paquet
        // relit les paramètres à travers des pointeurs, qui doivent rester valides.
        var allocations = new List<IntPtr>();
        IntPtr Put<T>(T value) where T : struct
        {
            var p = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
            Marshal.StructureToPtr(value, p, false);
            allocations.Add(p);
            return p;
        }

        var fileName = Marshal.StringToHGlobalUni(packagePath);
        allocations.Add(fileName);
        IntPtr sipData = IntPtr.Zero;
        try
        {
            var index = Put(0u);
            var fileInfo = Put(new SIGNER_FILE_INFO { cbSize = (uint)Marshal.SizeOf<SIGNER_FILE_INFO>(), pwszFileName = fileName });
            var subject = Put(new SIGNER_SUBJECT_INFO
            {
                cbSize = (uint)Marshal.SizeOf<SIGNER_SUBJECT_INFO>(), pdwIndex = index,
                dwSubjectChoice = SIGNER_SUBJECT_FILE, pSignerFileInfo = fileInfo,
            });
            var storeInfo = Put(new SIGNER_CERT_STORE_INFO
            {
                cbSize = (uint)Marshal.SizeOf<SIGNER_CERT_STORE_INFO>(), pSigningCert = certificate.Handle,
                dwCertPolicy = SIGNER_CERT_POLICY_CHAIN_NO_ROOT,
            });
            var cert = Put(new SIGNER_CERT
            {
                cbSize = (uint)Marshal.SizeOf<SIGNER_CERT>(), dwCertChoice = SIGNER_CERT_STORE, pCertStoreInfo = storeInfo,
            });
            // Le paquet est haché en SHA-256 par MakeAppx : la signature doit utiliser le même algorithme
            var signature = Put(new SIGNER_SIGNATURE_INFO
            {
                cbSize = (uint)Marshal.SizeOf<SIGNER_SIGNATURE_INFO>(), algidHash = CALG_SHA_256, dwAttrChoice = SIGNER_NO_ATTR,
            });

            var parameters = new SIGNER_SIGN_EX2_PARAMS
            {
                pSubjectInfo = subject, pSigningCert = cert, pSignatureInfo = signature,
            };
            var paramsPtr = Put(parameters);
            sipData = Put(new APPX_SIP_CLIENT_DATA { pSignerParams = paramsPtr });
            parameters.pSipData = sipData;
            Marshal.StructureToPtr(parameters, paramsPtr, false);

            int hr = SignerSignEx2(0, subject, cert, signature, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero,
                                   IntPtr.Zero, sipData, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hr != 0) throw new Win32Exception(hr, $"Signature du paquet impossible (0x{hr:X8})");
        }
        finally
        {
            if (sipData != IntPtr.Zero)
            {
                var state = Marshal.PtrToStructure<APPX_SIP_CLIENT_DATA>(sipData).pAppxSipState;
                if (state != IntPtr.Zero) Marshal.Release(state);
            }
            foreach (var p in allocations) Marshal.FreeHGlobal(p);
        }
    }
}
