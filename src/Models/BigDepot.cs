using System.Collections.Generic;

namespace GogOssLibraryNS.Models
{
    // BigDepot v2
    public class BigDepot
    {
        public int bigDepotVersion { get; set; }
        public string overlayVersion { get; set; }
        public string webVersion { get; set; }
        public List<Entry> entries { get; set; } = new();

        public class SmallFilesContainer
        {
            public List<Chunk> chunks { get; set; }
            public string depotHash { get; set; }
            public string productId { get; set; }
            public long totalSize { get; set; }
            public long totalCompressedSize { get; set; }
        }
        public List<SmallFilesContainer> sfcContainers { get; set; }

        public class Chunk
        {
            public string checksum { get; set; } = "";
            public ChecksumAlgorithm checksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
            public long size { get; set; }
            public string compressedChecksum { get; set; } = "";
            public ChecksumAlgorithm compressedChecksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
            public long compressedSize { get; set; }

        }
        public class Entry
        {
            public string path { get; set; } = "";
            public List<Chunk> chunks { get; set; }
            public EntryType type { get; set; } = EntryType.File;
            public List<string> flags { get; set; }
            public string checksum { get; set; } = "";
            public ChecksumAlgorithm checksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
            public GogDepot.sfcRef sfcRef { get; set; }
            public string redistTargetDir { get; set; }
            public PatchInfo patchInfo { get; set; }
            public string productId { get; set; }

            public BigDepotFilev1 v1FileInfo { get; set; }
            public class BigDepotFilev1
            {
                public long offset { get; set; }
                public string url { get; set; }
            }
            public long totalSize { get; set; } = 0;
            public long totalCompressedSize { get; set; } = 0;
        }

        public enum EntryType
        {
            File,
            Directory,
            Patch,
        }

        public enum ChecksumAlgorithm
        {
            md5,
            sha256
        }

        public class PatchInfo
        {
            public class PatchSource
            {
                public string path { get; set; } = "";
                public string checksum { get; set; } = "";
                public ChecksumAlgorithm checksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
            }

            public class PatchTarget
            {
                public double size { get; set; } = 0;
                public string path { get; set; } = "";
                public string checksum { get; set; } = "";
                public ChecksumAlgorithm checksumAlgorithm { get; set; } = ChecksumAlgorithm.md5;
            }

            public PatchSource source { get; set; } = new();
            public PatchTarget target { get; set; } = new();
        }
    }
}
