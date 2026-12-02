////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      context.cs
//
//  Abstract:
//      Reusable Copilot context budgeting, packaging, and overflow handling.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Compose.Utils;

namespace Compose.Agents
{
    /// <summary>
    /// Current best-known context-window limits and usage measurements for a Copilot session.
    /// </summary>
    internal sealed record ContextMetricsSnapshot
    {
        /// <summary>
        /// Model identifier associated with the latest observation.
        /// </summary>
        public string ModelId { get; init; }
        /// <summary>
        /// Maximum prompt/input tokens advertised for the model.
        /// </summary>
        public int? PromptTokenLimit { get; init; }
        /// <summary>
        /// Maximum total context-window tokens advertised or observed.
        /// </summary>
        public int? ContextTokenLimit { get; init; }
        /// <summary>
        /// Current total tokens in the active session window.
        /// </summary>
        public int? CurrentTokens { get; init; }
        /// <summary>
        /// Current conversation-history token count.
        /// </summary>
        public int? ConversationTokens { get; init; }
        /// <summary>
        /// Current system-prompt token count.
        /// </summary>
        public int? SystemTokens { get; init; }
        /// <summary>
        /// Current tool-definition token count.
        /// </summary>
        public int? ToolDefinitionsTokens { get; init; }
        /// <summary>
        /// Output reserve and blocking-threshold buffer tokens, when known.
        /// </summary>
        public int? BufferTokens { get; init; }
        /// <summary>
        /// Current message count in the active session window.
        /// </summary>
        public int? MessagesLength { get; init; }
        /// <summary>
        /// Input tokens from the latest assistant API usage event.
        /// </summary>
        public int? LastInputTokens { get; init; }
        /// <summary>
        /// Output tokens from the latest assistant API usage event.
        /// </summary>
        public int? LastOutputTokens { get; init; }
        /// <summary>
        /// Current token usage divided by the best-known token limit.
        /// </summary>
        public double? UsageRatio { get; init; }
        /// <summary>
        /// Producer of the most recently accepted observation.
        /// </summary>
        public ContextObservationSource LatestObservationSource { get; init; } =
            ContextObservationSource.Unknown;
    }

    /// <summary>
    /// File attachment supplied to one Copilot message.
    /// </summary>
    /// <param name="Path">Absolute materialized file path.</param>
    /// <param name="DisplayName">Attachment name shown to the model.</param>
    internal sealed record ContextAttachment(string Path, string DisplayName);

    /// <summary>
    /// One complete context artifact materialized outside the inline prompt.
    /// </summary>
    /// <param name="Label">Human-readable context label.</param>
    /// <param name="Hash">SHA-256 content hash.</param>
    /// <param name="Path">Absolute materialized file path.</param>
    /// <param name="Content">Normalized complete content.</param>
    /// <param name="CharacterCount">Complete content character count.</param>
    /// <param name="LineCount">Complete content line count.</param>
    internal sealed record ContextArtifact(
        string Label,
        string Hash,
        string Path,
        string Content,
        int CharacterCount,
        int LineCount);

