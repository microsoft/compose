////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      compression_utils.cs
//
//  Abstract:
//      Compression helpers.
//

using System.IO;
using System.IO.Compression;

namespace Compose.Utils
{
    /// <summary>
    /// Compression helpers.
    /// </summary>
    public static class CompressionUtils
    {
        /// <summary>
        /// Compresses bytes using gzip.
        /// </summary>
        public static byte[] CompressWithGzip(
            byte[] bytes,
            CompressionLevel compressionLevel = CompressionLevel.Optimal)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, compressionLevel, leaveOpen: true)) {
                gzip.Write(bytes);
            }
            return output.ToArray();
        }
    }
}
