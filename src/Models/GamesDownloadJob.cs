using GogOssLibraryNS.Enums;

namespace GogOssLibraryNS.Models
{
    public class GamesDownloadJob
    {
        public GamesDownloadJob(string filePath, long offset, GogDepot.Chunk chunk, DepotFileType depotFileType, string productId, int manifestVersion, long fileSize, int totalChunks, string url)
        {
            this.filePath = filePath;
            this.offset = offset;
            this.chunk = chunk;
            this.depotFileType = depotFileType;
            this.productId = productId;
            this.manifestVersion = manifestVersion;
            this.fileSize = fileSize;
            this.totalChunks = totalChunks;
            this.url = url;
        }

        public string filePath { get; set; }
        public long offset { get; set; }
        public GogDepot.Chunk chunk { get; set; }
        public DepotFileType depotFileType { get; set; }
        public string productId { get; set; }
        public int manifestVersion { get; set; }
        public long fileSize { get; set; }
        public int totalChunks { get; set; }
        public string url { get; set; }
    }
}