    /// <summary>
    /// Prompt text and optional complete context attachments for one Copilot call.
    /// </summary>
    /// <param name="Prompt">Inline prompt text.</param>
    /// <param name="Attachments">Files attached to the message.</param>
    /// <param name="Artifacts">Materialized complete context artifacts.</param>
    /// <param name="RequiresView">Whether the session must expose the built-in view tool.</param>
    internal sealed record ContextPackage(
        string Prompt,
        IReadOnlyList<ContextAttachment> Attachments,
        IReadOnlyList<ContextArtifact> Artifacts,
        bool RequiresView)
    {
        private const string CompleteReadInstruction =
            "If you inspect the attachment, continue reading until you have the context needed for a complete report.";

        /// <summary>
        /// Creates an inline-only context package.
        /// </summary>
        internal static ContextPackage Inline(string prompt) =>
            new(prompt ?? string.Empty, [], [], false);

        /// <summary>
        /// Materializes complete omitted context and appends its attachment reference to the prompt.
        /// </summary>
        internal static ContextPackage WithCompleteContext(
            string prompt,
            string completeContext,
            string contextLabel,
            string contextDirectory,
            string category,
            string filePrefix,
            bool mustRead,
            string attachmentInstruction = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(contextDirectory, nameof(contextDirectory));
            completeContext = StringUtils.NormalizeLineEndings(completeContext ?? string.Empty).Trim();
            if (completeContext.Length == 0) {
                return Inline(prompt);
            }
            contextLabel = contextLabel.TrimToNull() ?? "complete context";
            var relativeFileName = BuildContentAddressedFileName(
                category,
                filePrefix,
                completeContext,
                "md");
            var artifact = MaterializeArtifact(
                contextDirectory,
                relativeFileName,
                contextLabel,
                completeContext,
                appendFinalNewLine: true);
            var displayName = Path.GetFileName(artifact.Path);
            var reference = BuildReadReference(
                artifact: artifact,
                contextName: contextLabel,
                mustRead: mustRead,
                attachmentInstruction: attachmentInstruction);
            return new ContextPackage(
                string.IsNullOrWhiteSpace(prompt)
                    ? reference
                    : $"{prompt.TrimEnd()}\n\n{reference}",
                [new ContextAttachment(artifact.Path, displayName)],
                [artifact],
                true);
        }

        /// <summary>
        /// Builds a stable content-addressed context artifact name.
        /// </summary>
        internal static string BuildContentAddressedFileName(
            string category,
            string prefix,
            string content,
            string extension)
        {
            var normalizedCategory = StringUtils.ToKebabCase(category).TrimToNull() ?? "context";
            var normalizedPrefix = StringUtils.ToKebabCase(prefix).TrimToNull() ?? "context";
            var normalizedExtension = (extension.TrimToNull() ?? "txt").TrimStart('.');
            var normalizedContent = StringUtils.NormalizeLineEndings(content ?? string.Empty).Trim();
            var hash = HashUtils.GetSha256Hex(normalizedContent);
            return Path.Combine(
                normalizedCategory,
                $"{normalizedPrefix}-{hash[..16]}.{normalizedExtension}");
        }

        /// <summary>
        /// Safely writes one complete context artifact under the transform context directory.
        /// </summary>
        internal static ContextArtifact MaterializeArtifact(
            string contextDirectory,
            string relativeFileName,
            string label,
            string content,
            bool appendFinalNewLine)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(contextDirectory, nameof(contextDirectory));
            ArgumentException.ThrowIfNullOrWhiteSpace(relativeFileName, nameof(relativeFileName));
            var root = Path.GetFullPath(contextDirectory);
            var path = Path.GetFullPath(Path.Combine(root, relativeFileName));
            if (!PathUtils.IsUnderDirectory(path, root)) {
                throw new InvalidDataException("Copilot context artifact escaped its transform context directory.");
            }
            content = StringUtils.NormalizeLineEndings(content ?? string.Empty).Trim();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            FileUtils.WriteFileAtomic(path, appendFinalNewLine ? content + "\n" : content);
            return new ContextArtifact(
                label.TrimToNull() ?? "Prompt context",
                HashUtils.GetSha256Hex(content),
                path,
                content,
                content.Length,
                content.Count(ch => ch == '\n') + 1);
        }

