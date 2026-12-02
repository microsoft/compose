////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      http_utils.cs
//
//  Abstract:
//      HTTP utilities for Compose.
//

using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing HTTP operations for Compose.
    /// </summary>
    public static class HttpUtils
    {
        /// <summary>
        /// Shared HttpClient instance with infinite timeout.
        /// </summary>
        private static readonly HttpClient httpClient = new() {
            Timeout = Timeout.InfiniteTimeSpan
        };

        /// <summary>
        /// Represents progress information for a streaming download.
        /// </summary>
        public sealed record DownloadProgress
        {
            /// <summary>
            /// Bytes received so far.
            /// </summary>
            public long BytesReceived { get; init; }

            /// <summary>
            /// Total bytes expected, if known from response headers.
            /// </summary>
            public long? TotalBytes { get; init; }

            /// <summary>
            /// Average transfer speed in bytes per second.
            /// </summary>
            public double BytesPerSecond { get; init; }
        }

        /// <summary>
        /// Downloads a file while streaming progress updates to the caller.
        /// </summary>
        /// <param name="url">The source URL.</param>
        /// <param name="destinationPath">The destination file path.</param>
        /// <param name="timeout">Optional timeout for the request.</param>
        /// <param name="onProgress">Optional callback for progress updates.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        public static async Task DownloadFileAsync(
            string url,
            string destinationPath,
            TimeSpan? timeout = null,
            Action<DownloadProgress> onProgress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(destinationDir)) {
                Directory.CreateDirectory(destinationDir);
            }
            string tempPath = destinationPath + ".download";
            if (File.Exists(tempPath)) {
                File.Delete(tempPath);
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout.HasValue) {
                cts.CancelAfter(timeout.Value);
            }
            try {
                using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                response.EnsureSuccessStatusCode();
                long? totalBytes = response.Content.Headers.ContentLength;
                long bytesReceived = 0;
                var started = Stopwatch.StartNew();
                var lastReport = TimeSpan.Zero;
                // Scoped block ensures the FileStream is closed before File.Move.
                await using (var source = await response.Content.ReadAsStreamAsync(cts.Token))
                await using (var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true)) {
                    byte[] buffer = new byte[81920];
                    while (true) {
                        int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token);
                        if (read == 0) {
                            break;
                        }
                        await target.WriteAsync(buffer.AsMemory(0, read), cts.Token);
                        bytesReceived += read;
                        if (onProgress is not null &&
                            (started.Elapsed - lastReport >= TimeSpan.FromMilliseconds(100) ||
                             (totalBytes.HasValue && bytesReceived >= totalBytes.Value))) {
                            onProgress(new DownloadProgress {
                                BytesReceived = bytesReceived,
                                TotalBytes = totalBytes,
                                BytesPerSecond = bytesReceived / Math.Max(started.Elapsed.TotalSeconds, 0.001)
                            });
                            lastReport = started.Elapsed;
                        }
                    }
                    await target.FlushAsync(cts.Token);
                }
                onProgress?.Invoke(new DownloadProgress {
                    BytesReceived = bytesReceived,
                    TotalBytes = totalBytes,
                    BytesPerSecond = bytesReceived / Math.Max(started.Elapsed.TotalSeconds, 0.001)
                });
                // Retry the move to handle transient locks from antivirus real-time scanning.
                for (int attempt = 0; ; attempt++) {
                    try {
                        File.Move(tempPath, destinationPath, overwrite: true);
                        break;
                    }
                    catch (IOException) when (attempt < 3) {
                        await Task.Delay(500 * (attempt + 1), cts.Token);
                    }
                }
            }
            catch {
                if (File.Exists(tempPath)) {
                    try { File.Delete(tempPath); } catch { }
                }
                throw;
            }
        }

        /// <summary>
        /// Formats a byte count as megabytes.
        /// </summary>
        public static string FormatMegabytes(long bytes) =>
            $"{bytes / (1024d * 1024d):F1} MB";

        /// <summary>
        /// Formats a transfer rate in bytes per second as MB/s.
        /// </summary>
        public static string FormatMegabytesPerSecond(double bytesPerSecond) =>
            $"{bytesPerSecond / (1024d * 1024d):F1} MB/s";
    }
}