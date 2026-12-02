////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      regex_utils.cs
//
//  Abstract:
//      Shared generated regular expressions for Compose.
//

using System.Text.RegularExpressions;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing generated regular expressions for Compose.
    /// </summary>
    public static partial class RegexUtils
    {
        /// <summary>
        /// A regex pattern fragment that matches identifiers.
        /// </summary>
        internal const string IdentifierPattern = @"[A-Za-z_][A-Za-z0-9_]*";

        /// <summary>
        /// A regex pattern fragment that matches decimal numbers.
        /// </summary>
        internal const string DecimalNumberPattern = @"[0-9]+(?:\.[0-9]+)?";

        /// <summary>
        /// A regex pattern fragment that matches single- or double-quoted strings.
        /// </summary>
        internal const string QuotedStringPattern = @"""[^""]*""|'[^']*'";

        /// <summary>
        /// A regex pattern that matches one complete identifier.
        /// </summary>
        [GeneratedRegex("^" + IdentifierPattern + "$", RegexOptions.CultureInvariant)]
        internal static partial Regex IdentifierRegexPattern();

        /// <summary>
        /// A regex pattern that finds identifiers in source text.
        /// </summary>
        [GeneratedRegex(IdentifierPattern, RegexOptions.CultureInvariant)]
        internal static partial Regex IdentifierTokenRegexPattern();

        /// <summary>
        /// A regex pattern that matches one complete decimal number.
        /// </summary>
        [GeneratedRegex("^" + DecimalNumberPattern + "$", RegexOptions.CultureInvariant)]
        internal static partial Regex DecimalNumberRegexPattern();

        /// <summary>
        /// A regex pattern that matches one complete single- or double-quoted string.
        /// </summary>
        [GeneratedRegex("^" + QuotedStringPattern + "$", RegexOptions.CultureInvariant)]
        internal static partial Regex QuotedStringRegexPattern();

        /// <summary>
        /// A regex pattern that matches alphanumeric strings, including underscores and hyphens.
        /// </summary>
        [GeneratedRegex(@"^[\w-]+$")]
        public static partial Regex AlphanumericRegexPattern();

        /// <summary>
        /// A regex pattern that matches one or more whitespace characters.
        /// </summary>
        [GeneratedRegex(@"\s+")]
        public static partial Regex WhitespaceRegexPattern();

        /// <summary>
        /// A regex pattern that matches file paths enclosed in backticks.
        /// </summary>
        [GeneratedRegex(@"`([a-zA-Z]:[\\/]|[\\/]|\.{1,2}[\\/])[^`\r\n]*`")]
        public static partial Regex FilePathRegexPattern();

        /// <summary>
        /// A regex pattern that matches globally unique identifiers (GUIDs).
        /// </summary>
        [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
        public static partial Regex GuidRegexPattern();

    }
}
