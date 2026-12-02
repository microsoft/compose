////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      filter_settings.cs
//
//  Abstract:
//      Source filtering settings for transform scope and execution.
//

using System.Text.Json.Serialization;

namespace Compose.CodeAnalysis
{
    /// <summary>
    /// Filters source files within a transform.
    /// </summary>
    public sealed record FilterSettings
    {
        /// <summary>
        /// One or more glob patterns to include.
        /// </summary>
        [JsonPropertyName("included_patterns")]
        public string[] IncludedPatterns { get; init; } = [];

        /// <summary>
        /// One or more glob patterns to exclude.
        /// </summary>
        [JsonPropertyName("excluded_patterns")]
        public string[] ExcludedPatterns { get; init; } = [];

        /// <summary>
        /// Whether files under nested git repositories are excluded.
        /// </summary>
        [JsonIgnore]
        public bool ExcludeNestedRepos { get; init; }

        /// <summary>
        /// Whether files under the OS temporary directory are excluded.
        /// </summary>
        [JsonPropertyName("exclude_temp")]
        public bool ExcludeTemp { get; init; }
    }
}
