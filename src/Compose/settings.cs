////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      settings.cs
//
//  Abstract:
//      Configuration settings and options for Compose.
//

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using Compose.Agents;
using Compose.Logging;
using Compose.Targets;
using Compose.Utils;

namespace Compose
{
    /// <summary>
    /// The various settings options in compose.
    /// </summary>
    public sealed record Settings
    {
        /// <summary>
        /// The default file name for persisted settings.
        /// </summary>
        internal const string DefaultFileName = ".compose.settings.json";

        /// <summary>
        /// The name of the root directory for all Compose artifacts.
        /// </summary>
        internal const string ArtifactRootDirectoryName = ".compose";

        /// <summary>
        /// The name of directory for all Compose artifacts.
        /// </summary>
        internal const string ArtifactDirectoryName = "compose";

        /// <summary>
        /// The combined path to the Compose artifacts directory.
        /// </summary>
        internal static readonly string ArtifactDirectoryPath = Path.Combine(ArtifactRootDirectoryName, ArtifactDirectoryName);

        /// <summary>
        /// The default configured parallel degree. Zero means auto.
        /// </summary>
        internal const int DefaultParallelDegree = 0;

        /// <summary>
        /// Default consecutive no-progress decisions allowed before autonomous transform resume is blocked.
        /// </summary>
        internal const int DefaultTransformNoProgressLimit = 3;

        /// <summary>
        /// Default per-iteration target pass ceiling before autonomous transform resume is blocked.
        /// </summary>
        internal const int DefaultTransformPassLimit = 50;

        /// <summary>
        /// The explicitly configured path to the JSON file that contains the target entries.
        /// </summary>
        private string targetCatalogPath;

        /// <summary>
        /// The path to the JSON file that contains the target entries.
        /// </summary>
        public string TargetCatalogPath
        {
            get => targetCatalogPath;
            init {
                if (!string.IsNullOrWhiteSpace(value)) {
                    targetCatalogPath = PathUtils.Normalize(value);
                    if (!PathUtils.IsAbsolute(targetCatalogPath)) {
                        throw new InvalidOperationException("Target catalog path must be an absolute path.");
                    }
                    if (!PathUtils.Exists(targetCatalogPath)) {
                        throw new InvalidOperationException(
                            $"Target catalog path `{targetCatalogPath}` does not exist.");
                    }
                }
            }
        }

        /// <summary>
        /// The resolved target entries.
        /// </summary>
        private TargetCatalog targetCatalog;

        /// <summary>
        /// The target entries.
        /// </summary>
        /// <remarks>
        /// If the path to a <c>.compose.targets.json</c> file is not specified, then the target
        /// entries will be loaded from the default file, located either in the current or a parent
        /// directory. If not found, a default entry is created from the workspace directory.
        /// </remarks>
        [JsonIgnore]
        public TargetCatalog TargetCatalog
        {
            get {
                return targetCatalog ??= LoadCurrentTargetCatalog();
            }
        }

        /// <summary>
        /// Whether the current target catalog was synthesized from workspace settings.
        /// </summary>
        internal bool UsesImplicitTarget
        {
            get => LoadCurrentTargetCatalog().IsImplicit;
        }

        /// <summary>
        /// Loads the current target catalog without reusing a cached catalog snapshot.
        /// </summary>
        internal TargetCatalog LoadCurrentTargetCatalog()
        {
            string path;
            if (!string.IsNullOrWhiteSpace(targetCatalogPath)) {
                path = targetCatalogPath;
                if (!File.Exists(path)) {
                    throw new FileNotFoundException($"Target catalog `{path}` was not found.", path);
                }
            }
            else {
                path = FileUtils.FindFileOrDirectoryInAncestors(
                    TargetCatalog.DefaultFileName,
                    WorkspaceDirectory);
            }
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) {
                return TargetCatalog.FromJson(FileUtils.ReadFile(path));
            }
            return new TargetCatalog {
                IsImplicit = true,
                Targets = [new TargetEntry {
                    LocalPath = WorkspaceDirectory,
                    Id = TargetCatalog.DefaultTargetId
                }]
            };
        }

        /// <summary>
        /// Optional data root for overriding where runtime state is stored.
        /// </summary>
        [JsonIgnore]
        public string DataRoot { get; set; }

        /// <summary>
        /// The resolved directory where the workspace is located.
        /// </summary>
        private string workspaceDirectory;

        /// <summary>
        /// The directory where the workspace is located.
        /// </summary>
        /// <remarks>
        /// If not specified, then the workspace directory is the current directory.
        /// </remarks>
        public string WorkspaceDirectory
        {
            get => workspaceDirectory ?? Directory.GetCurrentDirectory();
            init {
                if (!string.IsNullOrWhiteSpace(value)) {
                    workspaceDirectory = PathUtils.Normalize(value);
                    if (!PathUtils.IsAbsolute(workspaceDirectory)) {
                        throw new InvalidOperationException("Workspace directory must be an absolute path.");
                    }
                    if (!PathUtils.Exists(workspaceDirectory)) {
                        throw new InvalidOperationException($"Workspace directory `{workspaceDirectory}` does not exist.");
                    }
                }
            }
        }

