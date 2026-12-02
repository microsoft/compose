////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_evidence.cs
//
//  Abstract:
//      Dashboard-specific lazy validation output previews.
//

using System;
using System.IO;
using System.Linq;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Lazily loaded bounded validation output preview.
    /// </summary>
    internal sealed record TransformDashboardValidationOutputPreview
    {
        public string Operation { get; init; } = "evidence.validation-output";
        public string TransformId { get; init; }
        public string TransformName { get; init; }
        public long LastEventSequence { get; init; }
        public string TargetId { get; init; }
        public string ValidationId { get; init; }
        public string Output { get; init; }
        public bool Truncated { get; init; }
    }

    /// <summary>
    /// Dashboard validation output read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Loads a bounded output tail for one current validation result.
        /// </summary>
        internal TransformDashboardValidationOutputPreview GetTransformDashboardValidationOutputPreview(
            string idOrName,
            string targetId,
            string validationId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentException.ThrowIfNullOrWhiteSpace(validationId, nameof(validationId));
            return ReadTransformSnapshot(idOrName, (transform, database) => {
                var target = transform.GetTarget(targetId)
                    ?? throw new FileNotFoundException(
                        $"Target `{targetId}` was not found in transform `{transform.Name}`.");
                var validation = transform.LoadTransformContract()?.Validations?
                    .FirstOrDefault(candidate => string.Equals(
                        candidate.Id,
                        validationId,
                        StringComparison.OrdinalIgnoreCase));
                var snapshot = database.LoadEvidenceValidationSnapshot(
                    transform,
                    target.Id,
                    validationId);
                var result = validation is null
                    ? snapshot.ValidationResults?.LastOrDefault(candidate =>
                        string.Equals(
                            candidate.ValidationId,
                            validationId,
                            StringComparison.OrdinalIgnoreCase))
                    : FindCurrentValidationResult(snapshot, validation);
                var outputPath = result?.OutputPath.TrimToNull() is { } persistedOutputPath
                    ? ResolveValidationOutputPath(transform, persistedOutputPath)
                    : null;
                return CreateDashboardValidationOutputPreview(
                    transform,
                    database.LoadLastEventSequence(transform.Id),
                    target.Id,
                    validationId,
                    outputPath,
                    result?.Output);
            });
        }

        /// <summary>
        /// Loads complete text from one validated output file beneath transform storage.
        /// </summary>
        internal TransformDashboardContentArtifactText GetTransformDashboardValidationOutputText(
            string idOrName,
            string path)
        {
            return ReadTransformSnapshot(idOrName, (transform, _) => {
                var outputPath = ResolveValidationOutputPath(transform, path);
                var relativePath = PathUtils.NormalizePathToUnixStyle(
                    Path.GetRelativePath(transform.StateDirectory, outputPath));
                var content = StringUtils.NormalizeLineEndings(
                    FileUtils.ReadFile(outputPath, utf8Strict: true));
                return new TransformDashboardContentArtifactText(
                    relativePath,
                    content);
            });
        }

        /// <summary>
        /// Creates one bounded validation output preview from inline text or a validated path.
        /// </summary>
        private static TransformDashboardValidationOutputPreview
            CreateDashboardValidationOutputPreview(
                Transform transform,
                long lastEventSequence,
                string targetId,
                string validationId,
                string outputPath,
                string inlineOutput = null)
        {
            string output = null;
            var truncated = false;
            if (inlineOutput.TrimToNull() is { } capturedOutput) {
                output = TransformValidationOutputPolicy.CreatePreview(
                    capturedOutput,
                    out truncated);
            }
            else if (outputPath is not null) {
                output = TransformValidationOutputPolicy.ReadPreview(
                    outputPath,
                    out truncated);
            }
            return new TransformDashboardValidationOutputPreview {
                TransformId = transform.Id,
                TransformName = transform.Name,
                LastEventSequence = lastEventSequence,
                TargetId = targetId,
                ValidationId = validationId,
                Output = output,
                Truncated = truncated
            };
        }
    }
}
