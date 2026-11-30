using System.Collections.Generic;
using static GogOssLibraryNS.Models.GogDepot;

namespace GogOssLibraryNS.Models
{
    // This will be v2
    public class BigDepot
    {
        public string overlayVersion { get; set; }
        public string webVersion { get; set; }
        public Dictionary<string, BigDepotEntry> entries { get; set; } = new();
    }

    public class BigDepotEntry
    {
        public string path { get; set; } = "";
        public List<Chunk> chunks { get; set; }
        public EntryType type { get; set; } = EntryType.File;
        public List<string> flags { get; set; }
        public string checksum { get; set; } = "";
        public ChecksumAlgorithm checksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
        public sfcRef sfcRef { get; set; }
        public string redistTargetDir { get; set; }
        public PatchTarget patchTarget { get; set; }
        public string productId { get; set; }
        public long offset { get; set; }
        public string url { get; set; }
        public long totalSize { get; set; } = 0;
        public long totalCompressedSize { get; set; } = 0;
        public int manifestVersion = 2;
    }

    public enum EntryType
    {
        File,
        Directory,
        Patch,
        Sfc
    }

    public enum ChecksumAlgorithm
    {
        md5,
        sha256
    }

    public class PatchTarget
    {
        public string path { get; set; } = "";
        public double size { get; set; } = 0;
        public string checksum { get; set; } = "";
        public ChecksumAlgorithm checksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
    }
}