        /// <summary>
        /// Optional Copilot host settings.
        /// </summary>
        /// <remarks>
        /// Loaded from the optional <c>copilot</c> block in <c>.compose.settings.json</c>.
        /// Null uses safe host defaults: custom instructions and config discovery disabled,
        /// and custom-agent discovery restricted to the local workspace.
        /// </remarks>
        [JsonIgnore]
        public CopilotHostSettings Copilot { get; set; }

        /// <summary>
        /// The selected language model id, or null to use Copilot auto model routing.
        /// </summary>
        [JsonIgnore]
        public string LanguageModel { get; set; }

        /// <summary>
        /// The selected reasoning effort level, or null for the default.
        /// </summary>
        [JsonIgnore]
        public ReasoningEffort? ReasoningEffort { get; set; }

        /// <summary>
        /// The maximum number of Compose operations to execute concurrently.
        /// Zero means auto.
        /// </summary>
        [JsonPropertyName("parallel_degree")]
        public int ParallelDegree { get; set; } = DefaultParallelDegree;

        /// <summary>
        /// Consecutive no-progress transform decisions allowed before autonomous resume is blocked.
        /// </summary>
        [JsonPropertyName("transform_no_progress_limit")]
        public int? TransformNoProgressLimit { get; set; }

        /// <summary>
        /// Per-run target pass ceiling used as a transform safety guard.
        /// </summary>
        [JsonPropertyName("transform_pass_limit")]
        public int? TransformPassLimit { get; set; }

        /// <summary>
        /// Loads settings from disk.
        /// </summary>
        public void Load()
        {
            try {
                var path = FileUtils.FindFileOrDirectoryInAncestors(DefaultFileName, WorkspaceDirectory);
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) {
                    var json = FileUtils.ReadFile(path);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("dataRoot", out var dataRoot)
                        || root.TryGetProperty("data_root", out dataRoot)) {
                        DataRoot = dataRoot.ValueKind == JsonValueKind.String
                            ? dataRoot.GetString()
                            : null;
                    }
                    if (root.TryGetProperty("language_model", out var model)) {
                        LanguageModel = model.GetString();
                    }
                    if (root.TryGetProperty("reasoning_effort", out var effort) &&
                        Enum.TryParse<ReasoningEffort>(effort.GetString(), true, out var parsedEffort)) {
                        ReasoningEffort = parsedEffort;
                    }
                    if (root.TryGetProperty("parallel_degree", out var parallelDegree)) {
                        if (parallelDegree.ValueKind == JsonValueKind.Number
                            && parallelDegree.TryGetInt32(out var parsedParallelDegree)
                            && parsedParallelDegree >= 0) {
                            ParallelDegree = parsedParallelDegree;
                        }
                        else if (parallelDegree.ValueKind == JsonValueKind.String
                            && int.TryParse(parallelDegree.GetString(), out parsedParallelDegree)
                            && parsedParallelDegree >= 0) {
                            ParallelDegree = parsedParallelDegree;
                        }
                    }
                    TransformNoProgressLimit = JsonUtils.ReadPositiveInt(root, "transform_no_progress_limit", "transformNoProgressLimit");
                    TransformPassLimit = JsonUtils.ReadPositiveInt(root, "transform_pass_limit", "transformPassLimit");
                    if (root.TryGetProperty("copilot", out var copilot)
                        && copilot.ValueKind == JsonValueKind.Object) {
                        Copilot = JsonSerializer.Deserialize<CopilotHostSettings>(
                            copilot.GetRawText(),
                            CopilotHostSettings.SerializerOptions);
                    }
                }
            }
            catch {
                // Silently ignore malformed files.
            }
        }

        /// <summary>
        /// Saves the current settings to disk.
        /// </summary>
        public void Save()
        {
            try {
                var dir = WorkspaceDirectory;
                if (string.IsNullOrWhiteSpace(dir)) return;
                var path = Path.Combine(dir, DefaultFileName);
                using var stream = File.Create(path);
                using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                if (DataRoot is not null) {
                    writer.WriteString("dataRoot", DataRoot);
                }
                if (LanguageModel is not null) {
                    writer.WriteString("language_model", LanguageModel);
                }
                if (ReasoningEffort is not null) {
                    writer.WriteString("reasoning_effort", ReasoningEffort.Value.ToString());
                }
                if (ParallelDegree != DefaultParallelDegree) {
                    writer.WriteNumber("parallel_degree", ParallelDegree);
                }
                if (TransformNoProgressLimit is not null) {
                    writer.WriteNumber("transform_no_progress_limit", TransformNoProgressLimit.Value);
                }
                if (TransformPassLimit is not null) {
                    writer.WriteNumber("transform_pass_limit", TransformPassLimit.Value);
                }
                if (Copilot is not null) {
                    writer.WritePropertyName("copilot");
                    JsonSerializer.Serialize(writer, Copilot, CopilotHostSettings.SerializerOptions);
                }
                writer.WriteEndObject();
            }
            catch {
                // Silently ignore write failures.
            }
        }

        /// <summary>
        /// Default JSON serialization options for settings parsing.
        /// </summary>
        internal static JsonSerializerOptions DefaultSerializerOptions { get; } = new() {
            PropertyNameCaseInsensitive = true,
            Converters = {
                new JsonUtils.FlexiblePropertyNameConverter<Settings>(),
            }
        };
    }
}