        /// <summary>
        /// Builds the model instruction that references one complete context artifact.
        /// </summary>
        internal static string BuildReadReference(
            ContextArtifact artifact,
            string contextName,
            bool mustRead = false,
            string attachmentInstruction = null)
        {
            ArgumentNullException.ThrowIfNull(artifact, nameof(artifact));
            var normalizedContextName = contextName.TrimToNull() ?? artifact.Label ?? "prompt context";
            var customInstruction = attachmentInstruction.TrimToNull();
            return $"""
                {(mustRead
                    ? $"Read the complete {normalizedContextName}:"
                    : $"Read the complete {normalizedContextName} when the inline context is insufficient:")}
                `{artifact.Path}`

                {customInstruction}
                {CompleteReadInstruction}
                """.TrimEnd();
        }
    }

    /// <summary>
    /// Conservative prompt capacity derived from model and live session metrics.
    /// </summary>
    internal sealed record ContextBudget
    {
        /// <summary>
        /// Best-known model prompt-token limit.
        /// </summary>
        public int? PromptTokenLimit { get; init; }
        /// <summary>
        /// Tokens already held by the session.
        /// </summary>
        public int CurrentTokens { get; init; }
        /// <summary>
        /// Tokens reserved by the runtime for output and threshold buffering.
        /// </summary>
        public int BufferTokens { get; init; }
        /// <summary>
        /// Best-known remaining prompt capacity.
        /// </summary>
        public int? AvailableTokens => PromptTokenLimit is int limit
            ? Math.Max(0, limit - CurrentTokens - BufferTokens)
            : null;

        /// <summary>
        /// Creates a capacity projection from current metrics.
        /// </summary>
        internal static ContextBudget Create(ContextMetricsSnapshot metrics) =>
            new() {
                PromptTokenLimit = metrics?.PromptTokenLimit ?? metrics?.ContextTokenLimit,
                CurrentTokens = Math.Max(0, metrics?.CurrentTokens ?? 0),
                BufferTokens = Math.Max(0, metrics?.BufferTokens ?? 0)
            };

        /// <summary>
        /// Returns whether a tokenizer-independent UTF-8 upper bound fits available prompt capacity.
        /// </summary>
        internal bool FitsConservatively(string content) =>
            AvailableTokens is not int available
            || Encoding.UTF8.GetByteCount(content ?? string.Empty) <= available;
    }

    /// <summary>
    /// Reports that a Copilot session exceeded its advertised context limit.
    /// </summary>
    internal sealed class ContextLimitExceededException : Exception
    {
        /// <summary>
        /// Creates a structured context-limit failure.
        /// </summary>
        internal ContextLimitExceededException(int currentTokens, int tokenLimit)
            : base($"Copilot session context used {currentTokens} tokens and exceeded its {tokenLimit}-token limit.")
        {
            CurrentTokens = currentTokens;
            TokenLimit = tokenLimit;
        }

        /// <summary>
        /// Observed session token usage.
        /// </summary>
        internal int CurrentTokens { get; }
        /// <summary>
        /// Advertised session token limit.
        /// </summary>
        internal int TokenLimit { get; }
    }

    /// <summary>
    /// Producers of context-window limit and usage observations.
    /// </summary>
    internal enum ContextObservationSource
    {
        /// <summary>
        /// An assistant usage event supplied the observation.
        /// </summary>
        Assistant,
        /// <summary>
        /// Static model metadata supplied the observation.
        /// </summary>
        Model,
        /// <summary>
        /// A session health event supplied the observation.
        /// </summary>
        Session,
        /// <summary>
        /// No recognized observation has been accepted.
        /// </summary>
        Unknown
    }

    /// <summary>
    /// Collects context-window limits and usage measurements for one agent run.
    /// </summary>
    internal sealed class ContextMetricsTracker
    {
        /// <summary>
        /// Model identifier associated with the tracked session.
        /// </summary>
        private string modelId;
        /// <summary>
        /// Best-known prompt token limit for the model.
        /// </summary>
        private int? promptTokenLimit;

        /// <summary>
        /// Best-known total context-window token limit.
        /// </summary>
        private int? contextTokenLimit;
        /// <summary>
        /// Latest measured total token usage.
        /// </summary>
        private int? currentTokens;
        /// <summary>
        /// Latest measured conversation token usage.
        /// </summary>
        private int? conversationTokens;
        /// <summary>
        /// Latest measured system-prompt token usage.
        /// </summary>
        private int? systemTokens;
        /// <summary>
        /// Latest measured tool-definition token usage.
        /// </summary>
        private int? toolDefinitionsTokens;
        /// <summary>
        /// Latest measured runtime buffer reservation.
        /// </summary>
        private int? bufferTokens;
        /// <summary>
        /// Latest measured message count.
        /// </summary>
        private int? messagesLength;
        /// <summary>
        /// Input tokens reported by the latest assistant call.
        /// </summary>
        private int? lastInputTokens;
        /// <summary>
        /// Output tokens reported by the latest assistant call.
        /// </summary>
        private int? lastOutputTokens;
        /// <summary>
        /// Producer of the most recently accepted observation.
        /// </summary>
        private ContextObservationSource latestObservationSource = ContextObservationSource.Unknown;

        /// <summary>
        /// Creates a metrics tracker seeded from a resolved model descriptor.
        /// </summary>
        internal static ContextMetricsTracker Create(string model, IEnumerable<ModelDescriptor> models)
        {
            var tracker = new ContextMetricsTracker();
            tracker.Seed(model, models);
            return tracker;
        }

        /// <summary>
        /// Updates the tracker from static model metadata.
        /// </summary>
        internal void Seed(string model, IEnumerable<ModelDescriptor> models)
        {
            modelId = model?.Trim();
            foreach (var descriptor in models ?? []) {
                if (!string.Equals(descriptor?.Id, modelId, StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                promptTokenLimit ??= descriptor.MaxPromptTokens;
                contextTokenLimit ??= descriptor.MaxContextWindowTokens;
                latestObservationSource = ContextObservationSource.Model;
                break;
            }
        }

        /// <summary>
        /// Updates the tracker from a content-safe SDK event projection.
        /// </summary>
        internal void Observe(CopilotSessionEventRecord evt)
        {
            if (evt?.Attributes is null) {
                return;
            }
            if (string.Equals(evt.Kind, CopilotSessionEventKinds.Session.Health, StringComparison.Ordinal)
                && string.Equals(evt.Status, "usage", StringComparison.OrdinalIgnoreCase)) {
                currentTokens = GetInt(evt.Attributes, "currentTokens") ?? currentTokens;
                conversationTokens = GetInt(evt.Attributes, "conversationTokens") ?? conversationTokens;
                systemTokens = GetInt(evt.Attributes, "systemTokens") ?? systemTokens;
                toolDefinitionsTokens = GetInt(evt.Attributes, "toolDefinitionsTokens") ?? toolDefinitionsTokens;
                bufferTokens = GetInt(evt.Attributes, "bufferTokens") ?? bufferTokens;
                contextTokenLimit = GetInt(evt.Attributes, "tokenLimit") ?? contextTokenLimit;
                messagesLength = GetInt(evt.Attributes, "messagesLength") ?? messagesLength;
                latestObservationSource = ContextObservationSource.Session;
                return;
            }
            if (string.Equals(evt.Kind, CopilotSessionEventKinds.Assistant.Usage, StringComparison.Ordinal)
                && string.Equals(evt.Status, "usage", StringComparison.OrdinalIgnoreCase)) {
                modelId = GetString(evt.Attributes, "model") ?? modelId;
                lastInputTokens = GetInt(evt.Attributes, "inputTokens") ?? lastInputTokens;
                lastOutputTokens = GetInt(evt.Attributes, "outputTokens") ?? lastOutputTokens;
                latestObservationSource = ContextObservationSource.Assistant;
            }
        }

        /// <summary>
        /// Updates the tracker from an explicit SDK context metadata query.
        /// </summary>
        internal void ObserveContext(
            string model,
            int? promptLimit,
            int? totalTokens,
            int? conversationTokenCount,
            int? systemTokenCount,
            int? toolTokenCount,
            int? bufferTokenCount)
        {
            modelId = model.TrimToNull() ?? modelId;
            promptTokenLimit = promptLimit ?? promptTokenLimit;
            currentTokens = totalTokens ?? currentTokens;
            conversationTokens = conversationTokenCount ?? conversationTokens;
            systemTokens = systemTokenCount ?? systemTokens;
            toolDefinitionsTokens = toolTokenCount ?? toolDefinitionsTokens;
            bufferTokens = bufferTokenCount ?? bufferTokens;
            latestObservationSource = ContextObservationSource.Session;
        }

        /// <summary>
        /// Returns a structured overflow when observed usage exceeds the current session limit.
        /// </summary>
        internal ContextLimitExceededException GetLimitExceededException()
        {
            var limit = contextTokenLimit ?? promptTokenLimit;
            return currentTokens is int current
                && limit is int maximum
                && current > maximum
                    ? new ContextLimitExceededException(current, maximum)
                    : null;
        }

        /// <summary>
        /// Creates an immutable snapshot of the collected context metrics.
        /// </summary>
        internal ContextMetricsSnapshot Snapshot()
        {
            var limit = contextTokenLimit ?? promptTokenLimit;
            return new ContextMetricsSnapshot {
                ModelId = modelId,
                PromptTokenLimit = promptTokenLimit,
                ContextTokenLimit = contextTokenLimit,
                CurrentTokens = currentTokens,
                ConversationTokens = conversationTokens,
                SystemTokens = systemTokens,
                ToolDefinitionsTokens = toolDefinitionsTokens,
                BufferTokens = bufferTokens,
                MessagesLength = messagesLength,
                LastInputTokens = lastInputTokens,
                LastOutputTokens = lastOutputTokens,
                UsageRatio = currentTokens is > 0 && limit is > 0
                    ? currentTokens.Value / (double)limit.Value
                    : null,
                LatestObservationSource = latestObservationSource
            };
        }

        /// <summary>
        /// Reads an integer-valued attribute when present.
        /// </summary>
        private static int? GetInt(IReadOnlyDictionary<string, object> attributes, string key)
        {
            if (!attributes.TryGetValue(key, out var value) || value is null) {
                return null;
            }
            return value switch {
                int i => i,
                long l when l <= int.MaxValue && l >= int.MinValue => (int)l,
                double d when d <= int.MaxValue && d >= int.MinValue => (int)Math.Round(d),
                float f when f <= int.MaxValue && f >= int.MinValue => (int)Math.Round(f),
                decimal m when m <= int.MaxValue && m >= int.MinValue => (int)Math.Round(m),
                string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null
            };
        }

        /// <summary>
        /// Reads a string-valued attribute when present.
        /// </summary>
        private static string GetString(IReadOnlyDictionary<string, object> attributes, string key) =>
            attributes.TryGetValue(key, out var value) ? value?.ToString()?.Trim() : null;
    }
}
