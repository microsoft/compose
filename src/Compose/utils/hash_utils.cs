////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      hash_utils.cs
//
//  Abstract:
//      Hashing utilities for Compose.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing hashing operations for Compose.
    /// </summary>
    public static class HashUtils
    {
        /// <summary>
        /// Computes the hash for the specified string value.
        /// </summary>
        /// <param name="value">The string value to hash.</param>
        /// <returns>A hash string representing the string value.</returns>
        public static string GetHash(string value)
        {
            // Normalize the line endings to ensure consistent hashing.
            value = StringUtils.NormalizeLineEndings(value ?? string.Empty);
            byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return Convert.ToBase64String(hashBytes);
        }

        /// <summary>
        /// Computes the combined hash for the specified string values.
        /// </summary>
        /// <param name="values">The string values to hash.</param>
        /// <returns>A hash string representing the string values.</returns>
        public static string GetHash(IEnumerable<string> values)
        {
            using var stream = new MemoryStream();
            foreach (var value in values) {
                // Normalize the line endings to ensure consistent hashing.
                var normalized = StringUtils.NormalizeLineEndings(value ?? string.Empty);
                var bytes = Encoding.UTF8.GetBytes(normalized);
                // Write length prefix (4 bytes) to avoid ambiguity.
                var lengthBytes = BitConverter.GetBytes(bytes.Length);
                stream.Write(lengthBytes, 0, lengthBytes.Length);
                // Write the actual text content.
                stream.Write(bytes, 0, bytes.Length);
            }
            stream.Position = 0;
            return GetHash(stream);
        }

        /// <summary>
        /// Computes the hash for the specified stream of bytes.
        /// </summary>
        /// <param name="stream">The stream of bytes to hash.</param>
        /// <returns>A hash string representing the stream of bytes.</returns>
        public static string GetHash(Stream stream)
        {
            byte[] hashBytes = SHA256.HashData(stream);
            return Convert.ToBase64String(hashBytes);
        }

        /// <summary>
        /// Computes a lower-case SHA-256 digest for protocol-visible provenance fields.
        /// </summary>
        public static string GetSha256Digest(string value) =>
            GetSha256Digest(Encoding.UTF8.GetBytes(value ?? string.Empty));

        /// <summary>
        /// Computes a lower-case raw SHA-256 hex value for text stored without a digest prefix.
        /// </summary>
        public static string GetSha256Hex(string value) =>
            GetSha256Hex(Encoding.UTF8.GetBytes(value ?? string.Empty));

        /// <summary>
        /// Computes a lower-case raw SHA-256 hex value for bytes stored without a digest prefix.
        /// </summary>
        public static string GetSha256Hex(byte[] value) =>
            Convert.ToHexStringLower(SHA256.HashData(value ?? []));

        /// <summary>
        /// Computes a lower-case SHA-256 digest for protocol-visible byte payloads.
        /// </summary>
        public static string GetSha256Digest(byte[] value) =>
            "sha256:" + GetSha256Hex(value);

        /// <summary>
        /// Computes a lower-case SHA-256 digest for a protocol-visible stream payload.
        /// </summary>
        public static string GetSha256Digest(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        /// <summary>
        /// Computes a lower-case SHA-256 digest for a non-empty protocol-visible text field.
        /// </summary>
        public static string GetSha256DigestOrNull(string value) =>
            string.IsNullOrEmpty(value) ? null : GetSha256Digest(value);

        /// <summary>
        /// Computes a lower-case SHA-256 digest for a non-null protocol-visible byte payload.
        /// </summary>
        public static string GetSha256DigestOrNull(byte[] value) =>
            value is null ? null : GetSha256Digest(value);

        /// <summary>
        /// Computes a lower-case SHA-256 digest for an existing file.
        /// </summary>
        public static string GetFileSha256DigestOrNull(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return null;
            }
            using var stream = File.OpenRead(filePath);
            return GetSha256Digest(stream);
        }

        /// <summary>
        /// Computes the hash for the specified chat messages.
        /// </summary>
        /// <param name="messages">The chat messages to hash.</param>
        /// <returns>A hash string representing the chat messages.</returns>
        public static string GetHash(IEnumerable<ChatMessage> messages)
        {
            string text = string.Join("\n", messages.Select(m => $"{m.Role}:{m.Text}"));
            return GetHash(text);
        }

        /// <summary>
        /// Gets the hash of the contents of the specified file.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        /// <returns>The hash of the file contents, or null if file not found.</returns>
        public static string GetFileContentsHash(string filePath)
        {
            if (!File.Exists(filePath)) {
                return null;
            }
            var content = FileUtils.ReadFile(filePath);
            return GetHash(content);
        }

        /// <summary>
        /// Gets the hash for a file, trying git hash first, then falling back to content hash.
        /// </summary>
        /// <param name="filePath">The path to the file.</param>
        /// <returns>The hash of the file (git hash or content hash), or null if file not found.</returns>
        public static async Task<string> GetFileHashAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return null;
            }
            // Try git hash first.
            var gitHash = await GitUtils.GetFileHashAsync(filePath);
            if (!string.IsNullOrWhiteSpace(gitHash)) {
                return gitHash;
            }
            // Fall back to content hash.
            try {
                var content = await FileUtils.ReadFileAsync(filePath);
                return GetHash(content);
            }
            catch {
                return null;
            }
        }

        /// <summary>
        /// Utility class for computing 64-bit hash codes.
        /// </summary>
        /// <remarks>
        /// Uses the FNV-1a hash algorithm for combining hash codes.
        /// See http://www.isthe.com/chongo/tech/comp/fnv/index.html.
        /// </remarks>
        public class HashCode64
        {
            /// <summary>
            /// FNV offset basis.
            /// </summary>
            private ulong value = 14695981039346656037UL;

            /// <summary>
            /// Adds an object's hash code to the combined hash.
            /// </summary>
            public void Add<T>(T obj)
            {
                var hash = (ulong)(obj?.GetHashCode() ?? 0);
                value ^= hash;
                value *= 1099511628211UL; // FNV prime
            }

            /// <summary>
            /// Returns the combined hash code.
            /// </summary>
            public ulong ToHashCode() => value;
        }
    }
}