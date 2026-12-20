using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

namespace NivoraSetup.Engine
{
    /// <summary>Access to the application archive embedded in the setup executable.</summary>
    public static class Payload
    {
        private const string ResourceName = "NivoraSetup.payload.zip";

        public static bool IsPresent =>
            Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains(ResourceName);

        public static Stream Open() => Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);

        private static long? _size;

        /// <summary>Total uncompressed size of the payload in bytes.</summary>
        public static long UncompressedSize
        {
            get
            {
                if (_size.HasValue) return _size.Value;
                if (!IsPresent) return 0;
                using (var s = Open())
                using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
                    _size = zip.Entries.Sum(e => e.Length);
                return _size.Value;
            }
        }

        public static string LicenseText
        {
            get
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("NivoraSetup.LICENSE.txt"))
                using (var r = new StreamReader(s))
                    return r.ReadToEnd();
            }
        }
    }
}
