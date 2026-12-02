////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_evidence_signatures.cs
//
//  Abstract:
//      Deterministic evidence signatures for transform target-group evidence.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Compose.ChangeAnalysis;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Canonical source channels used by evidence signatures.
    /// </summary>
    internal static class EvidenceSignatureSources
    {
        /// <summary>
        /// Missing or unavailable evidence source.
        /// </summary>
        internal const string EvidenceGap = "evidence-gap";
        /// <summary>
        /// Pattern-instance evidence source.
        /// </summary>
        internal const string PatternEvidence = ChangePatternEvidenceVocabulary.Kind;
        /// <summary>
        /// Target decision outcome source.
        /// </summary>
        internal const string DecisionOutcome = TransformEvidenceObservationKinds.DecisionOutcome;
    }

    /// <summary>
    /// Confidence levels shared by multiple evidence signature recognizers.
    /// </summary>
    internal static class EvidenceSignatureConfidence
    {
        /// <summary>
        /// Broad framework-independent recognition.
        /// </summary>
        internal const string Generic = "generic";
        /// <summary>
        /// Specialized recognizer matched the evidence.
        /// </summary>
        internal const string Recognized = "recognized";
    }

    /// <summary>
    /// Canonical failure categories shared by multiple evidence signature recognizers.
    /// </summary>
    internal static class EvidenceSignatureCategories
    {
        /// <summary>
        /// A test or assertion reported a failure.
        /// </summary>
        internal const string TestFailure = "test-failure";
        /// <summary>
        /// A package, module, or workload could not be resolved or installed.
        /// </summary>
        internal const string DependencyFailure = "dependency-failure";
        /// <summary>
        /// A build system or build step failed outside of compilation diagnostics.
        /// </summary>
        internal const string BuildError = "build-error";
        /// <summary>
        /// A compiler reported a diagnostic that stopped compilation.
        /// </summary>
        internal const string CompileError = "compile-error";
        /// <summary>
        /// Execution failed at run time, such as an exception, panic, or sanitizer report.
        /// </summary>
        internal const string RuntimeError = "runtime-error";
        /// <summary>
        /// A linter or analyzer reported an issue.
        /// </summary>
        internal const string LintFailure = "lint-failure";
    }

    /// <summary>
    /// Deterministic signature for evidence shared by a target-group evidence cluster.
    /// </summary>
    internal sealed record EvidenceSignature
    {
        /// <summary>
        /// Evidence source that produced the signature.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Recognizer that classified the evidence.
        /// </summary>
        public string Recognizer { get; init; }

        /// <summary>
        /// Confidence level for the classification.
        /// </summary>
        public string Confidence { get; init; }

        /// <summary>
        /// Broad category used to group related failure forms.
        /// </summary>
        public string Category { get; init; }

        /// <summary>
        /// Stable reason code within the category.
        /// </summary>
        public string ReasonCode { get; init; }

        /// <summary>
        /// Normalized command family associated with the evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string CommandKey { get; init; }

        /// <summary>
        /// Validation identifier associated with the evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ValidationId { get; init; }

        /// <summary>
        /// Process exit code, when validation evidence includes one.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ExitCode { get; init; }

        /// <summary>
        /// Short normalized output sample that represents the evidence.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string NormalizedOutputSample { get; init; }

        /// <summary>
        /// Recognizer-owned human display title for this signature. Canonical identity still comes from ReasonCode.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DisplayTitle { get; init; }

        /// <summary>
        /// Recognizer-owned human display summary used for deterministic rollups. Canonical identity still comes from ReasonCode.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DisplaySummary { get; init; }

        /// <summary>
        /// Recognizer-owned human display reason for this signature. Canonical identity still comes from ReasonCode.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DisplayReason { get; init; }

        /// <summary>
        /// Relative or basename-only file hints extracted from evidence.
        /// </summary>
        public IReadOnlyList<string> PathHints { get; init; } = [];

        /// <summary>
        /// Symbol-like tokens extracted from evidence.
        /// </summary>
        public IReadOnlyList<string> SymbolHints { get; init; } = [];

        /// <summary>
        /// Stable hash used as the compact identity of the signature.
        /// </summary>
        public string Fingerprint { get; init; }

        /// <summary>
        /// True when the signature is intentionally broad and should not outrank more specific evidence.
        /// </summary>
        [JsonIgnore]
        public bool IsLowSpecificity { get; init; }
    }

    /// <summary>
    /// Evidence used to derive a deterministic evidence signature.
    /// </summary>
    internal sealed record EvidenceSignatureEvidence
    {
        /// <summary>
        /// Target-group evidence kind that is being classified.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Source channel for the evidence.
        /// </summary>
        public string Source { get; init; }

        /// <summary>
        /// Validation identifier associated with the evidence.
        /// </summary>
        public string ValidationId { get; init; }

        /// <summary>
        /// Validation status associated with the evidence.
        /// </summary>
        public string ValidationStatus { get; init; }

        /// <summary>
        /// Command line that produced the evidence, when known.
        /// </summary>
        public string Command { get; init; }

        /// <summary>
        /// Process exit code, when known.
        /// </summary>
        public int? ExitCode { get; init; }

        /// <summary>
        /// Representative output lines from validation results.
        /// </summary>
        public IReadOnlyList<string> OutputSamples { get; init; } = [];

        /// <summary>
        /// Representative explanation lines from decision or target-group evidence.
        /// </summary>
        public IReadOnlyList<string> ReasonSamples { get; init; } = [];

        /// <summary>
        /// Files associated with the affected targets.
        /// </summary>
        public IReadOnlyList<string> RepresentativeFiles { get; init; } = [];

        /// <summary>
        /// Target identifiers to remove from normalized text.
        /// </summary>
        public IReadOnlyList<string> TargetIds { get; init; } = [];
    }

    /// <summary>
    /// Recognizes high-confidence reusable evidence formats.
    /// </summary>
    internal interface IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Attempts to classify evidence into a reusable evidence signature.
        /// </summary>
        bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature);
    }

    /// <summary>
    /// Recognizes common assertion failure forms across test frameworks.
    /// </summary>
    internal sealed class GenericAssertionRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "generic-assertion";
        /// <summary>
        /// Reason code for an expected-versus-actual assertion mismatch.
        /// </summary>
        private const string AssertionDiffReason = "assertion-diff";

        /// <summary>
        /// Recognizes assertion-style mismatches without depending on a specific test framework.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            if (text.Contains("assertion", StringComparison.Ordinal)
                || text.Contains("assert.", StringComparison.Ordinal)
                || (text.Contains("expected", StringComparison.Ordinal) && text.Contains("actual", StringComparison.Ordinal))
                || (text.Contains("expected", StringComparison.Ordinal) && text.Contains("but got", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Generic, EvidenceSignatureCategories.TestFailure, AssertionDiffReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes common environment and infrastructure failures.
    /// </summary>
    internal sealed class GenericEnvironmentRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "generic-environment";
        /// <summary>
        /// Category for host, tooling, and infrastructure failures owned by this recognizer.
        /// </summary>
        private const string EnvironmentFailureCategory = "environment-failure";
        /// <summary>
        /// Reason code for evidence reporting an elapsed time limit.
        /// </summary>
        private const string TimeoutReason = "timeout";
        /// <summary>
        /// Reason code for evidence reporting an aborted operation.
        /// </summary>
        private const string CancelledReason = "cancelled";
        /// <summary>
        /// Reason code for evidence reporting insufficient access rights.
        /// </summary>
        private const string PermissionDeniedReason = "permission-denied";
        /// <summary>
        /// Reason code for a missing executable or input file.
        /// </summary>
        private const string MissingCommandOrFileReason = "missing-command-or-file";
        /// <summary>
        /// Reason code for a failed package restore or install step.
        /// </summary>
        private const string RestoreOrInstallFailedReason = "restore-or-install-failed";

        /// <summary>
        /// Recognizes cross-tool environment and dependency setup failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            if (text.Length == 0) return false;
            if (text.Contains("timed out", StringComparison.Ordinal) || text.Contains("timeout", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Generic, EnvironmentFailureCategory, TimeoutReason);
                return true;
            }
            if (text.Contains("cancelled", StringComparison.Ordinal) || text.Contains("canceled", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Generic, EnvironmentFailureCategory, CancelledReason);
                return true;
            }
            if (text.Contains("permission denied", StringComparison.Ordinal) || text.Contains("access is denied", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Generic, EnvironmentFailureCategory, PermissionDeniedReason);
                return true;
            }
            if (text.Contains("command not found", StringComparison.Ordinal)
                || text.Contains("no such file or directory", StringComparison.Ordinal)
                || text.Contains("executable file not found", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Generic, EnvironmentFailureCategory, MissingCommandOrFileReason);
                return true;
            }
            if (text.Contains("restore failed", StringComparison.Ordinal)
                || text.Contains("package restore failed", StringComparison.Ordinal)
                || text.Contains("unable to find package", StringComparison.Ordinal)
                || text.Contains("failed to install", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Generic, EvidenceSignatureCategories.DependencyFailure, RestoreOrInstallFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable pipeline log issue markers.
    /// </summary>
    internal sealed class AdoLogRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "ado-log";
        /// <summary>
        /// Category for CI pipeline failures owned by this recognizer.
        /// </summary>
        private const string PipelineErrorCategory = "pipeline-error";
        /// <summary>
        /// Reason code for an Azure DevOps error log marker.
        /// </summary>
        private const string AdoLogErrorReason = "ado-log-error";

        /// <summary>
        /// Recognizes Azure DevOps error markers.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            if (text.Contains("##[error]", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, PipelineErrorCategory, AdoLogErrorReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes Tree-sitter parser failure output.
    /// </summary>
    internal sealed class ParserFailureRecognizer : IEvidenceSignatureRecognizer
    {
        private const string RecognizerId = "tree-sitter-parser";
        private const string ParserFailureCategory = "parser-failure";
        private const string ParserOutputFailedReason = "parser-output-failed";

        /// <summary>
        /// Recognizes parser failures reported by Tree-sitter commands.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            if (!text.Contains("tree-sitter", StringComparison.Ordinal)
                && !text.Contains("parse error", StringComparison.Ordinal)) {
                return false;
            }
            signature = EvidenceSignatureBuilder.CreateSignature(
                evidence,
                context,
                RecognizerId,
                EvidenceSignatureConfidence.Recognized,
                ParserFailureCategory,
                ParserOutputFailedReason);
            return true;
        }
    }

    /// <summary>
    /// Recognizes stable Bazel build and test failure output.
    /// </summary>
    internal sealed class BazelRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "bazel";
        /// <summary>
        /// Prefix shared by the reason codes emitted by this recognizer.
        /// </summary>
        private const string ReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Reason code for a failed Bazel analysis phase.
        /// </summary>
        private const string AnalysisFailedReason = ReasonPrefix + "analysis-failed";
        /// <summary>
        /// Reason code for an unresolved Bazel package or target label.
        /// </summary>
        private const string MissingPackageOrTargetReason = ReasonPrefix + "missing-package-or-target";
        /// <summary>
        /// Reason code for a failed Bazel build action.
        /// </summary>
        private const string ActionFailedReason = ReasonPrefix + "action-failed";
        /// <summary>
        /// Reason code for a failed Bazel test.
        /// </summary>
        private const string TestFailedReason = ReasonPrefix + "test-failed";

        /// <summary>
        /// Recognizes Bazel analysis, action, and test failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            var looksLikeBazel = command == "bazel"
                || command.StartsWith("bazel ", StringComparison.Ordinal)
                || text.Contains("bazel", StringComparison.Ordinal);
            if (!looksLikeBazel) return false;
            if (text.Contains("analysis of target", StringComparison.Ordinal) && text.Contains("failed", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, AnalysisFailedReason);
                return true;
            }
            if (text.Contains("no such package", StringComparison.Ordinal)
                || text.Contains("no such target", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, MissingPackageOrTargetReason);
                return true;
            }
            if (text.Contains("action failed", StringComparison.Ordinal)
                || text.Contains("failed to build", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, ActionFailedReason);
                return true;
            }
            if (text.Contains("test failed", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.TestFailure, TestFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable CMake and Ninja build-system output.
    /// </summary>
    internal sealed class CmakeNinjaRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "cmake-ninja";
        /// <summary>
        /// Reason code for a CMake configuration or generation error.
        /// </summary>
        private const string CmakeErrorReason = "cmake-error";
        /// <summary>
        /// Reason code for a Ninja run that stopped before completing.
        /// </summary>
        private const string NinjaBuildStoppedReason = "ninja-build-stopped";
        /// <summary>
        /// Reason code for a failed custom build command.
        /// </summary>
        private const string CustomCommandFailedReason = "custom-command-failed";

        /// <summary>
        /// Recognizes CMake configuration and Ninja execution failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            if (text.Contains("cmake error", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, CmakeErrorReason);
                return true;
            }
            if (text.Contains("ninja: build stopped", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, NinjaBuildStoppedReason);
                return true;
            }
            if ((command == "cmake" || command == "ninja")
                && text.Contains("failed custom command", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, CustomCommandFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes Compose test and expected-output failure text.
    /// </summary>
    internal sealed partial class ComposeTestRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "compose-test";
        /// <summary>
        /// Prefix for the reason-code family that carries observed XR mismatch codes.
        /// </summary>
        private const string XrCodeReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Reason code for an expected-output digest mismatch.
        /// </summary>
        private const string DigestMismatchReason = "digest-mismatch";
        /// <summary>
        /// Reason code for a broad Compose test failure with no specific signal.
        /// </summary>
        private const string TestFailedReason = "test-failed";
        /// <summary>
        /// Maximum number of XR codes to include in one display reason.
        /// </summary>
        private const int XrCodeDisplayLimit = 3;

        [GeneratedRegex(@"\bXR\d+\b", RegexOptions.IgnoreCase)]
        private static partial Regex XrCodeRegex();

        /// <summary>
        /// Recognizes Compose test failures and expected-output mismatches.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            var raw = context.RawText ?? string.Empty;
            var looksLikeComposeTest = command == "compose test"
                || text.Contains("compose test", StringComparison.Ordinal)
                || text.Contains("tests/compose", StringComparison.Ordinal)
                || text.Contains("digest", StringComparison.Ordinal);
            if (!looksLikeComposeTest) return false;
            var xrCodes = XrCodeRegex()
                .Matches(raw)
                .Select(match => match.Value.ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
                .Take(XrCodeDisplayLimit)
                .ToList();
            if (xrCodes.Count > 0) {
                var displayReason = string.Join(" + ", xrCodes);
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.TestFailure,
                    $"{XrCodeReasonPrefix}{string.Join("+", xrCodes).ToLowerInvariant()}",
                    displaySummary: "Compose test XR mismatch codes",
                    displayReason: displayReason);
                return true;
            }
            if (text.Contains("digest", StringComparison.Ordinal) && text.Contains("mismatch", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.TestFailure,
                    DigestMismatchReason,
                    displaySummary: "Compose expected-output mismatches",
                    displayReason: "digest mismatch",
                    isLowSpecificity: true);
                return true;
            }
            if (text.Contains("test", StringComparison.Ordinal) && text.Contains("fail", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.TestFailure,
                    TestFailedReason,
                    displaySummary: "Compose broad test failures",
                    displayReason: "broad test failure signature",
                    isLowSpecificity: true);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable .NET ecosystem output formats.
    /// </summary>
    internal sealed partial class DotnetRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "dotnet";
        /// <summary>
        /// Prefix for the reason-code family that carries .NET SDK and compiler diagnostic ids.
        /// </summary>
        private const string DotnetReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Prefix for the reason-code family that carries analyzer diagnostic ids.
        /// </summary>
        private const string AnalyzerReasonPrefix = DotnetReasonPrefix + "analyzer-";
        /// <summary>
        /// Prefix for the reason-code family that carries .NET test framework failure types.
        /// </summary>
        private const string TestReasonPrefix = DotnetReasonPrefix + "test-";
        /// <summary>
        /// Prefix for the reason-code family that carries unhandled exception types.
        /// </summary>
        private const string ExceptionReasonPrefix = DotnetReasonPrefix + "exception-";
        /// <summary>
        /// Prefix for the reason-code family that carries MSBuild diagnostic ids.
        /// </summary>
        private const string MsbuildReasonPrefix = "msbuild-";
        /// <summary>
        /// Prefix for the reason-code family that carries NuGet diagnostic ids.
        /// </summary>
        private const string NugetReasonPrefix = "nuget-";
        /// <summary>
        /// Reason code for a NuGet package that could not be located.
        /// </summary>
        private const string NugetPackageNotFoundReason = NugetReasonPrefix + "package-not-found";
        /// <summary>
        /// Reason code for a target framework the installed SDK cannot build.
        /// </summary>
        private const string TargetFrameworkUnsupportedReason = DotnetReasonPrefix + "target-framework-unsupported";
        /// <summary>
        /// Reason code for a missing or unrestored .NET workload.
        /// </summary>
        private const string WorkloadMissingReason = DotnetReasonPrefix + "workload-missing";

        [GeneratedRegex(@"\b(?:error|warning)\s+((?:CA|IDE|RS)\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex AnalyzerDiagnosticRegex();

        [GeneratedRegex(@"\b(?:error|warning)\s+(CS\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex CsErrorRegex();

        [GeneratedRegex(@"\b(MSB\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex MsbuildErrorRegex();

        [GeneratedRegex(@"\b(NU\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex NugetErrorRegex();

        [GeneratedRegex(@"\b(NETSDK\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex NetSdkErrorRegex();

        [GeneratedRegex(@"(?:Unhandled exception(?:\.|:)?\s+|System\.)?(System\.[A-Za-z0-9_.]+Exception)\b", RegexOptions.IgnoreCase)]
        private static partial Regex DotnetExceptionRegex();

        [GeneratedRegex(@"\b(?:Xunit\.Sdk\.[A-Za-z0-9_.]+Exception|NUnit\.Framework\.[A-Za-z0-9_.]+Exception|AssertFailedException)\b", RegexOptions.IgnoreCase)]
        private static partial Regex DotnetTestFrameworkFailureRegex();

        /// <summary>
        /// Recognizes C#, MSBuild, NuGet, SDK, analyzer, workload, runtime, and test diagnostics.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            var cs = CsErrorRegex().Match(raw);
            if (cs.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.CompileError,
                    $"{DotnetReasonPrefix}{cs.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            var netSdk = NetSdkErrorRegex().Match(raw);
            if (netSdk.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.BuildError,
                    $"{DotnetReasonPrefix}{netSdk.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            var analyzer = AnalyzerDiagnosticRegex().Match(raw);
            if (analyzer.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.LintFailure,
                    $"{AnalyzerReasonPrefix}{analyzer.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            var msbuild = MsbuildErrorRegex().Match(raw);
            if (msbuild.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.BuildError,
                    $"{MsbuildReasonPrefix}{msbuild.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            var nuget = NugetErrorRegex().Match(raw);
            if (nuget.Success || text.Contains("unable to find package", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(
                    evidence,
                    context,
                    RecognizerId,
                    EvidenceSignatureConfidence.Recognized,
                    EvidenceSignatureCategories.DependencyFailure,
                    nuget.Success ? $"{NugetReasonPrefix}{nuget.Groups[1].Value.ToLowerInvariant()}" : NugetPackageNotFoundReason);
                return true;
            }
            if (text.Contains("current .net sdk does not support targeting", StringComparison.Ordinal)
                || text.Contains("the current .net sdk does not support", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, TargetFrameworkUnsupportedReason);
                return true;
            }
            if ((text.Contains("workload", StringComparison.Ordinal) && text.Contains("not installed", StringComparison.Ordinal))
                || text.Contains("workload restore", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.DependencyFailure, WorkloadMissingReason);
                return true;
            }
            var testFailure = DotnetTestFrameworkFailureRegex().Match(raw);
            if (testFailure.Success) {
                var frameworkFailure = testFailure.Value
                    .ToLowerInvariant()
                    .Replace(".", "-", StringComparison.Ordinal);
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.TestFailure, $"{TestReasonPrefix}{frameworkFailure}");
                return true;
            }
            var exception = DotnetExceptionRegex().Match(raw);
            if (text.Contains("unhandled exception", StringComparison.Ordinal) && exception.Success) {
                var exceptionName = exception.Groups[1].Value
                    .Split('.', StringSplitOptions.RemoveEmptyEntries)
                    .Last()
                    .ToLowerInvariant();
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.RuntimeError, $"{ExceptionReasonPrefix}{exceptionName}");
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable Go ecosystem failure output.
    /// </summary>
    internal sealed partial class GoRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "go";
        /// <summary>
        /// Prefix shared by the reason codes emitted by this recognizer.
        /// </summary>
        private const string ReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Reason code for a reference to an undeclared Go symbol.
        /// </summary>
        private const string UndefinedSymbolReason = ReasonPrefix + "undefined-symbol";
        /// <summary>
        /// Reason code for a Go package that no module provides.
        /// </summary>
        private const string PackageNotFoundReason = ReasonPrefix + "package-not-found";
        /// <summary>
        /// Reason code for a Go runtime panic.
        /// </summary>
        private const string PanicReason = ReasonPrefix + "panic";
        /// <summary>
        /// Reason code for a failed Go test.
        /// </summary>
        private const string TestFailedReason = ReasonPrefix + "test-failed";

        [GeneratedRegex(@"\bundefined:\s*([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.IgnoreCase)]
        private static partial Regex UndefinedSymbolRegex();

        /// <summary>
        /// Recognizes Go compiler, module, panic, and test failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            var looksLikeGo = command is "go build" or "go test"
                || text.Contains("go test", StringComparison.Ordinal)
                || text.Contains("go build", StringComparison.Ordinal)
                || raw.Contains(".go:", StringComparison.OrdinalIgnoreCase);
            var undefined = UndefinedSymbolRegex().Match(raw);
            if (looksLikeGo && undefined.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, UndefinedSymbolReason);
                return true;
            }
            if (text.Contains("no required module provides package", StringComparison.Ordinal)
                || text.Contains("cannot find package", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.DependencyFailure, PackageNotFoundReason);
                return true;
            }
            if (looksLikeGo && text.Contains("panic:", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.RuntimeError, PanicReason);
                return true;
            }
            if (looksLikeGo
                && (text.Contains("--- fail:", StringComparison.Ordinal)
                    || raw.Contains("FAIL\t", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.TestFailure, TestFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable Java ecosystem failure output.
    /// </summary>
    internal sealed partial class JavaRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "java";
        /// <summary>
        /// Prefix for the reason codes describing Java compiler diagnostics.
        /// </summary>
        private const string JavaReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Prefix for the reason codes describing Maven build failures.
        /// </summary>
        private const string MavenReasonPrefix = "maven-";
        /// <summary>
        /// Reason code for a reference to an unresolved Java symbol.
        /// </summary>
        private const string CannotFindSymbolReason = JavaReasonPrefix + "cannot-find-symbol";
        /// <summary>
        /// Reason code for an imported Java package that does not exist.
        /// </summary>
        private const string PackageMissingReason = JavaReasonPrefix + "package-missing";
        /// <summary>
        /// Reason code for a general Java compilation failure.
        /// </summary>
        private const string CompilationErrorReason = JavaReasonPrefix + "compilation-error";
        /// <summary>
        /// Reason code for a Maven dependency that could not be resolved.
        /// </summary>
        private const string MavenDependencyResolutionFailedReason = MavenReasonPrefix + "dependency-resolution-failed";
        /// <summary>
        /// Reason code for a failed Maven plugin execution.
        /// </summary>
        private const string MavenPluginFailedReason = MavenReasonPrefix + "plugin-failed";
        /// <summary>
        /// Reason code for a failed Gradle task.
        /// </summary>
        private const string GradleTaskFailedReason = "gradle-task-failed";

        [GeneratedRegex(@"\bcannot find symbol\b", RegexOptions.IgnoreCase)]
        private static partial Regex CannotFindSymbolRegex();

        [GeneratedRegex(@"\bpackage\s+[A-Za-z0-9_.]+\s+does\s+not\s+exist\b", RegexOptions.IgnoreCase)]
        private static partial Regex PackageDoesNotExistRegex();

        /// <summary>
        /// Recognizes Java compiler diagnostics and Maven or Gradle build failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            if (CannotFindSymbolRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, CannotFindSymbolReason);
                return true;
            }
            if (PackageDoesNotExistRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, PackageMissingReason);
                return true;
            }
            if (text.Contains("compilation error", StringComparison.Ordinal)
                && (text.Contains("maven", StringComparison.Ordinal)
                    || text.Contains("gradle", StringComparison.Ordinal)
                    || text.Contains("javac", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, CompilationErrorReason);
                return true;
            }
            if (text.Contains("dependencyresolutionexception", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.DependencyFailure, MavenDependencyResolutionFailedReason);
                return true;
            }
            if (text.Contains("mojofailureexception", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, MavenPluginFailedReason);
                return true;
            }
            if (text.Contains("execution failed for task", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.BuildError, GradleTaskFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable native toolchain output formats.
    /// </summary>
    internal sealed partial class NativeToolchainRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "native-toolchain";
        /// <summary>
        /// Category for failures emitted by the native linker.
        /// </summary>
        private const string LinkErrorCategory = "link-error";
        /// <summary>
        /// Prefix for the reason codes describing native compiler and runtime failures.
        /// </summary>
        private const string NativeReasonPrefix = "native-";
        /// <summary>
        /// Prefix for the reason-code family that carries MSVC compiler diagnostic ids.
        /// </summary>
        private const string MsvcReasonPrefix = "msvc-";
        /// <summary>
        /// Prefix for the reason-code family that carries linker diagnostic ids.
        /// </summary>
        private const string LinkerReasonPrefix = "linker-";
        /// <summary>
        /// Reason code for a sanitizer-reported failure.
        /// </summary>
        private const string SanitizerFailureReason = NativeReasonPrefix + "sanitizer-failure";
        /// <summary>
        /// Reason code for an include file the compiler could not open.
        /// </summary>
        private const string MissingIncludeReason = NativeReasonPrefix + "missing-include";
        /// <summary>
        /// Reason code for a library the linker could not locate.
        /// </summary>
        private const string MissingLibraryReason = NativeReasonPrefix + "missing-library";
        /// <summary>
        /// Reason code for a symbol defined more than once.
        /// </summary>
        private const string DuplicateSymbolReason = NativeReasonPrefix + "duplicate-symbol";
        /// <summary>
        /// Reason code for a symbol the linker could not resolve.
        /// </summary>
        private const string UnresolvedSymbolReason = "unresolved-symbol";
        /// <summary>
        /// Reason code for a native compiler error with no specific diagnostic id.
        /// </summary>
        private const string CompilerErrorReason = NativeReasonPrefix + "compiler-error";

        [GeneratedRegex(@"\b(?:AddressSanitizer|ThreadSanitizer|UndefinedBehaviorSanitizer):", RegexOptions.IgnoreCase)]
        private static partial Regex SanitizerFailureRegex();

        [GeneratedRegex(@"(?:fatal error C1083:|fatal error: ['""][^'""]+['""] file not found|fatal error: [^:\r\n]+: no such file or directory)", RegexOptions.IgnoreCase)]
        private static partial Regex MissingIncludeRegex();

        [GeneratedRegex(@"(?:cannot find -l\S+|ld: library not found for -l\S+|\bLNK1104\b)", RegexOptions.IgnoreCase)]
        private static partial Regex MissingLibraryRegex();

        [GeneratedRegex(@"(?:\bLNK2005\b|duplicate symbol|multiple definition of)", RegexOptions.IgnoreCase)]
        private static partial Regex DuplicateSymbolRegex();

        [GeneratedRegex(@"(?:undefined symbols for architecture|ld: symbol\(s\) not found|undefined reference|unresolved external symbol)", RegexOptions.IgnoreCase)]
        private static partial Regex UndefinedSymbolRegex();

        [GeneratedRegex(@"\b(LNK\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex LinkerErrorRegex();

        [GeneratedRegex(@"\b(?:fatal\s+)?error\s+(C\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex MsvcErrorRegex();

        /// <summary>
        /// Recognizes native compiler, linker, sanitizer, and build-system failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            if (SanitizerFailureRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.RuntimeError, SanitizerFailureReason);
                return true;
            }
            if (MissingIncludeRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, MissingIncludeReason);
                return true;
            }
            if (MissingLibraryRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, LinkErrorCategory, MissingLibraryReason);
                return true;
            }
            if (DuplicateSymbolRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, LinkErrorCategory, DuplicateSymbolReason);
                return true;
            }
            if (UndefinedSymbolRegex().IsMatch(raw)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, LinkErrorCategory, UnresolvedSymbolReason);
                return true;
            }
            var msvc = MsvcErrorRegex().Match(raw);
            if (msvc.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, $"{MsvcReasonPrefix}{msvc.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            var linker = LinkerErrorRegex().Match(raw);
            if (linker.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, LinkErrorCategory, $"{LinkerReasonPrefix}{linker.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            if (text.Contains("fatal error:", StringComparison.Ordinal)
                || (text.Contains("error:", StringComparison.Ordinal) && (text.Contains("clang", StringComparison.Ordinal) || text.Contains("gcc", StringComparison.Ordinal)))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, CompilerErrorReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable Python ecosystem failures.
    /// </summary>
    internal sealed partial class PythonRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "python";
        /// <summary>
        /// Prefix for the reason-code family that carries observed Python exception types.
        /// </summary>
        private const string ExceptionReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Reason code for a pip dependency resolution failure.
        /// </summary>
        private const string PipResolutionFailedReason = "pip-resolution-failed";
        /// <summary>
        /// Reason code for a failed pytest run.
        /// </summary>
        private const string PytestFailedReason = "pytest-failed";

        [GeneratedRegex(@"(?m)^\s*([A-Za-z_][A-Za-z0-9_]*(?:Error|Exception)):", RegexOptions.IgnoreCase)]
        private static partial Regex PythonExceptionRegex();

        /// <summary>
        /// Recognizes Python exception, pytest, and pip failure output.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            var looksLikePython = command is "pip" or "pytest" or "python"
                || text.Contains("traceback (most recent call last)", StringComparison.Ordinal)
                || text.Contains("pytest", StringComparison.Ordinal);
            if (text.Contains("could not find a version that satisfies the requirement", StringComparison.Ordinal)
                || text.Contains("no matching distribution found", StringComparison.Ordinal)
                || text.Contains("resolutionimpossible", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.DependencyFailure, PipResolutionFailedReason);
                return true;
            }
            var exception = PythonExceptionRegex().Match(raw);
            if (looksLikePython && exception.Success) {
                var exceptionName = exception.Groups[1].Value.ToLowerInvariant();
                var category = exceptionName switch {
                    "assertionerror" => EvidenceSignatureCategories.TestFailure,
                    "syntaxerror" or "indentationerror" or "taberror" => EvidenceSignatureCategories.CompileError,
                    "importerror" or "modulenotfounderror" => EvidenceSignatureCategories.DependencyFailure,
                    _ => EvidenceSignatureCategories.RuntimeError
                };
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, category, $"{ExceptionReasonPrefix}{exceptionName}");
                return true;
            }
            if ((command == "pytest" || text.Contains("pytest", StringComparison.Ordinal))
                && (text.Contains("== failures ==", StringComparison.Ordinal)
                    || text.Contains("failed ", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.TestFailure, PytestFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable Rust ecosystem failure output.
    /// </summary>
    internal sealed partial class RustRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "rust";
        /// <summary>
        /// Prefix for the reason-code family that carries rustc diagnostic codes.
        /// </summary>
        private const string RustReasonPrefix = RecognizerId + "-";
        /// <summary>
        /// Prefix for the reason codes describing Cargo failures.
        /// </summary>
        private const string CargoReasonPrefix = "cargo-";
        /// <summary>
        /// Reason code for a Cargo dependency version that could not be resolved.
        /// </summary>
        private const string CargoDependencyResolutionFailedReason = CargoReasonPrefix + "dependency-resolution-failed";
        /// <summary>
        /// Reason code for a Rust runtime panic.
        /// </summary>
        private const string PanicReason = RustReasonPrefix + "panic";
        /// <summary>
        /// Reason code for a failed Cargo test run.
        /// </summary>
        private const string CargoTestFailedReason = CargoReasonPrefix + "test-failed";

        [GeneratedRegex(@"\berror\[E\d{4}\]", RegexOptions.IgnoreCase)]
        private static partial Regex RustErrorCodeRegex();

        /// <summary>
        /// Recognizes Rust compiler diagnostics, Cargo dependency failures, panics, and test failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            var rustError = RustErrorCodeRegex().Match(raw);
            if (rustError.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, $"{RustReasonPrefix}{rustError.Value.ToLowerInvariant().Replace("[", "-", StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal)}");
                return true;
            }
            if (text.Contains("failed to select a version", StringComparison.Ordinal)
                || text.Contains("no matching package named", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.DependencyFailure, CargoDependencyResolutionFailedReason);
                return true;
            }
            if (text.Contains("panicked at", StringComparison.Ordinal)) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.RuntimeError, PanicReason);
                return true;
            }
            if ((command == "cargo test" || text.Contains("cargo test", StringComparison.Ordinal))
                && (text.Contains("test result: failed", StringComparison.Ordinal)
                    || text.Contains("failures:", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.TestFailure, CargoTestFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Recognizes stable TypeScript, JavaScript, and Node package-manager failures.
    /// </summary>
    internal sealed partial class TypeScriptJavaScriptRecognizer : IEvidenceSignatureRecognizer
    {
        /// <summary>
        /// Recognizer identity emitted by this recognizer.
        /// </summary>
        private const string RecognizerId = "typescript-javascript";
        /// <summary>
        /// Prefix for the reason-code family that carries TypeScript compiler diagnostic ids.
        /// </summary>
        private const string TypeScriptReasonPrefix = "typescript-";
        /// <summary>
        /// Prefix for the reason-code family that carries Node package manager error codes.
        /// </summary>
        private const string NodePackageReasonPrefix = "node-package-";
        /// <summary>
        /// Reason code for an ESLint-reported issue.
        /// </summary>
        private const string EslintReportedIssueReason = "eslint-reported-issue";
        /// <summary>
        /// Reason code for a Node dependency tree that could not be resolved.
        /// </summary>
        private const string NodePackageResolutionFailedReason = NodePackageReasonPrefix + "resolution-failed";

        [GeneratedRegex(@"\b(?:error\s+)?(TS\d{4})\b", RegexOptions.IgnoreCase)]
        private static partial Regex TypeScriptErrorRegex();

        [GeneratedRegex(@"\b(?:npm\s+ERR!\s+code\s+)?(ERESOLVE|ENOENT|ELIFECYCLE)\b", RegexOptions.IgnoreCase)]
        private static partial Regex NodePackageErrorRegex();

        /// <summary>
        /// Recognizes TypeScript compiler, ESLint, and npm/yarn/pnpm install failures.
        /// </summary>
        public bool TryRecognize(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context, out EvidenceSignature signature)
        {
            signature = null;
            var raw = context.RawText ?? string.Empty;
            var text = context.NormalizedText ?? string.Empty;
            var command = context.CommandKey ?? string.Empty;
            var looksLikeNode = command is "npm install" or "pnpm install" or "yarn install" or "tsc"
                || text.Contains("npm err!", StringComparison.Ordinal)
                || text.Contains("pnpm", StringComparison.Ordinal)
                || text.Contains("yarn", StringComparison.Ordinal);
            var ts = TypeScriptErrorRegex().Match(raw);
            if (ts.Success) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.CompileError, $"{TypeScriptReasonPrefix}{ts.Groups[1].Value.ToLowerInvariant()}");
                return true;
            }
            var packageError = NodePackageErrorRegex().Match(raw);
            if (looksLikeNode && packageError.Success) {
                var code = packageError.Groups[1].Value.ToLowerInvariant();
                var category = string.Equals(code, "elifecycle", StringComparison.Ordinal) ? EvidenceSignatureCategories.BuildError : EvidenceSignatureCategories.DependencyFailure;
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, category, $"{NodePackageReasonPrefix}{code}");
                return true;
            }
            if (text.Contains("eslint", StringComparison.Ordinal)
                && (text.Contains("error", StringComparison.Ordinal) || text.Contains("warning", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.LintFailure, EslintReportedIssueReason);
                return true;
            }
            if ((command == "npm install" || command == "yarn install" || command == "pnpm install")
                && (text.Contains("couldn't find package", StringComparison.Ordinal)
                    || text.Contains("unable to resolve dependency tree", StringComparison.Ordinal))) {
                signature = EvidenceSignatureBuilder.CreateSignature(evidence, context, RecognizerId, EvidenceSignatureConfidence.Recognized, EvidenceSignatureCategories.DependencyFailure, NodePackageResolutionFailedReason);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Context shared by evidence signature recognizers.
    /// </summary>
    internal sealed record EvidenceSignatureBuilderContext
    {
        /// <summary>
        /// Sanitized, lower-cased, and truncated text used for matching.
        /// </summary>
        public string NormalizedText { get; init; }
        /// <summary>
        /// Combined raw output and reason text.
        /// </summary>
        public string RawText { get; init; }
        /// <summary>
        /// Normalized command family used for grouping.
        /// </summary>
        public string CommandKey { get; init; }
        /// <summary>
        /// First useful normalized output sample from the evidence.
        /// </summary>
        public string OutputSample { get; init; }
        /// <summary>
        /// Sanitized file hints extracted from evidence.
        /// </summary>
        public IReadOnlyList<string> PathHints { get; init; } = [];
        /// <summary>
        /// Symbol-like hints extracted from evidence.
        /// </summary>
        public IReadOnlyList<string> SymbolHints { get; init; } = [];
    }

    /// <summary>
    /// Builds deterministic signatures for target-group evidence.
    /// </summary>
    internal static partial class EvidenceSignatureBuilder
    {
        /// <summary>
        /// Recognizer identity used when no specialized recognizer matches.
        /// </summary>
        private const string FallbackRecognizer = "fallback";
        /// <summary>
        /// Confidence level used when no specialized recognizer matches.
        /// </summary>
        private const string FallbackConfidence = "fallback";
        /// <summary>
        /// Fallback category for evidence that is missing or unavailable.
        /// </summary>
        private const string EvidenceGapCategory = EvidenceSignatureSources.EvidenceGap;
        /// <summary>
        /// Fallback category for decision evidence that carries no classifiable outcome.
        /// </summary>
        private const string DecisionEvidenceCategory = "decision-evidence";
        /// <summary>
        /// Fallback category for a classified target decision outcome.
        /// </summary>
        private const string DecisionOutcomeCategory = EvidenceSignatureSources.DecisionOutcome;
        /// <summary>
        /// Fallback category for classified pattern-instance evidence.
        /// </summary>
        private const string PatternEvidenceCategory = EvidenceSignatureSources.PatternEvidence;
        /// <summary>
        /// Fallback category for evidence that carries no classifiable command output.
        /// </summary>
        private const string UnknownCategory = "unknown";
        /// <summary>
        /// Fallback category for command execution that produced unclassified failure output.
        /// </summary>
        private const string CommandFailedCategory = "command-failed";
        /// <summary>
        /// Fallback reason code for when no check evidence was selected.
        /// </summary>
        private const string NoSelectedCheckEvidenceReason = "no-selected-check-evidence";
        /// <summary>
        /// Fallback reason code for a missing required validation result.
        /// </summary>
        private const string MissingValidationResultReason = "missing-validation-result";
        /// <summary>
        /// Fallback reason code used when pattern status supplies the classification.
        /// </summary>
        private const string PatternStatusReason = "pattern-status";
        /// <summary>
        /// Fallback reason code for decision evidence that contains no outcome text.
        /// </summary>
        private const string NoOutcomeTextReason = "no-outcome-text";
        /// <summary>
        /// Fallback reason code for decision outcome text that was not recognized.
        /// </summary>
        private const string UnclassifiedOutcomeReason = "unclassified-outcome";
        /// <summary>
        /// Fallback reason code for command evidence that contains no output.
        /// </summary>
        private const string NoOutputReason = "no-output";
        /// <summary>
        /// Fallback reason code for command output that was not recognized.
        /// </summary>
        private const string UnclassifiedOutputReason = "unclassified-output";
        /// <summary>
        /// Maximum characters to keep for normalized evidence text used by recognizers.
        /// </summary>
        private const int NormalizedTextLimit = 512;
        /// <summary>
        /// Maximum characters to keep for the normalized output sample.
        /// </summary>
        private const int OutputSampleLimit = 180;
        /// <summary>
        /// Maximum path or symbol hints to retain in one signature.
        /// </summary>
        private const int HintLimit = 5;

        [GeneratedRegex(@"(?:/[^\s`'""\)]+|[A-Za-z]:\\[^\s`'""\)]+)")]
        private static partial Regex AbsolutePathRegex();

        [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
        private static partial Regex AnsiEscapeRegex();

        [GeneratedRegex(@"(?<![\w.-])(?:[A-Za-z]:\\|/)?[A-Za-z0-9_./\\-]+\.(?:cs|cpp|cxx|cc|c|h|hpp|hh|csproj|sln|props|targets|json|md|txt|py|ts|tsx|js|jsx|go|rs|java|xml|yml|yaml)(?::\d+)?", RegexOptions.IgnoreCase)]
        private static partial Regex FileHintRegex();

        [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
        private static partial Regex GuidRegex();

        [GeneratedRegex(@"(?<![A-Za-z])\b\d+\b(?![A-Za-z])")]
        private static partial Regex StandaloneNumberRegex();

        [GeneratedRegex(@"\b[A-Za-z_][A-Za-z0-9_]*(?:[.:][A-Za-z_][A-Za-z0-9_]*)+\b|\b[A-Za-z_][A-Za-z0-9_]*\(\)")]
        private static partial Regex SymbolHintRegex();

        [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}[T ][0-9:.+\-Z]+\b")]
        private static partial Regex TimestampRegex();

        [GeneratedRegex(@"^[A-Za-z]:/")]
        private static partial Regex WindowsDrivePathRegex();

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespaceRegex();

        /// <summary>
        /// Recognizers used to classify evidence into deterministic signatures.
        /// </summary>
        private static readonly IEvidenceSignatureRecognizer[] recognizers = [
            new AdoLogRecognizer(),
            new ParserFailureRecognizer(),
            new BazelRecognizer(),
            new CmakeNinjaRecognizer(),
            new ComposeTestRecognizer(),
            new DotnetRecognizer(),
            new GoRecognizer(),
            new JavaRecognizer(),
            new NativeToolchainRecognizer(),
            new PythonRecognizer(),
            new RustRecognizer(),
            new TypeScriptJavaScriptRecognizer(),
            new GenericAssertionRecognizer(),
            new GenericEnvironmentRecognizer(),
        ];

        /// <summary>
        /// Builds a deterministic evidence signature.
        /// </summary>
        internal static EvidenceSignature Create(EvidenceSignatureEvidence evidence)
        {
            var context = CreateContext(evidence);
            foreach (var recognizer in recognizers) {
                if (recognizer.TryRecognize(evidence, context, out var signature)) {
                    return CompleteSignature(evidence, context, signature);
                }
            }
            return CreateFallbackSignature(evidence, context);
        }

        /// <summary>
        /// Creates and completes a signature returned by a recognizer.
        /// </summary>
        internal static EvidenceSignature CreateSignature(
            EvidenceSignatureEvidence evidence,
            EvidenceSignatureBuilderContext context,
            string recognizer,
            string confidence,
            string category,
            string reasonCode,
            string normalizedOutputSample = null,
            IReadOnlyList<string> pathHints = null,
            IReadOnlyList<string> symbolHints = null,
            string displayTitle = null,
            string displaySummary = null,
            string displayReason = null,
            bool isLowSpecificity = false) =>
            CompleteSignature(
                evidence,
                context,
                new EvidenceSignature {
                    Source = evidence.Source,
                    Recognizer = recognizer,
                    Confidence = confidence,
                    Category = category,
                    ReasonCode = reasonCode,
                    CommandKey = context.CommandKey,
                    ValidationId = evidence.ValidationId,
                    ExitCode = evidence.ExitCode,
                    NormalizedOutputSample = normalizedOutputSample ?? context.OutputSample,
                    DisplayTitle = NormalizeDisplayText(displayTitle),
                    DisplaySummary = NormalizeDisplayText(displaySummary),
                    DisplayReason = NormalizeDisplayText(displayReason),
                    PathHints = pathHints ?? context.PathHints,
                    SymbolHints = symbolHints ?? context.SymbolHints,
                    IsLowSpecificity = isLowSpecificity
                });

        /// <summary>
        /// Normalizes evidence text by removing volatile values and limiting length.
        /// </summary>
        internal static string NormalizeText(string value, IReadOnlyList<string> targetIds)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var normalized = AnsiEscapeRegex().Replace(value, " ");
            normalized = normalized
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .ToLowerInvariant();
            foreach (var targetId in targetIds ?? []) {
                if (string.IsNullOrWhiteSpace(targetId)) continue;
                normalized = Regex.Replace(
                    normalized,
                    $@"\b{Regex.Escape(targetId.ToLowerInvariant())}\b",
                    "<target>",
                    RegexOptions.IgnoreCase);
            }
            normalized = AbsolutePathRegex().Replace(normalized, "<path>");
            normalized = GuidRegex().Replace(normalized, "<id>");
            normalized = TimestampRegex().Replace(normalized, "<time>");
            normalized = StandaloneNumberRegex().Replace(normalized, "<n>");
            normalized = WhitespaceRegex().Replace(normalized, " ").Trim();
            return normalized.Length <= NormalizedTextLimit
                ? normalized
                : normalized[..NormalizedTextLimit];
        }

        /// <summary>
        /// Creates a compact deterministic hash from ordered signature parts.
        /// </summary>
        internal static string CreateFingerprint(params string[] parts)
        {
            var value = string.Join("\u001f", parts.Select(part => part ?? string.Empty));
            return HashUtils.GetSha256Hex(value)[..16];
        }

        /// <summary>
        /// Precomputes normalized evidence fields shared by recognizers.
        /// </summary>
        private static EvidenceSignatureBuilderContext CreateContext(EvidenceSignatureEvidence evidence)
        {
            var rawText = JoinSamples(evidence);
            var normalizedText = NormalizeText(rawText, evidence.TargetIds);
            return new EvidenceSignatureBuilderContext {
                RawText = rawText,
                NormalizedText = normalizedText,
                CommandKey = NormalizeCommandKey(evidence.Command),
                OutputSample = CreateOutputSample(rawText, evidence.TargetIds),
                PathHints = ExtractPathHints(rawText, evidence.RepresentativeFiles),
                SymbolHints = ExtractSymbolHints(rawText)
            };
        }

        /// <summary>
        /// Fills defaults and computes the final fingerprint for a signature.
        /// </summary>
        private static EvidenceSignature CompleteSignature(
            EvidenceSignatureEvidence evidence,
            EvidenceSignatureBuilderContext context,
            EvidenceSignature signature)
        {
            var outputSample = string.IsNullOrWhiteSpace(signature.NormalizedOutputSample) ? context.OutputSample : signature.NormalizedOutputSample;
            var pathHints = signature.PathHints.Count == 0 ? context.PathHints : signature.PathHints;
            var symbolHints = signature.SymbolHints.Count == 0 ? context.SymbolHints : signature.SymbolHints;
            var fingerprint = string.Equals(signature.Confidence, EvidenceSignatureConfidence.Recognized, StringComparison.OrdinalIgnoreCase)
                ? CreateFingerprint(
                    signature.Source,
                    signature.Recognizer,
                    signature.Category,
                    signature.ReasonCode,
                    signature.CommandKey,
                    signature.ValidationId,
                    signature.ExitCode?.ToString())
                : CreateFingerprint(
                    signature.Source,
                    signature.Recognizer,
                    signature.Category,
                    signature.ReasonCode,
                    signature.CommandKey,
                    signature.ValidationId,
                    signature.ExitCode?.ToString(),
                    outputSample,
                    string.Join(",", pathHints),
                    string.Join(",", symbolHints));
            return signature with {
                Source = string.IsNullOrWhiteSpace(signature.Source) ? evidence.Source : signature.Source,
                CommandKey = string.IsNullOrWhiteSpace(signature.CommandKey) ? context.CommandKey : signature.CommandKey,
                ValidationId = string.IsNullOrWhiteSpace(signature.ValidationId) ? evidence.ValidationId : signature.ValidationId,
                ExitCode = signature.ExitCode ?? evidence.ExitCode,
                NormalizedOutputSample = outputSample,
                DisplayTitle = NormalizeDisplayText(signature.DisplayTitle),
                DisplaySummary = NormalizeDisplayText(signature.DisplaySummary),
                DisplayReason = NormalizeDisplayText(signature.DisplayReason),
                PathHints = pathHints,
                SymbolHints = symbolHints,
                Fingerprint = fingerprint,
                IsLowSpecificity = signature.IsLowSpecificity || !string.Equals(signature.Confidence, EvidenceSignatureConfidence.Recognized, StringComparison.OrdinalIgnoreCase)
            };
        }

        /// <summary>
        /// Creates a deterministic fallback signature when no recognizer matches.
        /// </summary>
        private static EvidenceSignature CreateFallbackSignature(EvidenceSignatureEvidence evidence, EvidenceSignatureBuilderContext context)
        {
            if (string.Equals(evidence.Source, EvidenceSignatureSources.EvidenceGap, StringComparison.OrdinalIgnoreCase)) {
                return CreateSignature(
                    evidence,
                    context,
                    recognizer: FallbackRecognizer,
                    confidence: FallbackConfidence,
                    category: EvidenceGapCategory,
                    reasonCode: string.Equals(evidence.Kind, TransformEvidenceObservationKinds.NoEvidence, StringComparison.OrdinalIgnoreCase)
                        ? NoSelectedCheckEvidenceReason
                        : MissingValidationResultReason,
                    normalizedOutputSample: string.IsNullOrWhiteSpace(context.OutputSample) ? "missing persisted evidence" : context.OutputSample);
            }
            if (string.Equals(
                evidence.Source,
                EvidenceSignatureSources.PatternEvidence,
                StringComparison.OrdinalIgnoreCase)) {
                return CreateSignature(
                    evidence,
                    context,
                    recognizer: FallbackRecognizer,
                    confidence: FallbackConfidence,
                    category: PatternEvidenceCategory,
                    reasonCode: string.IsNullOrWhiteSpace(evidence.ValidationStatus) ? PatternStatusReason : evidence.ValidationStatus);
            }
            if (string.Equals(evidence.Source, EvidenceSignatureSources.DecisionOutcome, StringComparison.OrdinalIgnoreCase)) {
                return CreateSignature(
                    evidence,
                    context,
                    recognizer: FallbackRecognizer,
                    confidence: FallbackConfidence,
                    category: string.IsNullOrWhiteSpace(context.NormalizedText) ? DecisionEvidenceCategory : DecisionOutcomeCategory,
                    reasonCode: string.IsNullOrWhiteSpace(context.NormalizedText) ? NoOutcomeTextReason : UnclassifiedOutcomeReason);
            }
            return CreateSignature(
                evidence,
                context,
                recognizer: FallbackRecognizer,
                confidence: FallbackConfidence,
                category: string.IsNullOrWhiteSpace(context.NormalizedText) ? UnknownCategory : CommandFailedCategory,
                reasonCode: string.IsNullOrWhiteSpace(context.NormalizedText) ? NoOutputReason : UnclassifiedOutputReason);
        }

        /// <summary>
        /// Joins output and reason samples into one evidence text block.
        /// </summary>
        private static string JoinSamples(EvidenceSignatureEvidence evidence) =>
            string.Join("\n", (evidence.OutputSamples ?? [])
                .Concat(evidence.ReasonSamples ?? [])
                .Where(sample => !string.IsNullOrWhiteSpace(sample)));

        /// <summary>
        /// Reduces a command line to a stable command family.
        /// </summary>
        private static string NormalizeCommandKey(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            var normalized = command.Trim().Replace('\\', '/').ToLowerInvariant();
            normalized = AbsolutePathRegex().Replace(normalized, match => Path.GetFileName(match.Value.Replace('\\', '/')));
            normalized = WhitespaceRegex().Replace(normalized, " ");
            if (normalized.Contains("compose test", StringComparison.Ordinal)) return "compose test";
            if (normalized.Contains("dotnet build", StringComparison.Ordinal)) return "dotnet build";
            if (normalized.Contains("dotnet test", StringComparison.Ordinal)) return "dotnet test";
            if (normalized.Contains("dotnet restore", StringComparison.Ordinal)) return "dotnet restore";
            if (normalized.Contains("msbuild", StringComparison.Ordinal)) return "msbuild";
            if (normalized.Contains("cmake", StringComparison.Ordinal)) return "cmake";
            if (normalized.Contains("ninja", StringComparison.Ordinal)) return "ninja";
            if (normalized.Contains("cl.exe", StringComparison.Ordinal) || normalized.StartsWith("cl ", StringComparison.Ordinal)) return "msvc cl";
            if (normalized.Contains("clang", StringComparison.Ordinal)) return "clang";
            if (normalized.Contains("gcc", StringComparison.Ordinal) || normalized.Contains("g++", StringComparison.Ordinal)) return "gcc";
            if (normalized.Contains("bazel", StringComparison.Ordinal)) return "bazel";
            if (normalized.Contains("cargo test", StringComparison.Ordinal)) return "cargo test";
            if (normalized.Contains("cargo", StringComparison.Ordinal)) return "cargo";
            if (normalized.Contains("go test", StringComparison.Ordinal)) return "go test";
            if (normalized.Contains("go build", StringComparison.Ordinal)) return "go build";
            if (normalized.Contains("gradle", StringComparison.Ordinal)) return "gradle";
            if (normalized.Contains("mvn", StringComparison.Ordinal) || normalized.Contains("maven", StringComparison.Ordinal)) return "maven";
            if (normalized.Contains("npm install", StringComparison.Ordinal)) return "npm install";
            if (normalized.Contains("pnpm install", StringComparison.Ordinal)) return "pnpm install";
            if (normalized.Contains("pip", StringComparison.Ordinal)) return "pip";
            if (normalized.Contains("pytest", StringComparison.Ordinal)) return "pytest";
            if (normalized.Contains("python", StringComparison.Ordinal)) return "python";
            if (normalized.Contains("tsc", StringComparison.Ordinal)) return "tsc";
            if (normalized.Contains("yarn install", StringComparison.Ordinal)) return "yarn install";
            var parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            var executable = Path.GetFileName(parts[0]);
            return parts.Length > 1 ? $"{executable} {parts[1]}" : executable;
        }

        /// <summary>
        /// Normalizes recognizer-owned display text without deriving display text from machine codes.
        /// </summary>
        private static string NormalizeDisplayText(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return WhitespaceRegex().Replace(value.Trim(), " ");
        }

        /// <summary>
        /// Selects the first useful normalized line as the evidence output sample.
        /// </summary>
        private static string CreateOutputSample(string rawText, IReadOnlyList<string> targetIds)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return null;
            foreach (var line in rawText
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)) {
                var normalized = NormalizeText(line, targetIds);
                if (string.IsNullOrWhiteSpace(normalized)) continue;
                if (normalized.StartsWith("at ", StringComparison.Ordinal)) continue;
                return normalized.Length <= OutputSampleLimit ? normalized : normalized[..OutputSampleLimit];
            }
            return null;
        }

        /// <summary>
        /// Extracts sanitized file hints from target files and evidence text.
        /// </summary>
        private static IReadOnlyList<string> ExtractPathHints(string rawText, IReadOnlyList<string> representativeFiles)
        {
            var hints = new List<string>();
            foreach (var file in representativeFiles ?? []) {
                AddPathHint(hints, file);
            }
            foreach (Match match in FileHintRegex().Matches(rawText ?? string.Empty)) {
                AddPathHint(hints, match.Value);
            }
            return [.. hints
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(hint => hint, StringComparer.OrdinalIgnoreCase)
                .Take(HintLimit)];
        }

        /// <summary>
        /// Adds a path hint after normalizing away absolute path details.
        /// </summary>
        private static void AddPathHint(List<string> hints, string value)
        {
            var hint = NormalizePathHint(value);
            if (!string.IsNullOrWhiteSpace(hint)) hints.Add(hint);
        }

        /// <summary>
        /// Converts path-like evidence into a safe relative hint.
        /// </summary>
        private static string NormalizePathHint(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var hint = value.Trim('`', '\'', '"', '(', ')', '[', ']', '{', '}', ',', ';').Replace('\\', '/');
            var colonLineIndex = hint.LastIndexOf(':');
            if (colonLineIndex > 1 && hint[(colonLineIndex + 1)..].All(char.IsDigit)) {
                hint = hint[..colonLineIndex];
            }
            if (hint.StartsWith('/') || WindowsDrivePathRegex().IsMatch(hint)) {
                var parts = hint.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 0 ? null : parts[^1];
            }
            while (hint.StartsWith("./", StringComparison.Ordinal)) hint = hint[2..];
            if (hint.Contains("..", StringComparison.Ordinal)) return Path.GetFileName(hint);
            return hint;
        }

        /// <summary>
        /// Extracts symbol-like tokens that can help explain the cluster.
        /// </summary>
        private static IReadOnlyList<string> ExtractSymbolHints(string rawText) =>
            [.. SymbolHintRegex()
                .Matches(rawText ?? string.Empty)
                .Select(match => match.Value)
                .Where(value => value.Length is >= 3 and <= 80)
                .Where(value => !value.Contains("http", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .Take(HintLimit)];
    }
}
