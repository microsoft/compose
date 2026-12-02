////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_code_shapes.cs
//
//  Abstract:
//      Transform code-shape preparation, binding, and persistence adapters.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Code-shape subject prepared for Transform persistence.
    /// </summary>
    /// <param name="SubjectHash">Context-safe subject identity.</param>
    /// <param name="Language">Language scope for comparison.</param>
    internal sealed record TransformCodeShapeSubjectRow(
        string SubjectHash,
        string Language);

    /// <summary>
    /// Named code shape prepared for Transform persistence.
    /// </summary>
    /// <param name="SubjectHash">Owning subject identity.</param>
    /// <param name="Name">Shape provider name.</param>
    /// <param name="Key">Comparable shape key.</param>
    /// <param name="Representation">Human-readable canonical shape.</param>
    internal sealed record TransformCodeShapeRow(
        string SubjectHash,
        string Name,
        string Key,
        string Representation);

    /// <summary>
    /// Revision scope for replaceable target-owned shape bindings.
    /// </summary>
    /// <param name="TargetId">Owning target.</param>
    /// <param name="ExecutionRevision">Owning target execution revision.</param>
    internal sealed record TransformCodeShapeBindingScope(
        string TargetId,
        int ExecutionRevision);

    /// <summary>
    /// Binding from a Transform entity to a persisted code-shape subject.
    /// </summary>
    /// <param name="Role">Entity role in correlation.</param>
    /// <param name="SourceId">Stable source identity.</param>
    /// <param name="SourceOrdinal">Source-local ordinal.</param>
    /// <param name="Scope">Optional target revision scope used for replacement.</param>
    /// <param name="SubjectHash">Bound subject identity.</param>
    internal sealed record TransformCodeShapeBinding(
        string Role,
        string SourceId,
        int SourceOrdinal,
        TransformCodeShapeBindingScope Scope,
        string SubjectHash);

    /// <summary>
    /// Prepared code-shape rows for one persistence operation.
    /// </summary>
    /// <param name="Subjects">New subject rows.</param>
    /// <param name="Shapes">New named shape rows.</param>
    /// <param name="Bindings">Entity bindings to insert or replace.</param>
    internal sealed record TransformPreparedCodeShapes(
        IReadOnlyList<TransformCodeShapeSubjectRow> Subjects,
        IReadOnlyList<TransformCodeShapeRow> Shapes,
        IReadOnlyList<TransformCodeShapeBinding> Bindings);

    /// <summary>
    /// Deterministic grouping evidence for one concrete edit.
    /// </summary>
    /// <param name="ChangeSignature">Complete atomic transformation signature.</param>
    /// <param name="DetectorIdentity">Direct pattern evidence identity, or null.</param>
    internal sealed record TransformPreparedEditGrouping(
        string ChangeSignature,
        string DetectorIdentity);

    /// <summary>
    /// Prepared shapes, normalized facts, and positive issue matches for one changed file.
    /// </summary>
    internal sealed record TransformPreparedFileClassification(
        TransformPreparedCodeShapes CodeShapes,
        IReadOnlyList<ChangeFactRecord> ChangeFacts,
        IReadOnlyDictionary<string, TransformPreparedEditGrouping> EditGrouping,
        IReadOnlyList<TransformIssueChangeMatch> IssueMatches,
        IReadOnlyList<TransformIssueChangeAmbiguity> IssueAmbiguities,
        FilePatternAnalysis PatternEvidence,
        long PossibleIssueEditPairCount,
        long CandidateIssueEditPairCount);

    /// <summary>
    /// Capture-scoped identity for one original issue shape set.
    /// </summary>
    /// <param name="IssueCaptureId">Owning issue capture.</param>
    /// <param name="IssueRowOrdinal">Source row ordinal within the capture.</param>
    internal sealed record TransformIssueCaptureShapeKey(
        string IssueCaptureId,
        int IssueRowOrdinal);

    /// <summary>
    /// Stable transform evidence roles used by persisted code-shape bindings.
    /// </summary>
    internal static class TransformCodeShapeRoles
    {
        /// <summary>
        /// Imported issue-location subject.
        /// </summary>
        internal const string IssueLocation = "issue-location";
        /// <summary>
        /// Observed source-form pattern occurrence.
        /// </summary>
        internal const string PatternFind = "pattern-find";
        /// <summary>
        /// Observed target-form pattern occurrence.
        /// </summary>
        internal const string PatternEnsure = "pattern-ensure";
        /// <summary>
        /// Observed forbidden-form pattern occurrence.
        /// </summary>
        internal const string PatternForbid = "pattern-forbid";
        /// <summary>
        /// Observed pattern context occurrence.
        /// </summary>
        internal const string PatternContext = "pattern-context";
        /// <summary>
        /// Before-side diff subject.
        /// </summary>
        internal const string DiffBefore = "diff-before";
        /// <summary>
        /// After-side diff subject.
        /// </summary>
        internal const string DiffAfter = "diff-after";
    }

    /// <summary>
    /// Stable deterministic evidence-correlation methods.
    /// </summary>
    internal static class TransformEvidenceCorrelationMethods
    {
        /// <summary>
        /// Authoritative issue/edit evidence produced from exact changed syntax and a local issue construct.
        /// </summary>
        internal const string ChangeFactCorrelation = "change-fact-correlation";
    }

    /// <summary>
    /// Computes and persists code shapes for pattern occurrences, original issue captures, and target-scoped diffs.
    /// Reuses the classifier and shared complete-file parses; storage is delegated to
    /// <see cref="TransformDatabase"/> so shape extraction never runs inside a write transaction, and content that
    /// was shaped in a prior iteration or revision is reused instead of recomputed.
    /// </summary>
    internal static class TransformCodeShapeStore
    {
        /// <summary>
        /// Capture-scoped issue roles replaced during pre-transform materialization.
        /// </summary>
        private static readonly IReadOnlyList<string> IssueReplaceRoles = [
            TransformCodeShapeRoles.IssueLocation
        ];

        /// <summary>
        /// Source text and entity binding prepared for shape extraction.
        /// </summary>
        /// <param name="Role">Entity role in correlation.</param>
        /// <param name="SourceId">Stable source identity.</param>
        /// <param name="Ordinal">Source-local ordinal.</param>
        /// <param name="Text">Source text to shape.</param>
        /// <param name="FilePath">Optional path used for language selection.</param>
        private readonly record struct ShapeInput(string Role, string SourceId, int Ordinal, string Text, string FilePath);

        /// <summary>
        /// Parsed subject and entity binding prepared for shape extraction.
        /// </summary>
        /// <param name="Role">Entity role in correlation.</param>
        /// <param name="SourceId">Stable source identity.</param>
        /// <param name="Ordinal">Source-local ordinal.</param>
        /// <param name="Scope">Optional target revision scope.</param>
        /// <param name="Subject">Parsed subject to shape.</param>
        private readonly record struct ShapeSubjectInput(
            string Role,
            string SourceId,
            int Ordinal,
            TransformCodeShapeBindingScope Scope,
            CodeShapeSubject Subject);

        /// <summary>
        /// Records capture-scoped issue shapes before transformation starts.
        /// </summary>
        internal static void RecordIssueShapes(
            TransformDatabase database,
            Transform transform,
            IReadOnlyList<TransformIssueCapture> captures)
        {
            var inputs = new List<ShapeInput>();
            foreach (var capture in (captures ?? []).Where(capture =>
                capture is not null
                && string.Equals(
                    capture.Status,
                    TransformIssueCapture.StatusCaptured,
                    StringComparison.OrdinalIgnoreCase))) {
                foreach (var record in (capture.Records ?? []).Where(record =>
                    record is not null
                    && !string.IsNullOrWhiteSpace(record.SourceText))) {
                    inputs.Add(new ShapeInput(
                        TransformCodeShapeRoles.IssueLocation,
                        capture.CaptureId,
                        record.RowOrdinal,
                        record.SourceText,
                        record.FilePath));
                }
            }
            RecordShapes(
                database,
                transform,
                inputs,
                IssueReplaceRoles);
        }

        /// <summary>
        /// Prepares diff shapes, normalized change facts, and positive issue matches without mutating storage.
        /// </summary>
        internal static TransformPreparedFileClassification PrepareFileClassification(
            TransformDatabase database,
            Transform transform,
            TransformTarget target,
            ClassifiedFileChange fileChange,
            IReadOnlyList<TransformIssueEvidenceRow> issues,
            IReadOnlyList<ChangePattern> patterns,
            int executionRevision)
        {
            ArgumentNullException.ThrowIfNull(target);
            var inputs = new List<ShapeSubjectInput>();
            var editItems = (fileChange?.Regions ?? [])
                .Where(item => item is not null)
                .ToList();
            var editFacts = new Dictionary<string, ExtractedEditFacts>(StringComparer.Ordinal);
            var persistedFacts = new List<ChangeFactRecord>();
            if (fileChange?.BeforeSource is not null || fileChange?.AfterSource is not null) {
                var beforeLeaves = fileChange.BeforeSource is null
                    ? []
                    : CodeSyntaxLeaves.Create(fileChange.BeforeSource);
                var afterLeaves = fileChange.AfterSource is null
                    ? []
                    : CodeSyntaxLeaves.Create(fileChange.AfterSource);
                var sourceId = CreateDiffSourceId(
                    target.Id,
                    fileChange.WorkspacePath,
                    executionRevision);
                foreach (var item in editItems) {
                    if (fileChange.BeforeSource is not null
                        && item.Region.OldCount > 0) {
                        inputs.Add(new ShapeSubjectInput(
                            TransformCodeShapeRoles.DiffBefore,
                            sourceId,
                            item.Entry.Index,
                            new TransformCodeShapeBindingScope(
                                target.Id,
                                executionRevision),
                            new CodeShapeSubject(
                                fileChange.BeforeSource,
                                item.Region.OldStart,
                                item.Region.OldStart
                                    + item.Region.OldCount
                                    - 1)));
                    }
                    if (fileChange.AfterSource is not null
                        && item.Region.NewCount > 0) {
                        inputs.Add(new ShapeSubjectInput(
                            TransformCodeShapeRoles.DiffAfter,
                            sourceId,
                            item.Entry.Index,
                            new TransformCodeShapeBindingScope(
                                target.Id,
                                executionRevision),
                            new CodeShapeSubject(
                                fileChange.AfterSource,
                                item.Region.NewStart,
                                item.Region.NewStart
                                    + item.Region.NewCount
                                    - 1)));
                    }
                    var preparedFacts = ChangeFactExtractor.Extract(
                        item.Entry.EditKey,
                        item.Region,
                        fileChange.BeforeSource,
                        fileChange.AfterSource,
                        beforeLeaves,
                        afterLeaves);
                    editFacts[item.Entry.EditKey] = preparedFacts;
                    persistedFacts.AddRange(preparedFacts.Persisted);
                }
            }
            var patternEvidence = ChangePatternAnalyzer.Analyze(
                target,
                fileChange,
                patterns,
                editFacts);
            foreach (var occurrence in patternEvidence.Occurrences) {
                inputs.Add(new ShapeSubjectInput(
                    PatternShapeRole(occurrence.Occurrence.FormRole),
                    occurrence.Occurrence.OccurrenceId,
                    0,
                    new TransformCodeShapeBindingScope(
                        target.Id,
                        executionRevision),
                    occurrence.Subject));
            }
            var correlations = TransformIssueChangeCorrelator.Correlate(
                fileChange?.BeforeSource,
                issues,
                editFacts);
            return new TransformPreparedFileClassification(
                PrepareSubjects(database, transform, inputs),
                persistedFacts,
                CreateEditGrouping(editItems, editFacts, patternEvidence),
                correlations.Matches,
                correlations.Ambiguities,
                patternEvidence,
                correlations.PossiblePairCount,
                correlations.CandidatePairCount);
        }

        /// <summary>
        /// Builds complete fact signatures and direct pattern identities for edit grouping.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformPreparedEditGrouping> CreateEditGrouping(
            IReadOnlyList<ClassifiedEditRegion> editItems,
            IReadOnlyDictionary<string, ExtractedEditFacts> editFacts,
            FilePatternAnalysis patternEvidence)
        {
            var patternIdentityByEdit = (patternEvidence?.Instances ?? [])
                .Where(instance => !string.IsNullOrWhiteSpace(instance?.EditKey))
                .GroupBy(instance => instance.EditKey, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => string.Join(
                        '\u001f',
                        group
                            .Select(instance => string.Join(
                                ':',
                                instance.PatternId,
                                instance.Status,
                                instance.Reason))
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(value => value, StringComparer.Ordinal)),
                    StringComparer.Ordinal);
            return (editItems ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item?.Entry?.EditKey))
                .ToDictionary(
                    item => item.Entry.EditKey,
                    item => new TransformPreparedEditGrouping(
                        editFacts.GetValueOrDefault(item.Entry.EditKey)?.GroupingSignature,
                        patternIdentityByEdit.GetValueOrDefault(item.Entry.EditKey)),
                    StringComparer.Ordinal);
        }

        /// <summary>
        /// Maps one occurrence form role to its persisted shape-binding role.
        /// </summary>
        private static string PatternShapeRole(string role) =>
            role switch {
                ChangePattern.FormRoleSource => TransformCodeShapeRoles.PatternFind,
                ChangePattern.FormRoleTarget => TransformCodeShapeRoles.PatternEnsure,
                ChangePattern.FormRoleForbidden => TransformCodeShapeRoles.PatternForbid,
                _ => TransformCodeShapeRoles.PatternContext
            };

        /// <summary>
        /// Creates the stable source id shared by current diff shape bindings and edit occurrences.
        /// </summary>
        internal static string CreateDiffSourceId(
            string targetId,
            string path,
            int executionRevision) =>
            string.Join('\u001f',
                targetId.TrimToNull() ?? string.Empty,
                executionRevision.ToString(CultureInfo.InvariantCulture),
                path.TrimToNull() ?? string.Empty);

        /// <summary>
        /// Computes shapes only for content missing from storage, then persists the new rows and bindings
        /// in one storage transaction.
        /// </summary>
        private static void RecordShapes(
            TransformDatabase database,
            Transform transform,
            IReadOnlyList<ShapeInput> inputs,
            IReadOnlyList<string> replaceRoles)
        {
            var prepared = PrepareShapes(database, transform, inputs);
            database.PersistCodeShapes(
                transform,
                prepared.Subjects,
                prepared.Shapes,
                prepared.Bindings,
                replaceRoles);
        }

        /// <summary>
        /// Prepares shapes while reusing subjects already present in the store.
        /// </summary>
        private static TransformPreparedCodeShapes PrepareShapes(
            TransformDatabase database,
            Transform transform,
            IReadOnlyList<ShapeInput> inputs)
        {
            ArgumentNullException.ThrowIfNull(database, nameof(database));
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var subjects = new List<ShapeSubjectInput>();
            foreach (var input in inputs ?? []) {
                if (string.IsNullOrWhiteSpace(input.Text)) {
                    continue;
                }
                var syntax = CodeParsing.ParseSnippet(
                    input.FilePath,
                    input.Text);
                var source = new CodeShapeSource(
                    syntax,
                    input.Text);
                subjects.Add(new ShapeSubjectInput(
                    input.Role,
                    input.SourceId,
                    input.Ordinal,
                    null,
                    new CodeShapeSubject(
                        source,
                        1,
                        source.LineCount)));
            }
            return PrepareSubjects(
                database,
                transform,
                subjects);
        }

        /// <summary>
        /// Prepares shapes over shared parsed subjects while reusing persisted subjects.
        /// </summary>
        private static TransformPreparedCodeShapes PrepareSubjects(
            TransformDatabase database,
            Transform transform,
            IReadOnlyList<ShapeSubjectInput> inputs)
        {
            ArgumentNullException.ThrowIfNull(database, nameof(database));
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var pending = (inputs ?? [])
                .Where(input => input.Subject?.HasNonWhitespaceText == true)
                .Select(input => (
                    Input: input,
                    SubjectHash: CodeShapeExtraction.SubjectHash(
                        input.Subject)))
                .ToList();
            if (pending.Count == 0) {
                return new TransformPreparedCodeShapes([], [], []);
            }
            var available = database.LoadExistingCodeShapeNames(
                    transform,
                    [.. pending.Select(item => item.SubjectHash)])
                .ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.ToHashSet(StringComparer.Ordinal),
                    StringComparer.Ordinal);
            var attempted = new HashSet<string>(StringComparer.Ordinal);
            var storedSubjects = new List<TransformCodeShapeSubjectRow>();
            var storedShapes = new List<TransformCodeShapeRow>();
            var bindings = new List<TransformCodeShapeBinding>();
            foreach (var (input, subjectHash) in pending) {
                if (!available.TryGetValue(subjectHash, out var names)
                    && attempted.Add(subjectHash)) {
                    var shapes = CodeShapeExtraction.CreateSet(
                        input.Subject);
                    storedSubjects.Add(new TransformCodeShapeSubjectRow(
                        subjectHash,
                        shapes.Language));
                    storedShapes.AddRange(shapes.Shapes.Select(shape =>
                        new TransformCodeShapeRow(
                            subjectHash,
                            shape.Name,
                            shape.Key,
                            shape.Representation)));
                    names = shapes.Shapes
                        .Select(shape => shape.Name)
                        .ToHashSet(StringComparer.Ordinal);
                    available.Add(subjectHash, names);
                }
                if (names is not null) {
                    bindings.Add(new TransformCodeShapeBinding(
                        input.Role,
                        input.SourceId,
                        input.Ordinal,
                        input.Scope,
                        subjectHash));
                }
            }
            return new TransformPreparedCodeShapes(
                storedSubjects,
                storedShapes,
                bindings);
        }
    }
}
