////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      validation_utils.cs
//
//  Abstract:
//      Common validation helpers for command and protocol values.
//

using System;
using System.IO;
using System.Linq;

namespace Compose.Utils
{
    /// <summary>
    /// Shared validation for command, selector, and protocol input values.
    /// </summary>
    internal static class InputValidation
    {
        private static readonly char[] UnsafeResourceCharacters = ['?', '#', '%'];

        /// <summary>
        /// Validates a resource identifier token.
        /// </summary>
        internal static void ValidateResourceToken(string value, string fieldName)
        {
            RejectControlCharacters(value, fieldName);
            if (!string.IsNullOrEmpty(value) && value.IndexOfAny(UnsafeResourceCharacters) >= 0) {
                throw new InvalidDataException(
                    $"{fieldName} contains an unsafe resource character. Do not include query strings, fragments, or URL-encoded values.");
            }
        }

        /// <summary>
        /// Validates free-form command or selector text.
        /// </summary>
        internal static void ValidateTextArgument(string value, string fieldName) =>
            RejectControlCharacters(value, fieldName);

        /// <summary>
        /// Allows multiline user text while reporting unsupported controls as argument errors.
        /// </summary>
        internal static void ValidateMultilineTextArgument(string value, string fieldName)
        {
            if (value is null) return;
            foreach (var character in value) {
                if (char.IsControl(character) && character is not '\r' and not '\n' and not '\t') {
                    throw new ArgumentException($"{fieldName} contains unsupported control characters.");
                }
            }
        }

        /// <summary>
        /// Validates a workspace-relative path-like token.
        /// </summary>
        internal static void ValidateRelativePathLikeToken(string value, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            RejectControlCharacters(value, fieldName);
            if (Path.IsPathRooted(value) || (value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':')) {
                throw new InvalidDataException($"{fieldName} must be relative to the workspace.");
            }
            var parts = value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(part => part == "..")) {
                throw new InvalidDataException($"{fieldName} must not contain `..` path traversal segments.");
            }
        }

        /// <summary>
        /// Rejects invisible control characters.
        /// </summary>
        private static void RejectControlCharacters(string value, string fieldName)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (value.Any(char.IsControl)) {
                throw new InvalidDataException($"{fieldName} contains control characters.");
            }
        }
    }
}
