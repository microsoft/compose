////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_issue_scenarios.cs
//
//  Abstract:
//      Tests for transform issue evidence policy.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Transforms;

namespace Compose.Tests
{
    /// <summary>
    /// Runs authored transform issue test scenarios.
    /// </summary>
    public sealed partial class TestScenarios
    {
        /// <summary>
        /// Executes one authored transform issue scenario.
        /// </summary>
        private string ExecuteTransformIssueScenario(MarkdownScenarioCase testCase)
        {
            ArgumentNullException.ThrowIfNull(testCase, nameof(testCase));
            var definition = testCase.Deserialize<TransformIssueScenarioDefinition>();
            return definition.Operation?.Trim().ToLowerInvariant() switch {
                "presentation" => ExecuteIssueEvidencePresentation(testCase),
                "import" => ExecuteIssueImport(testCase, definition),
                "carry-forward" => ExecuteIssueEvidenceCarryForward(testCase),
                "correlate-change" => ExecuteIssueChangeCorrelation(testCase),
                _ => throw new InvalidDataException(
                    $"Unsupported transform issue operation `{definition.Operation}`.")
            };
        }

        /// <summary>
        /// Correlates authored issue locations to facts in one real parsed source change.
        /// </summary>
        private string ExecuteIssueChangeCorrelation(
            MarkdownScenarioCase testCase)
        {
            var input = testCase.DeserializeInput<IssueCorrelationInput>("analysis");
            MaterializeScenarioFiles(testCase);
            var changeType = ParseChangeType(input.ChangeType);
            var currentPath = GetScenarioFilePath(testCase, input.Path);
            var file = FileChangeAnalyzer.Analyze(
                [
                    new FileChange {
                        WorkspacePath = input.Path,
                        ChangeKind = changeType,
                        RawPatch = testCase.RequireInput("diff change").Text,
                        AfterSourceText = changeType is FileChangeKind.Deleted
                            ? string.Empty
                            : File.Exists(currentPath) ? File.ReadAllText(currentPath) : null
                    }
                ])
                .Single();
            var facts = PrepareEditFacts(file, factTopology: null);
            var issues = testCase.DeserializeInput<List<TransformIssueEvidenceRow>>("issues")
                .OrderBy(issue => issue.IssueRowOrdinal)
                .ToList();
            var correlation = TransformIssueChangeCorrelator.Correlate(
                file.BeforeSource,
                issues,
                facts);
            var output = new StringBuilder();
            output.AppendLine($"File={file.PatchPath}");
            output.AppendLine($"Language={file.BeforeSource?.Syntax.Language.Identifier}");
            output.AppendLine($"Regions={file.Regions.Count}");
            output.AppendLine($"Issues={issues.Count}");
            output.AppendLine($"Facts={facts.Values.Sum(item => item.Persisted.Count)}");
            output.AppendLine($"PossiblePairs={correlation.PossiblePairCount}");
            output.AppendLine($"CandidatePairs={correlation.CandidatePairCount}");
            output.AppendLine($"Matches={correlation.Matches.Count}");
            output.AppendLine($"Ambiguities={correlation.Ambiguities.Count}");
            foreach (var issue in issues) {
                var evidenceId = issue.IssueId ?? issue.Fingerprint;
                var matches = correlation.Matches
                    .Where(item => string.Equals(
                        item.EvidenceId,
                        evidenceId,
                        StringComparison.Ordinal))
                    .OrderBy(item => item.EditKey, StringComparer.Ordinal)
                    .ThenBy(item => item.SelectedFactId, StringComparer.Ordinal)
                    .ToList();
                var ambiguity = correlation.Ambiguities
                    .SingleOrDefault(item =>
                        string.Equals(
                            item.IssueCaptureId,
                            issue.IssueCaptureId,
                            StringComparison.Ordinal)
                        && item.IssueRowOrdinal == issue.IssueRowOrdinal);
                output.AppendLine(
                    $"Issue={evidenceId};"
                    + $"Range={TransformIssueEvidencePresentation.FormatSpan(issue)};"
                    + $"Result={(matches.Count > 0
                        ? $"matched:{matches.Count}"
                        : ambiguity is not null
                            ? "ambiguous"
                            : "unmatched")};"
                    + $"EditKeys={JoinOrNone(matches.Select(match => match.EditKey))};"
                    + $"FactIds={JoinOrNone(matches.Select(match => match.SelectedFactId))};"
                    + $"Candidates={ambiguity?.CandidateCount ?? 0};"
                    + $"Shapes={IssueShapeSummary(file.BeforeSource, issue)}");
            }
            return output.ToString().TrimEnd();
        }

        /// <summary>
        /// Joins ordered non-empty values for deterministic scenario output.
        /// </summary>
        private static string JoinOrNone(IEnumerable<string> values)
        {
            var present = (values ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToList();
            return present.Count == 0 ? "none" : string.Join("|", present);
        }

        /// <summary>
        /// Creates one stable parser-shape summary for an exact issue location.
        /// </summary>
        private static string IssueShapeSummary(
            CodeShapeSource source,
            TransformIssueEvidenceRow issue)
        {
            if (!CodeShapeSubject.TryCreateExact(
                source,
                issue.StartLine,
                issue.StartColumn,
                issue.EndLine,
                issue.EndColumn,
                out var subject)) {
                return "unavailable";
            }
            var shapes = CodeShapeExtraction.CreateSet(subject);
            return FormatShapeSet(shapes);
        }

        /// <summary>
        /// Executes shared issue status ordering and source-span formatting.
        /// </summary>
        private static string ExecuteIssueEvidencePresentation(MarkdownScenarioCase testCase)
        {
            var rows = testCase.DeserializeInput<List<TransformIssueEvidenceRow>>("issue spans");
            var results = new StringBuilder();
            results.AppendLine(
                $"Ranks={TransformIssueEvidencePresentation.StatusRank(TransformIssueEvidenceStatuses.Unresolved)}"
                + $",{TransformIssueEvidencePresentation.StatusRank(TransformIssueEvidenceStatuses.Ambiguous)}"
                + $",{TransformIssueEvidencePresentation.StatusRank(TransformIssueEvidenceStatuses.Unverified)}"
                + $",{TransformIssueEvidencePresentation.StatusRank(TransformIssueEvidenceStatuses.Resolved)}");
            results.AppendLine($"Missing={TransformIssueEvidencePresentation.FormatSpan(rows[0])}");
            results.AppendLine($"Single={TransformIssueEvidencePresentation.FormatSpan(rows[1])}");
            results.AppendLine($"Range={TransformIssueEvidencePresentation.FormatSpan(rows[2])}");
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes transform issue import adaptation over authored CSV.
        /// </summary>
        private string ExecuteIssueImport(
            MarkdownScenarioCase testCase,
            TransformIssueScenarioDefinition definition)
        {
            var workspaceDir = MaterializeScenarioFiles(testCase);
            var csvPath = GetScenarioFilePath(testCase, "issues.csv");
            var records = TransformIssueImportService.ReadIssueCsv(
                new TransformContractScope.TransformContractIssueImport {
                    Id = definition.ImportId,
                    Path = "issues.csv"
                },
                csvPath,
                workspaceDir);
            var results = new StringBuilder();
            foreach (var record in records) {
                results.AppendLine($"IssueId: {record.IssueId}");
                results.AppendLine($"Fingerprint: {record.Fingerprint}");
                results.AppendLine($"Target: {record.TargetId}");
                results.AppendLine($"Location: {record.FilePath}:{record.StartLine}-{record.EndLine}");
                results.AppendLine($"Code: {record.Code}");
                results.AppendLine($"Severity: {record.Severity}");
                results.AppendLine($"Category: {record.Category}");
                results.AppendLine($"Message: {record.Message}");
            }
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Executes issue evidence carry-forward across execution revisions.
        /// </summary>
        private string ExecuteIssueEvidenceCarryForward(MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var authoredIssueCapture = testCase.DeserializeInput<TransformIssueCapture>("issue capture");
            var issueCapture = authoredIssueCapture with {
                Issues = [.. authoredIssueCapture.Issues.Select(issue => issue with {
                    TargetId = target.Id
                })]
            };
            IReadOnlyList<TransformCurrentFileDiff> ReadDiffs(string name) =>
                [.. testCase.DeserializeInput<List<TransformCurrentFileDiff>>(name)
                    .Select(diff => AbsolutizeIssueDiff(target, diff))];
            var previousDiffs = ReadDiffs("previous diffs");
            var sameDiffs = ReadDiffs("same diffs");
            var changedFile1Diffs = ReadDiffs("changed diffs");
            var whitespaceDiffs = ReadDiffs("whitespace diffs");
            var removedFile2Diffs = ReadDiffs("removed diffs");
            var degradedDiffs = ReadDiffs("degraded diffs");
            var initialDelta = TransformIssueEvidence.CreateDeltaChanges([], previousDiffs);
            var noDeltaChanges = TransformIssueEvidence.CreateDeltaChanges(previousDiffs, sameDiffs);
            var changedFile1Delta = TransformIssueEvidence.CreateDeltaChanges(previousDiffs, changedFile1Diffs);
            var whitespaceDelta = TransformIssueEvidence.CreateDeltaChanges(previousDiffs, whitespaceDiffs);
            var removedFile2Delta = TransformIssueEvidence.CreateDeltaChanges(previousDiffs, removedFile2Diffs);
            var degradedDelta = TransformIssueEvidence.CreateDeltaChanges(degradedDiffs, degradedDiffs);
            var input = testCase.DeserializeInput<IssueCarryForwardInput>("carry forward");
            var first = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: input.Initial.ContractRevision,
                issueCaptures: [issueCapture],
                fileEvidenceCaptureId: input.Initial.FileEvidenceCaptureId,
                executionRevision: input.Initial.ExecutionRevision,
                changes: initialDelta);
            var reviews = input.Reviews.ToDictionary(review => review.IssueRowOrdinal);
            var reviewed = first with {
                CaptureId = input.ReviewCaptureId,
                Rows = [.. first.Rows.Select(row => {
                    var review = reviews[row.IssueRowOrdinal];
                    return MarkIssueRow(
                        row,
                        review.Status,
                        review.Certainty,
                        review.Reason,
                        review.GroundingLocations);
                })]
            };
            var noDelta = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: input.NoDelta.ContractRevision,
                issueCaptures: [issueCapture],
                fileEvidenceCaptureId: input.NoDelta.FileEvidenceCaptureId,
                executionRevision: input.NoDelta.ExecutionRevision,
                changes: noDeltaChanges,
                previousCapture: reviewed);
            var changedFile1 = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: input.ChangedFile.ContractRevision,
                issueCaptures: [issueCapture],
                fileEvidenceCaptureId: input.ChangedFile.FileEvidenceCaptureId,
                executionRevision: input.ChangedFile.ExecutionRevision,
                changes: changedFile1Delta,
                previousCapture: reviewed);
            var whitespaceChanged = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: input.WhitespaceChanged.ContractRevision,
                issueCaptures: [issueCapture],
                fileEvidenceCaptureId: input.WhitespaceChanged.FileEvidenceCaptureId,
                executionRevision: input.WhitespaceChanged.ExecutionRevision,
                changes: whitespaceDelta,
                previousCapture: reviewed);
            var removedFile2 = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: input.RemovedFile.ContractRevision,
                issueCaptures: [issueCapture],
                fileEvidenceCaptureId: input.RemovedFile.FileEvidenceCaptureId,
                executionRevision: input.RemovedFile.ExecutionRevision,
                changes: removedFile2Delta,
                previousCapture: reviewed);
            var contractChanged = TransformIssueEvidence.CreateCapture(
                target,
                contractRevision: input.ContractChanged.ContractRevision,
                issueCaptures: [issueCapture],
                fileEvidenceCaptureId: input.ContractChanged.FileEvidenceCaptureId,
                executionRevision: input.ContractChanged.ExecutionRevision,
                changes: noDeltaChanges,
                previousCapture: reviewed);
            var refreshedWorkingDiff = ExecuteIssueEvidenceWorkingRefresh(testCase);
            var results = new StringBuilder();
            results.AppendLine($"Deltas: Initial={initialDelta.Count}, Same={noDeltaChanges.Count}, ChangedFile1={changedFile1Delta.Count}, Whitespace={whitespaceDelta.Count}, RemovedFile2={removedFile2Delta.Count}, Degraded={degradedDelta.Count}");
            AppendIssueEvidenceSummary(results, "Reviewed", reviewed, input.ReviewCaptureId);
            AppendIssueEvidenceSummary(results, "NoDelta", noDelta, input.ReviewCaptureId);
            AppendIssueEvidenceSummary(results, "ChangedFile1", changedFile1, input.ReviewCaptureId);
            AppendIssueEvidenceSummary(results, "WhitespaceChanged", whitespaceChanged, input.ReviewCaptureId);
            AppendIssueEvidenceSummary(results, "RemovedFile2", removedFile2, input.ReviewCaptureId);
            AppendIssueEvidenceSummary(results, "ContractChanged", contractChanged, input.ReviewCaptureId);
            AppendIssueEvidenceSummary(results, "WorkingRefresh", refreshedWorkingDiff, input.ReviewCaptureId);
            return results.ToString().TrimEnd();
        }

        /// <summary>
        /// Verifies pass persistence invalidates stale issue review from the immutable pass-start projection.
        /// </summary>
        private TransformIssueEvidenceCapture ExecuteIssueEvidenceWorkingRefresh(
            MarkdownScenarioCase testCase)
        {
            var fixture = CreateEngineFixture();
            var transform = fixture.Transform;
            var target = transform.GetFirstTarget();
            var contract = transform.LoadTransformContract();
            transform.SaveTransformContract(contract with {
                Scope = testCase.DeserializeInput<TransformContractScope>("working issue scope")
            });
            var authoredWorkingCapture = testCase.DeserializeInput<TransformIssueCapture>(
                "working issue capture");
            fixture.Database.RecordScopeIssueCaptures(
                transform,
                transform.ContractMetadata,
                [authoredWorkingCapture with {
                    Issues = [.. authoredWorkingCapture.Issues.Select(issue => issue with {
                        TargetId = target.Id
                    })]
                }]);
            var firstDiff = AbsolutizeIssueDiff(
                target,
                testCase.DeserializeInput<TransformCurrentFileDiff>("working first diff"));
            var input = testCase.DeserializeInput<IssueWorkingRefreshInput>("working refresh");
            var firstCapture = CreateFileEvidenceCapture(
                target,
                input.FirstCaptureId,
                input.FirstPass,
                firstDiff);
            var firstPass = testCase.DeserializeInput<TargetPassUpdate>("working first pass");
            fixture.Database.RecordTargetPass(
                transform,
                target,
                firstPass with {
                    HadChanges = true,
                    BaselineFileDiffs = [],
                    FileEvidenceCapture = firstCapture,
                    CurrentFileEvidenceCapture = firstCapture
                });
            var initialSnapshot = fixture.Database.LoadTargetExecutionSnapshot(transform, target.Id);
            var unknown = initialSnapshot.IssueEvidenceCapture with {
                CaptureId = input.UnknownCaptureId,
                Rows = [.. initialSnapshot.IssueEvidenceCapture.Rows.Select(row =>
                    MarkIssueRow(
                        row,
                        TransformIssueEvidenceStatuses.Unverified,
                        TransformIssueEvidenceCertainties.Unverified,
                        input.UnknownReason))]
            };
            fixture.Database.RecordIssueEvidenceCapture(transform, unknown);
            var finalDiff = AbsolutizeIssueDiff(
                target,
                testCase.DeserializeInput<TransformCurrentFileDiff>("working final diff"));
            var finalCapture = CreateFileEvidenceCapture(
                target,
                input.FinalCaptureId,
                input.FinalPass,
                finalDiff);
            fixture.Database.RefreshWorkingCurrentFileDiffs(
                transform,
                target,
                [finalDiff.FilePath],
                finalCapture,
                claim: null);
            fixture.Database.RecordTargetPass(
                transform,
                target,
                testCase.DeserializeInput<TargetPassUpdate>("working final pass") with {
                    HadChanges = true,
                    BaselineFileDiffs = initialSnapshot.CurrentFileDiffs,
                    FileEvidenceCapture = finalCapture,
                    CurrentFileEvidenceCapture = finalCapture
                });
            return fixture.Database.LoadTargetExecutionSnapshot(transform, target.Id).IssueEvidenceCapture;
        }

        /// <summary>
        /// Resolves an authored issue diff against the private target workspace.
        /// </summary>
        private static TransformCurrentFileDiff AbsolutizeIssueDiff(
            TransformTarget target,
            TransformCurrentFileDiff diff) =>
            diff with {
                TargetId = target.Id,
                FilePath = ResolveAuthoredScenarioPath(
                    target.WorkspaceDirectory,
                    diff.FilePath,
                    "Issue diff file path")
            };

        /// <summary>
        /// Creates file evidence from one canonical current diff.
        /// </summary>
        private static TransformFileEvidenceCapture CreateFileEvidenceCapture(
            TransformTarget target,
            string captureId,
            int pass,
            TransformCurrentFileDiff diff) =>
            new() {
                CaptureId = captureId,
                TargetId = target.Id,
                Pass = pass,
                Source = TransformFileEvidence.SourceWorkspaceDiff,
                Status = TransformFileEvidence.StatusCaptured,
                ChangedFileCount = 1,
                FinalChangeCount = 1,
                Changes = [
                    new TransformFileEvidenceChange {
                        Path = diff.FilePath,
                        ChangeType = diff.ChangeType,
                        Diff = diff.RawPatch,
                        DiffDigest = diff.DiffDigest,
                        HunksJson = diff.HunksJson,
                        AddedLineCount = diff.AddedLineCount,
                        DeletedLineCount = diff.DeletedLineCount,
                        FileSha256 = diff.FileSha256
                    }
                ]
            };

        /// <summary>
        /// Marks an issue evidence row with the requested review status.
        /// </summary>
        private static TransformIssueEvidenceRow MarkIssueRow(
            TransformIssueEvidenceRow row,
            string status,
            string certainty,
            string reason,
            IReadOnlyList<TransformIssueGroundingLocation> groundingLocations = null) =>
            row with {
                Status = status,
                EvidenceKind = TransformIssueEvidenceKinds.Review,
                Certainty = certainty,
                Reason = reason,
                ReviewMode = TransformReviewModes.Semantic,
                EvidenceFilePath = row.FilePath,
                EvidenceStartLine = row.StartLine,
                EvidenceEndLine = row.EndLine,
                ReviewExplanation = reason,
                GroundingLocations = groundingLocations ?? []
            };

        /// <summary>
        /// Appends a stable issue-evidence summary for digest comparison.
        /// </summary>
        private static void AppendIssueEvidenceSummary(
            StringBuilder results,
            string label,
            TransformIssueEvidenceCapture capture,
            string reviewCaptureId)
        {
            results.AppendLine($"# {label}");
            results.AppendLine($"Capture={NormalizeIssueEvidenceCaptureId(capture.CaptureId, reviewCaptureId)}");
            results.AppendLine($"Revision={capture.ExecutionRevision}");
            results.AppendLine($"Rows={capture.Rows.Count}");
            results.AppendLine($"Resolved={capture.ResolvedCount}");
            results.AppendLine($"Unresolved={capture.UnresolvedCount}");
            results.AppendLine($"Unverified={capture.Rows.Count(row => row.Status is TransformIssueEvidenceStatuses.Unverified)}");
            results.AppendLine($"CertUnverified={capture.UnverifiedCount}");
            results.AppendLine($"Attributes={NormalizeCarryForwardAttributes(capture.AttributesJson)}");
            foreach (var row in capture.Rows.OrderBy(row => row.IssueRowOrdinal)) {
                results.AppendLine($"  Row{row.IssueRowOrdinal}: Status={row.Status}, Certainty={row.Certainty}, Reason={row.Reason}, Review={row.ReviewMode ?? "none"}");
            }
        }

        /// <summary>
        /// Normalizes generated ids in carry-forward capture attributes.
        /// </summary>
        private static string NormalizeCarryForwardAttributes(string attributesJson)
        {
            if (string.IsNullOrWhiteSpace(attributesJson)) {
                return "none";
            }
            using var document = JsonDocument.Parse(attributesJson);
            var root = document.RootElement;
            return $"previousRevision={root.GetProperty("previousExecutionRevision").GetInt32()}, carried={root.GetProperty("carriedForwardCount").GetInt32()}, reset={root.GetProperty("resetCount").GetInt32()}";
        }

        /// <summary>
        /// Normalizes generated issue-evidence capture ids in digest output.
        /// </summary>
        private static string NormalizeIssueEvidenceCaptureId(
            string captureId,
            string reviewCaptureId) =>
            string.Equals(captureId, reviewCaptureId, StringComparison.Ordinal)
                ? captureId
                : "sec_<generated>";

        /// <summary>
        /// Authored carry-forward revisions, evidence identities, and review outcomes.
        /// </summary>
        /// <param name="Initial">The initial evidence version.</param>
        /// <param name="ReviewCaptureId">The reviewed capture identifier.</param>
        /// <param name="Reviews">The authored semantic reviews.</param>
        /// <param name="NoDelta">The unchanged-diff evidence version.</param>
        /// <param name="ChangedFile">The changed-file evidence version.</param>
        /// <param name="WhitespaceChanged">The whitespace-only changed-file evidence version.</param>
        /// <param name="RemovedFile">The removed-file evidence version.</param>
        /// <param name="ContractChanged">The changed-contract evidence version.</param>
        private sealed record IssueCarryForwardInput(
            IssueEvidenceVersionInput Initial,
            string ReviewCaptureId,
            IReadOnlyList<IssueEvidenceReviewInput> Reviews,
            IssueEvidenceVersionInput NoDelta,
            IssueEvidenceVersionInput ChangedFile,
            IssueEvidenceVersionInput WhitespaceChanged,
            IssueEvidenceVersionInput RemovedFile,
            IssueEvidenceVersionInput ContractChanged);

        /// <summary>
        /// Authored contract and execution revision for one issue evidence capture.
        /// </summary>
        /// <param name="ContractRevision">The contract revision.</param>
        /// <param name="FileEvidenceCaptureId">The file-evidence capture identifier.</param>
        /// <param name="ExecutionRevision">The execution revision.</param>
        private sealed record IssueEvidenceVersionInput(
            int ContractRevision,
            string FileEvidenceCaptureId,
            int ExecutionRevision);

        /// <summary>
        /// Authored semantic review outcome for one issue evidence row.
        /// </summary>
        /// <param name="IssueRowOrdinal">The issue row ordinal.</param>
        /// <param name="Status">The reviewed issue status.</param>
        /// <param name="Certainty">The review certainty.</param>
        /// <param name="Reason">The review reason.</param>
        /// <param name="GroundingLocations">The reviewed grounding locations.</param>
        private sealed record IssueEvidenceReviewInput(
            int IssueRowOrdinal,
            string Status,
            string Certainty,
            string Reason,
            IReadOnlyList<TransformIssueGroundingLocation> GroundingLocations);

        /// <summary>
        /// Authored evidence identities and pass ordinals for working-diff refresh.
        /// </summary>
        /// <param name="FirstCaptureId">The initial file-evidence capture identifier.</param>
        /// <param name="FirstPass">The initial pass ordinal.</param>
        /// <param name="UnknownCaptureId">The unverified issue capture identifier.</param>
        /// <param name="UnknownReason">The unverified issue reason.</param>
        /// <param name="FinalCaptureId">The final file-evidence capture identifier.</param>
        /// <param name="FinalPass">The final pass ordinal.</param>
        private sealed record IssueWorkingRefreshInput(
            string FirstCaptureId,
            int FirstPass,
            string UnknownCaptureId,
            string UnknownReason,
            string FinalCaptureId,
            int FinalPass);

        /// <summary>
        /// Authored transform issue scenario definition.
        /// </summary>
        private sealed record TransformIssueScenarioDefinition
        {
            /// <summary>
            /// Gets the issue operation.
            /// </summary>
            public string Operation { get; init; }
            /// <summary>
            /// Gets the issue import identifier.
            /// </summary>
            public string ImportId { get; init; }
        }

        /// <summary>
        /// Authored source-change settings for direct issue correlation.
        /// </summary>
        private sealed record IssueCorrelationInput
        {
            /// <summary>
            /// Gets the changed workspace-relative source path.
            /// </summary>
            public string Path { get; init; }
            /// <summary>
            /// Gets the file change type.
            /// </summary>
            public string ChangeType { get; init; }
        }
    }
}
