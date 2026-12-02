////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      database/transform_classification_database.cs
//
//  Abstract:
//      Edit-group, correlation, code-shape, and semantic classification persistence.
//

using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Compose.ChangeAnalysis;
using Compose.CodeAnalysis;
using Compose.Logging;
using Compose.Utils;
using Microsoft.Data.Sqlite;

namespace Compose.Transforms
{
    /// <summary>
    /// Edit-group, correlation, code-shape, and semantic classification persistence.
    /// </summary>
    internal sealed partial class TransformDatabase
    {
        /// <summary>
        /// Shared ordered projection for normalized change-fact readers.
        /// </summary>
        private const string ChangeFactColumnProjection = """
            f.target_id,
            f.edit_key,
            f.fact_id,
            f.ordinal,
            f.kind,
            f.atom_kind,
            f.extraction_method,
            f.before_start_line,
            f.before_start_column,
            f.before_end_line,
            f.before_end_column,
            f.after_start_line,
            f.after_start_column,
            f.after_end_line,
            f.after_end_column,
            f.before_anchor_line,
            f.before_anchor_column,
            f.before_owner_kind,
            f.before_owner_start_line,
            f.before_owner_start_column,
            f.before_owner_end_line,
            f.before_owner_end_column,
            f.after_owner_kind,
            f.after_owner_start_line,
            f.after_owner_start_column,
            f.after_owner_end_line,
            f.after_owner_end_column
            """;

        /// <summary>
        /// Creates generic, content-addressed code shapes and their per-entity bindings.
        /// </summary>
        private static void CreateCodeShapeSchema(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS code_shape_subjects (
                    transform_id TEXT NOT NULL,
                    subject_hash TEXT NOT NULL,
                    language TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, subject_hash),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS code_shapes (
                    transform_id TEXT NOT NULL,
                    subject_hash TEXT NOT NULL,
                    name TEXT NOT NULL,
                    shape_key TEXT NOT NULL,
                    representation TEXT NOT NULL,
                    PRIMARY KEY (transform_id, subject_hash, name),
                    FOREIGN KEY (transform_id, subject_hash)
                        REFERENCES code_shape_subjects(transform_id, subject_hash)
                        ON DELETE CASCADE
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS code_shape_bindings (
                    transform_id TEXT NOT NULL,
                    role TEXT NOT NULL,
                    source_id TEXT NOT NULL,
                    source_ordinal INTEGER NOT NULL,
                    target_id TEXT NULL,
                    execution_revision INTEGER NULL,
                    subject_hash TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (transform_id, role, source_id, source_ordinal),
                    FOREIGN KEY (transform_id, subject_hash)
                        REFERENCES code_shape_subjects(transform_id, subject_hash)
                        ON DELETE CASCADE,
                    CHECK (
                        (target_id IS NULL AND execution_revision IS NULL)
                        OR (target_id IS NOT NULL AND execution_revision IS NOT NULL)
                    )
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_code_shape_bindings_subject
                ON code_shape_bindings(transform_id, subject_hash);
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_code_shape_bindings_target_revision
                ON code_shape_bindings(
                    transform_id,
                    target_id COLLATE NOCASE,
                    execution_revision,
                    role)
                WHERE target_id IS NOT NULL;
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_code_shapes_lookup
                ON code_shapes(transform_id, name, shape_key, subject_hash);
                """);
        }

        /// <summary>
        /// Creates the change-correlation tables. A target's changes are grouped into edit groups and their member
        /// edits. Rows are a per-target projection: replaced whenever a target's groups are recomputed, never an
        /// append-per-iteration log. A syntactic group with both sides empty is legitimate for rename, literal, and
        /// whitespace changes, so there is no non-empty-side constraint. The transform-wide view is
        /// a read-time GROUP BY on the content-addressed id.
        /// </summary>
        private static void CreateCorrelationSchema(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS edit_group (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    id TEXT NOT NULL,
                    shape_name TEXT NOT NULL,
                    removed TEXT NULL,
                    added TEXT NULL,
                    PRIMARY KEY (transform_id, target_id, id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS edit (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    edit_key TEXT NOT NULL,
                    edit_group_id TEXT NOT NULL,
                    file TEXT NOT NULL,
                    execution_revision INTEGER NOT NULL,
                    source_revision INTEGER NOT NULL,
                    hunk_index INTEGER NOT NULL,
                    old_start INTEGER NOT NULL,
                    old_count INTEGER NOT NULL,
                    new_start INTEGER NOT NULL,
                    new_count INTEGER NOT NULL,
                    PRIMARY KEY (transform_id, target_id, edit_key),
                    FOREIGN KEY (transform_id, target_id, edit_group_id) REFERENCES edit_group(transform_id, target_id, id) ON DELETE CASCADE
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_edit_target_file
                ON edit(
                    transform_id,
                    target_id COLLATE NOCASE,
                    file COLLATE NOCASE,
                    hunk_index,
                    old_start,
                    new_start,
                    edit_key);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE edit_code_fact (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    edit_key TEXT NOT NULL,
                    fact_id TEXT NOT NULL,
                    ordinal INTEGER NOT NULL,
                    kind TEXT NOT NULL,
                    atom_kind TEXT NOT NULL,
                    extraction_method TEXT NOT NULL,
                    before_start_line INTEGER NULL,
                    before_start_column INTEGER NULL,
                    before_end_line INTEGER NULL,
                    before_end_column INTEGER NULL,
                    after_start_line INTEGER NULL,
                    after_start_column INTEGER NULL,
                    after_end_line INTEGER NULL,
                    after_end_column INTEGER NULL,
                    before_anchor_line INTEGER NULL,
                    before_anchor_column INTEGER NULL,
                    before_owner_kind TEXT NULL,
                    before_owner_start_line INTEGER NULL,
                    before_owner_start_column INTEGER NULL,
                    before_owner_end_line INTEGER NULL,
                    before_owner_end_column INTEGER NULL,
                    after_owner_kind TEXT NULL,
                    after_owner_start_line INTEGER NULL,
                    after_owner_start_column INTEGER NULL,
                    after_owner_end_line INTEGER NULL,
                    after_owner_end_column INTEGER NULL,
                    PRIMARY KEY (transform_id, target_id, edit_key, fact_id),
                    UNIQUE (transform_id, target_id, edit_key, ordinal),
                    FOREIGN KEY (transform_id, target_id, edit_key)
                        REFERENCES edit(transform_id, target_id, edit_key)
                        ON DELETE CASCADE,
                    CHECK (kind IN ('insert', 'delete', 'replace')),
                    CHECK (atom_kind IN ('identifier', 'number', 'literal', 'operator', 'delimiter', 'comment', 'whitespace', 'other')),
                    CHECK (extraction_method IN ('syntactic', 'lexical', 'diff'))
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_edit_code_fact_location
                ON edit_code_fact(
                    transform_id,
                    target_id COLLATE NOCASE,
                    edit_key,
                    ordinal);
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_edit_code_fact_id
                ON edit_code_fact(
                    transform_id,
                    fact_id,
                    target_id COLLATE NOCASE,
                    edit_key);
                """);
            // Generic per-target evidence-correlation projection: one row per (edit, evidence) correlation edge.
            // New evidence kinds (pattern, code-shape) are new rows via evidence_kind/method, never new tables.
            ExecuteNonQuery(connection, """
                CREATE TABLE IF NOT EXISTS edit_evidence (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    edge_id INTEGER NOT NULL,
                    edit_key TEXT NOT NULL,
                    evidence_kind TEXT NOT NULL,
                    evidence_id TEXT NOT NULL,
                    evidence_instance_id TEXT NULL,
                    evidence_role TEXT NULL,
                    fact_id TEXT NULL,
                    diff_side TEXT NOT NULL,
                    capture_id TEXT NULL,
                    post_fix_line INTEGER NULL,
                    method TEXT NOT NULL,
                    PRIMARY KEY (transform_id, target_id, edge_id),
                    FOREIGN KEY (transform_id, target_id, edit_key)
                        REFERENCES edit(transform_id, target_id, edit_key)
                        ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, target_id, edit_key, fact_id)
                        REFERENCES edit_code_fact(transform_id, target_id, edit_key, fact_id)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE issue_change_attribution (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    issue_capture_id TEXT NOT NULL,
                    issue_row_ordinal INTEGER NOT NULL,
                    execution_revision INTEGER NOT NULL,
                    source_revision INTEGER NOT NULL,
                    status TEXT NOT NULL,
                    candidate_count INTEGER NOT NULL,
                    PRIMARY KEY (
                        transform_id,
                        target_id,
                        issue_capture_id,
                        issue_row_ordinal),
                    FOREIGN KEY (transform_id, target_id)
                        REFERENCES targets(transform_id, target_id)
                        ON DELETE CASCADE,
                    CHECK (status IN ('ambiguous')),
                    CHECK (candidate_count > 1)
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE pattern_change_instance (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    pattern_id TEXT NOT NULL,
                    edit_key TEXT NULL,
                    source_revision INTEGER NOT NULL,
                    status TEXT NOT NULL,
                    reason_code TEXT NOT NULL,
                    file TEXT NOT NULL,
                    PRIMARY KEY (
                        transform_id,
                        target_id,
                        instance_id),
                    FOREIGN KEY (
                        transform_id,
                        target_id,
                        edit_key)
                        REFERENCES edit(
                            transform_id,
                            target_id,
                            edit_key)
                        ON DELETE CASCADE,
                    CHECK (status IN (
                        'resolved',
                        'unresolved',
                        'unverified'))
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_pattern_change_instance_pattern
                ON pattern_change_instance(
                    transform_id,
                    pattern_id COLLATE NOCASE,
                    target_id COLLATE NOCASE,
                    source_revision);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE pattern_change_occurrence (
                    transform_id TEXT NOT NULL,
                    target_id TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    occurrence_id TEXT NOT NULL,
                    pattern_id TEXT NOT NULL,
                    form_name TEXT NOT NULL,
                    form_role TEXT NOT NULL,
                    diff_side TEXT NOT NULL,
                    file TEXT NOT NULL,
                    start_line INTEGER NOT NULL,
                    start_column INTEGER NOT NULL,
                    end_line INTEGER NOT NULL,
                    end_column INTEGER NOT NULL,
                    edit_key TEXT NULL,
                    fact_id TEXT NULL,
                    PRIMARY KEY (
                        transform_id,
                        target_id,
                        instance_id,
                        occurrence_id),
                    FOREIGN KEY (
                        transform_id,
                        target_id,
                        instance_id)
                        REFERENCES pattern_change_instance(
                            transform_id,
                            target_id,
                            instance_id)
                        ON DELETE CASCADE,
                    FOREIGN KEY (
                        transform_id,
                        target_id,
                        edit_key)
                        REFERENCES edit(
                            transform_id,
                            target_id,
                            edit_key)
                        ON DELETE CASCADE,
                    FOREIGN KEY (
                        transform_id,
                        target_id,
                        edit_key,
                        fact_id)
                        REFERENCES edit_code_fact(
                            transform_id,
                            target_id,
                            edit_key,
                            fact_id),
                    CHECK (diff_side IN ('old', 'new')),
                    CHECK (start_line > 0),
                    CHECK (start_column > 0),
                    CHECK (end_line >= start_line),
                    CHECK (end_column > 0)
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_pattern_change_occurrence_instance
                ON pattern_change_occurrence(
                    transform_id,
                    target_id COLLATE NOCASE,
                    instance_id,
                    diff_side,
                    start_line,
                    start_column);
                """);
        }

        /// <summary>
        /// Creates transform-scoped semantic hierarchy and edit-group classification storage.
        /// </summary>
        private static void CreateSemanticClassificationSchema(SqliteConnection connection)
        {
            ExecuteNonQuery(connection, """
                CREATE TABLE semantic_classification_state (
                    transform_id TEXT NOT NULL PRIMARY KEY,
                    iteration_id INTEGER NULL,
                    input_hash TEXT NULL,
                    hierarchy_input_hash TEXT NULL,
                    status TEXT NOT NULL,
                    edit_group_count INTEGER NOT NULL,
                    classified_edit_group_count INTEGER NOT NULL,
                    semantic_group_count INTEGER NOT NULL,
                    reason TEXT NULL,
                    started_at TEXT NULL,
                    completed_at TEXT NULL,
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    CHECK (status IN ('completed', 'partial')),
                    CHECK (edit_group_count >= 0),
                    CHECK (classified_edit_group_count >= 0 AND classified_edit_group_count <= edit_group_count),
                    CHECK (semantic_group_count >= 0)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE semantic_groups (
                    transform_id TEXT NOT NULL,
                    id TEXT NOT NULL,
                    parent_id TEXT NULL,
                    label TEXT NOT NULL,
                    description TEXT NULL,
                    PRIMARY KEY (transform_id, id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, parent_id) REFERENCES semantic_groups(transform_id, id),
                    CHECK (id LIKE 'semantic-group:%'),
                    CHECK (parent_id IS NULL OR parent_id LIKE 'semantic-group:%'),
                    CHECK (parent_id IS NULL OR parent_id <> id)
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_semantic_groups_parent
                ON semantic_groups(transform_id, parent_id);
                """);
            ExecuteNonQuery(connection, """
                CREATE TABLE semantic_classifications (
                    transform_id TEXT NOT NULL,
                    edit_group_id TEXT NOT NULL,
                    input_hash TEXT NOT NULL,
                    semantic_group_id TEXT NOT NULL,
                    change_label TEXT NOT NULL,
                    rationale TEXT NOT NULL,
                    PRIMARY KEY (transform_id, edit_group_id),
                    FOREIGN KEY (transform_id) REFERENCES transforms(id) ON DELETE CASCADE,
                    FOREIGN KEY (transform_id, semantic_group_id) REFERENCES semantic_groups(transform_id, id),
                    CHECK (semantic_group_id LIKE 'semantic-group:%')
                );
                """);
            ExecuteNonQuery(connection, """
                CREATE INDEX idx_semantic_classifications_group
                ON semantic_classifications(transform_id, semantic_group_id);
                """);
        }

        /// <summary>
        /// Recomputes a target's edit-group projection from current diffs; rows are replaced, never appended.
        /// </summary>
        /// <param name="transform">Transform owning the projection.</param>
        /// <param name="target">Target whose diffs are classified.</param>
        /// <param name="claim">Optional queue claim authorizing the projection update.</param>
        internal TransformClassificationCorrelationSummary MaterializeTargetEditGroups(
            Transform transform,
            TransformTarget target,
            TransformQueueClaim claim = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(target, nameof(target));
            var snapshot = LoadTargetExecutionSnapshot(transform, target.Id);
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            var issueCapture = LoadLatestIssueEvidenceCaptures(
                    connection,
                    transaction: null,
                    transform.Id,
                    [target.Id])
                .GetValueOrDefault(target.Id);
            using var preparation = new TargetEditGroupPreparation(
                this, connection, transform, target, snapshot.ExecutionRevision, issueCapture?.Rows);
            foreach (var change in ReadCurrentFileChanges(target.WorkspaceDirectory, snapshot.CurrentFileDiffs)) {
                preparation.AddFileChange(change);
            }
            var editGroups = preparation.BuildEditGroups();
            using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable)) {
                AcquireTransformWriteLock(connection, transaction, transform.Id);
                ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
                VerifyClassificationExecutionRevision(connection, transaction, transform.Id, target.Id, snapshot.ExecutionRevision);
                preparation.Publish(transaction, editGroups, issueCapture, snapshot.State?.SourceRevision ?? 0);
                transaction.Commit();
            }
            return preparation.CreateSummary(
                editGroups, issueCapture,
                snapshot.CurrentFileDiffs.Count,
                snapshot.CurrentFileDiffs.Sum(file => CountDiffHunks(file.RawPatch)),
                snapshot.CurrentFileDiffs.Sum(file => file.AddedLineCount),
                snapshot.CurrentFileDiffs.Sum(file => file.DeletedLineCount));
        }

        /// <summary>
        /// Classifies each file during capture, then atomically publishes the verified capture and its analysis.
        /// </summary>
        internal async Task<TransformClassificationCorrelationSummary> MaterializeExistingChangesAsync(
            Transform transform,
            TransformTarget target,
            Func<Action<FileChange>, Task<TransformFileEvidenceCapture>> captureChanges,
            TransformQueueClaim claim = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(transform);
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(captureChanges);
            cancellationToken.ThrowIfCancellationRequested();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            int expectedRevision;
            int executionRevision;
            TransformIssueEvidenceCapture issueCapture;
            using (var snapshot = BeginReadSnapshot(connection)) {
                expectedRevision = LoadCurrentTargetExecutionRevision(connection, null, transform.Id, target.Id);
                executionRevision = QueryNextTargetExecutionRevision(connection, null, transform.Id, target.Id);
                issueCapture = CreateExistingChangeIssueEvidence(connection, transform, target, executionRevision)
                    ?? LoadLatestIssueEvidenceCaptures(connection, null, transform.Id, [target.Id]).GetValueOrDefault(target.Id);
                snapshot.Commit();
            }
            using var preparation = new TargetEditGroupPreparation(
                this, connection, transform, target, executionRevision, issueCapture?.Rows, cancellationToken);
            var capture = await captureChanges(preparation.AddFileChange);
            cancellationToken.ThrowIfCancellationRequested();
            var editGroups = preparation.BuildEditGroups();
            using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable)) {
                AcquireTransformWriteLock(connection, transaction, transform.Id);
                ValidateExecutionClaim(connection, transaction, transform.Id, target.Id, claim);
                VerifyClassificationExecutionRevision(connection, transaction, transform.Id, target.Id, expectedRevision);
                var saved = RecordExistingChanges(connection, transaction, transform, target, capture);
                if (saved.ExecutionRevision != executionRevision) {
                    throw new InvalidOperationException(
                        $"Target `{target.Id}` execution history changed while existing changes were being analyzed.");
                }
                var savedIssues = LoadLatestIssueEvidenceCaptures(
                    connection, transaction, transform.Id, [target.Id]).GetValueOrDefault(target.Id);
                if (issueCapture?.IssueCaptureId != savedIssues?.IssueCaptureId
                    || issueCapture?.ContractRevision != savedIssues?.ContractRevision) {
                    throw new InvalidOperationException(
                        $"Target `{target.Id}` issue workset changed while existing changes were being analyzed. Retry the review.");
                }
                preparation.Publish(transaction, editGroups, savedIssues, saved.State.SourceRevision);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                issueCapture = savedIssues;
            }
            ApplyPersistedRootState(connection, transform);
            return preparation.CreateSummary(
                editGroups, issueCapture,
                capture.Changes.Count,
                capture.Changes.Sum(file => CountDiffHunks(file.Diff)),
                capture.Changes.Sum(file => file.AddedLineCount),
                capture.Changes.Sum(file => file.DeletedLineCount));
        }

        /// <summary>
        /// Verifies that no execution update displaced the state used to prepare classification.
        /// </summary>
        private static void VerifyClassificationExecutionRevision(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            int expectedRevision)
        {
            if (LoadCurrentTargetExecutionRevision(connection, transaction, transformId, targetId) != expectedRevision) {
                throw new InvalidOperationException(
                    $"Target `{targetId}` execution revision changed while classification was being prepared.");
            }
        }

        /// <summary>
        /// Retains derived evidence, not full source or syntax trees, between files.
        /// </summary>
        private sealed class TargetEditGroupPreparation : IDisposable
        {
            /// <summary>
            /// Store used to resolve persisted classification evidence.
            /// </summary>
            private readonly TransformDatabase database;

            /// <summary>
            /// Caller-owned connection holding the temporary shape tables.
            /// </summary>
            private readonly SqliteConnection connection;

            /// <summary>
            /// Transform supplying the contract and evidence identity.
            /// </summary>
            private readonly Transform transform;

            /// <summary>
            /// Target owning the prepared classification.
            /// </summary>
            private readonly TransformTarget target;

            /// <summary>
            /// Revision that prepared shape bindings must reference when published.
            /// </summary>
            private readonly int executionRevision;

            /// <summary>
            /// Issue locations selected before file analysis begins.
            /// </summary>
            private readonly IReadOnlyList<TransformIssueEvidenceRow> issueRows;

            /// <summary>
            /// Pattern definitions shared by all files in this preparation.
            /// </summary>
            private readonly IReadOnlyList<ChangePattern> patterns;

            /// <summary>
            /// Workspace aliases used to associate issues with changed files.
            /// </summary>
            private readonly TransformIssueReviewPathContext pathContext;

            /// <summary>
            /// Cancellation checked before file analysis and publication.
            /// </summary>
            private readonly CancellationToken cancellationToken;

            /// <summary>
            /// Incremental groups retaining edit shapes, not parsed files.
            /// </summary>
            private readonly EditGrouping.Accumulator accumulator = EditGrouping.CreateAccumulator();

            /// <summary>
            /// Derived change facts awaiting publication.
            /// </summary>
            private readonly List<ChangeFactRecord> changeFacts = [];

            /// <summary>
            /// Issue-to-change matches awaiting publication.
            /// </summary>
            private readonly List<TransformIssueChangeMatch> issueMatches = [];

            /// <summary>
            /// Ambiguous issue correlations retained for review.
            /// </summary>
            private readonly List<TransformIssueChangeAmbiguity> issueAmbiguities = [];

            /// <summary>
            /// Detected pattern instances awaiting publication.
            /// </summary>
            private readonly List<ChangePatternInstance> patternInstances = [];

            /// <summary>
            /// Issue/edit pairs before correlation candidate filtering.
            /// </summary>
            private long possibleIssueEditPairCount;

            /// <summary>
            /// Issue/edit pairs selected for correlation.
            /// </summary>
            private long candidateIssueEditPairCount;

            /// <summary>
            /// Initializes per-target preparation on a caller-owned connection.
            /// </summary>
            internal TargetEditGroupPreparation(
                TransformDatabase database,
                SqliteConnection connection,
                Transform transform,
                TransformTarget target,
                int executionRevision,
                IReadOnlyList<TransformIssueEvidenceRow> issueRows,
                CancellationToken cancellationToken = default)
            {
                this.database = database;
                this.connection = connection;
                this.transform = transform;
                this.target = target;
                this.executionRevision = executionRevision;
                this.issueRows = issueRows;
                this.cancellationToken = cancellationToken;
                patterns = transform.LoadTransformPatterns();
                pathContext = new TransformIssueReviewPathContext(target.WorkspaceDirectory, target.ProjectPath);
                CreateCodeShapeStagingTables(connection);
            }

            /// <summary>
            /// Analyzes one file and stages derived evidence without retaining its full source.
            /// </summary>
            internal void AddFileChange(FileChange change)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var fileChange in FileChangeAnalyzer.Analyze([change])) {
                    var preparedFile = TransformCodeShapeStore.PrepareFileClassification(
                        database, transform, target, fileChange,
                        IssuesForFile(fileChange, issueRows, pathContext), patterns, executionRevision);
                    foreach (var item in fileChange.Regions) {
                        var grouping = preparedFile.EditGrouping.GetValueOrDefault(item.Entry.EditKey);
                        accumulator.Add(new EditObservation(
                            item.Entry.EditKey,
                            item.Entry.BeforeShape,
                            item.Entry.AfterShape,
                            fileChange.PatchPath,
                            item.Entry.HunkIndex,
                            item.Entry.OldStart,
                            item.Entry.OldCount,
                            item.Entry.NewStart,
                            item.Entry.NewCount) {
                            OldChangedLines = item.Entry.RemovedLineNumbers,
                            NewChangedLines = item.Entry.AddedLineNumbers,
                            Kind = item.Entry.EditKind,
                            ChangeSignature = grouping?.ChangeSignature,
                            DetectorIdentity = grouping?.DetectorIdentity,
                            ScopeId = target.Id
                        });
                    }
                    StageCodeShapes(connection, preparedFile.CodeShapes);
                    changeFacts.AddRange(preparedFile.ChangeFacts);
                    issueMatches.AddRange(preparedFile.IssueMatches);
                    issueAmbiguities.AddRange(preparedFile.IssueAmbiguities);
                    patternInstances.AddRange(preparedFile.PatternEvidence.Instances);
                    possibleIssueEditPairCount += preparedFile.PossibleIssueEditPairCount;
                    candidateIssueEditPairCount += preparedFile.CandidateIssueEditPairCount;
                }
            }

            /// <summary>
            /// Builds ordered edit groups before entering the publication transaction.
            /// </summary>
            internal IReadOnlyList<EditGroup> BuildEditGroups() => accumulator.Build();

            /// <summary>
            /// Replaces the target projection inside the caller's guarded transaction.
            /// </summary>
            internal void Publish(
                SqliteTransaction transaction,
                IReadOnlyList<EditGroup> editGroups,
                TransformIssueEvidenceCapture issueCapture,
                int sourceRevision)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DeleteTargetCodeShapeBindings(connection, transaction, transform.Id, target.Id);
                PersistStagedCodeShapes(connection, transaction, transform.Id);
                ReplaceTargetEditGroups(
                    connection, transaction, transform.Id, target.Id,
                    editGroups, issueCapture, changeFacts, issueMatches, issueAmbiguities, patternInstances,
                    executionRevision, sourceRevision);
                DeleteOrphanedCodeShapeSubjects(connection, transaction, transform.Id);
            }

            /// <summary>
            /// Combines prepared counts with published evidence statistics.
            /// </summary>
            internal TransformClassificationCorrelationSummary CreateSummary(
                IReadOnlyList<EditGroup> editGroups,
                TransformIssueEvidenceCapture issueCapture,
                int fileCount,
                int diffCount,
                int addedLineCount,
                int deletedLineCount)
            {
                var edges = ReadEvidenceEdges(connection, null, transform.Id, targetId: target.Id);
                var relations = BuildDerivedEvidenceRelations(edges);
                using var shapeCommand = connection.CreateCommand();
                shapeCommand.CommandText = "SELECT COUNT(*) FROM code_shapes WHERE transform_id = $transform_id;";
                AddParameter(shapeCommand, "$transform_id", transform.Id);
                var shapeCount = Convert.ToInt32(shapeCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
                using var bindingCommand = connection.CreateCommand();
                bindingCommand.CommandText = "SELECT COUNT(*) FROM code_shape_bindings WHERE transform_id = $transform_id;";
                AddParameter(bindingCommand, "$transform_id", transform.Id);
                var shapeBindingCount = Convert.ToInt32(bindingCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
                var rows = issueCapture?.Rows ?? [];
                var matchedIssueIds = edges
                    .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.Ordinal))
                    .Select(edge => edge.EvidenceId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var matchedIssueCount = rows.Count(row =>
                    matchedIssueIds.Contains(row.IssueId ?? string.Empty)
                    || matchedIssueIds.Contains(row.Fingerprint ?? string.Empty));
                return new TransformClassificationCorrelationSummary(
                    executionRevision, fileCount, diffCount, addedLineCount, deletedLineCount,
                    editGroups.Sum(group => group.Edits?.Count ?? 0), editGroups.Count,
                    shapeCount, shapeBindingCount, 0, edges.Count,
                    edges.Count(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.Ordinal)),
                    edges.Count(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Pattern, StringComparison.Ordinal)),
                    matchedIssueCount, Math.Max(0, rows.Count - matchedIssueCount), relations.Count,
                    possibleIssueEditPairCount, candidateIssueEditPairCount, issueMatches.Count, issueAmbiguities.Count);
            }

            /// <summary>
            /// Drops temporary staging tables without closing the caller's connection.
            /// </summary>
            public void Dispose() => DropCodeShapeStagingTables(connection);
        }

        /// <summary>
        /// Loads ordinary execution source lazily so analysis retains only one current file at a time.
        /// </summary>
        private static IEnumerable<FileChange> ReadCurrentFileChanges(
            string workspaceDirectory,
            IReadOnlyList<TransformCurrentFileDiff> currentDiffs)
        {
            foreach (var diff in currentDiffs) {
                if (string.IsNullOrWhiteSpace(diff.RawPatch)) continue;
                var path = string.IsNullOrWhiteSpace(diff.FilePath)
                    ? null
                    : Path.GetFullPath(Path.Combine(workspaceDirectory, diff.FilePath));
                yield return new FileChange {
                    WorkspacePath = diff.FilePath,
                    ChangeKind = diff.ChangeType,
                    RawPatch = diff.RawPatch,
                    AfterSourceText = diff.ChangeType is FileChangeKind.Deleted
                        ? string.Empty
                        : File.Exists(path) ? File.ReadAllText(path) : null
                };
            }
        }

        /// <summary>
        /// Counts parsed hunks in one canonical patch.
        /// </summary>
        private static int CountDiffHunks(string patch)
        {
            int count = 0;
            foreach (var parsed in UnifiedDiff.Parse(patch ?? string.Empty)) {
                count += parsed.Hunks.Count;
            }
            return count;
        }

        /// <summary>
        /// Replaces the stored edit-group/member rows for one target with the supplied groups in the current transaction,
        /// and recomputes positive issue evidence edges from exact atomic facts.
        /// </summary>
        private static void ReplaceTargetEditGroups(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            IReadOnlyList<EditGroup> editGroups,
            TransformIssueEvidenceCapture issueCapture,
            IReadOnlyList<ChangeFactRecord> changeFacts,
            IReadOnlyList<TransformIssueChangeMatch> issueMatches,
            IReadOnlyList<TransformIssueChangeAmbiguity> issueAmbiguities,
            IReadOnlyList<ChangePatternInstance> patternInstances,
            int executionRevision,
            int sourceRevision)
        {
            DeleteRowsForTarget(connection, transaction, "edit_evidence", transformId, targetId);
            DeleteRowsForTarget(connection, transaction, "issue_change_attribution", transformId, targetId);
            DeleteRowsForTarget(connection, transaction, "pattern_change_instance", transformId, targetId);
            DeleteRowsForTarget(connection, transaction, "edit_code_fact", transformId, targetId);
            DeleteRowsForTarget(connection, transaction, "edit", transformId, targetId);
            DeleteRowsForTarget(connection, transaction, "edit_group", transformId, targetId);
            var captureId = issueCapture?.CaptureId;
            var issueMatchesByEdit = (issueMatches ?? [])
                .GroupBy(match => match.EditKey, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<TransformIssueChangeMatch>)[.. group],
                    StringComparer.Ordinal);
            var factsByEdit = (changeFacts ?? [])
                .GroupBy(fact => fact.EditKey, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<ChangeFactRecord>)[.. group
                        .OrderBy(fact => fact.Ordinal)],
                    StringComparer.Ordinal);
            var edgeId = 0;
            var duplicateEditKey = (editGroups ?? [])
                .SelectMany(group => group.Edits ?? [])
                .GroupBy(edit => edit.EditKey, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateEditKey is not null) {
                throw new InvalidDataException(
                    $"Target `{targetId}` produced duplicate edit identity `{duplicateEditKey.Key}`.");
            }
            foreach (var editGroup in editGroups ?? []) {
                using (var editGroupCommand = connection.CreateCommand()) {
                    editGroupCommand.Transaction = transaction;
                    editGroupCommand.CommandText = """
                        INSERT INTO edit_group (transform_id, target_id, id, shape_name, removed, added)
                        VALUES ($transform_id, $target_id, $id, $shape_name, $removed, $added);
                        """;
                    AddParameter(editGroupCommand, "$transform_id", transformId);
                    AddParameter(editGroupCommand, "$target_id", targetId);
                    AddParameter(editGroupCommand, "$id", editGroup.Id);
                    AddParameter(editGroupCommand, "$shape_name", editGroup.ShapeName);
                    AddParameter(editGroupCommand, "$removed", editGroup.BeforeShape);
                    AddParameter(editGroupCommand, "$added", editGroup.AfterShape);
                    editGroupCommand.ExecuteNonQuery();
                }
                foreach (var edit in editGroup.Edits ?? []) {
                    using (var editCommand = connection.CreateCommand()) {
                        editCommand.Transaction = transaction;
                        editCommand.CommandText = """
                            INSERT INTO edit (
                                transform_id,
                                target_id,
                                edit_key,
                                edit_group_id,
                                file,
                                execution_revision,
                                source_revision,
                                hunk_index,
                                old_start,
                                old_count,
                                new_start,
                                new_count)
                            VALUES (
                                $transform_id,
                                $target_id,
                                $edit_key,
                                $edit_group_id,
                                $file,
                                $execution_revision,
                                $source_revision,
                                $hunk_index,
                                $old_start,
                                $old_count,
                                $new_start,
                                $new_count);
                            """;
                        AddParameter(editCommand, "$transform_id", transformId);
                        AddParameter(editCommand, "$target_id", targetId);
                        AddParameter(editCommand, "$edit_key", edit.EditKey);
                        AddParameter(editCommand, "$edit_group_id", editGroup.Id);
                        AddParameter(editCommand, "$file", edit.FilePath);
                        AddParameter(editCommand, "$execution_revision", executionRevision);
                        AddParameter(editCommand, "$source_revision", sourceRevision);
                        AddParameter(editCommand, "$hunk_index", edit.HunkIndex);
                        AddParameter(editCommand, "$old_start", edit.OldStart);
                        AddParameter(editCommand, "$old_count", edit.OldCount);
                        AddParameter(editCommand, "$new_start", edit.NewStart);
                        AddParameter(editCommand, "$new_count", edit.NewCount);
                        editCommand.ExecuteNonQuery();
                    }
                    var editFacts = factsByEdit.GetValueOrDefault(edit.EditKey) ?? [];
                    foreach (var changeFact in editFacts) {
                        InsertChangeFact(
                            connection,
                            transaction,
                            transformId,
                            targetId,
                            changeFact);
                    }
                    foreach (var match in issueMatchesByEdit.GetValueOrDefault(edit.EditKey) ?? []) {
                        var selectedFact = editFacts.FirstOrDefault(fact =>
                            string.Equals(
                                fact.FactId,
                                match.SelectedFactId,
                                StringComparison.Ordinal));
                        if (selectedFact is null) {
                            throw new InvalidDataException(
                                $"Issue match `{match.EvidenceId}` for edit `{edit.EditKey}` references an unknown fact.");
                        }
                        InsertEvidenceEdge(
                            connection,
                            transaction,
                            transformId,
                            targetId,
                            edgeId++,
                            edit.EditKey,
                            TransformEvidenceKinds.Issue,
                            match.EvidenceId,
                            TransformCodeShapeRoles.IssueLocation,
                            selectedFact.FactId,
                            ChangeFactDiffSide(selectedFact),
                            captureId,
                            edit.Line,
                            TransformEvidenceCorrelationMethods.ChangeFactCorrelation);
                    }
                    if (BuiltInChangeEvidence.PatternIdForKind(edit.Kind) is { } builtInPatternId) {
                        InsertEvidenceEdge(
                            connection,
                            transaction,
                            transformId,
                            targetId,
                            edgeId++,
                            edit.EditKey,
                            TransformEvidenceKinds.Pattern,
                            builtInPatternId,
                            BuiltInChangeEvidence.BuiltInRole,
                            factId: null,
                            diffSide: "both",
                            captureId: null,
                            edit.Line,
                            BuiltInChangeEvidence.Method);
                    }
                }
            }
            InsertPatternChangeEvidence(
                connection,
                transaction,
                transformId,
                targetId,
                patternInstances,
                sourceRevision,
                ref edgeId);
            foreach (var ambiguity in issueAmbiguities ?? []) {
                InsertIssueChangeAmbiguity(
                    connection,
                    transaction,
                    transformId,
                    targetId,
                    ambiguity,
                    executionRevision,
                    sourceRevision);
            }
        }
        /// <summary>
        /// Persists exact pattern instances, occurrences, and fact-backed edit edges.
        /// </summary>
        private static void InsertPatternChangeEvidence(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            IReadOnlyList<ChangePatternInstance> instances,
            int sourceRevision,
            ref int edgeId)
        {
            var insertedEdges = new HashSet<string>(StringComparer.Ordinal);
            foreach (var instance in (instances ?? [])
                .Where(instance => instance is not null)
                .DistinctBy(instance => instance.InstanceId, StringComparer.Ordinal)
                .OrderBy(instance => instance.PatternId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(instance => instance.EditKey, StringComparer.Ordinal)
                .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)) {
                using (var command = connection.CreateCommand()) {
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO pattern_change_instance (
                            transform_id,
                            target_id,
                            instance_id,
                            pattern_id,
                            edit_key,
                            source_revision,
                            status,
                            reason_code,
                            file)
                        VALUES (
                            $transform_id,
                            $target_id,
                            $instance_id,
                            $pattern_id,
                            $edit_key,
                            $source_revision,
                            $status,
                            $reason_code,
                            $file);
                        """;
                    AddParameter(command, "$transform_id", transformId);
                    AddParameter(command, "$target_id", targetId);
                    AddParameter(command, "$instance_id", instance.InstanceId);
                    AddParameter(command, "$pattern_id", instance.PatternId);
                    AddParameter(command, "$edit_key", instance.EditKey);
                    AddParameter(command, "$source_revision", sourceRevision);
                    AddParameter(command, "$status", instance.Status);
                    AddParameter(command, "$reason_code", instance.Reason);
                    AddParameter(command, "$file", instance.FilePath);
                    command.ExecuteNonQuery();
                }
                foreach (var occurrence in (instance.Occurrences ?? [])
                    .Where(occurrence => occurrence is not null)
                    .DistinctBy(occurrence => occurrence.OccurrenceId, StringComparer.Ordinal)
                    .OrderBy(occurrence => occurrence.Side, StringComparer.Ordinal)
                    .ThenBy(occurrence => occurrence.StartLine)
                    .ThenBy(occurrence => occurrence.StartColumn)
                    .ThenBy(occurrence => occurrence.OccurrenceId, StringComparer.Ordinal)) {
                    InsertPatternChangeOccurrence(
                        connection,
                        transaction,
                        transformId,
                        targetId,
                        instance.InstanceId,
                        occurrence);
                    if (!PatternOccurrenceCreatesEdge(occurrence)) {
                        continue;
                    }
                    var edgeKey = string.Join(
                        '\u001f',
                        occurrence.OccurrenceId,
                        occurrence.EditKey,
                        occurrence.SelectedFactId,
                        occurrence.PatternId,
                        occurrence.FormName);
                    if (!insertedEdges.Add(edgeKey)) {
                        continue;
                    }
                    InsertEvidenceEdge(
                        connection,
                        transaction,
                        transformId,
                        targetId,
                        edgeId++,
                        occurrence.EditKey,
                        TransformEvidenceKinds.Pattern,
                        occurrence.PatternId,
                        occurrence.FormName,
                        occurrence.SelectedFactId,
                        occurrence.Side,
                        captureId: null,
                        occurrence.StartLine,
                        TransformEvidenceCorrelationMethods.ChangeFactCorrelation,
                        instance.InstanceId);
                }
            }
        }
        /// <summary>
        /// Persists one exact pattern occurrence.
        /// </summary>
        private static void InsertPatternChangeOccurrence(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            string instanceId,
            ChangePatternOccurrence occurrence)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO pattern_change_occurrence (
                    transform_id,
                    target_id,
                    instance_id,
                    occurrence_id,
                    pattern_id,
                    form_name,
                    form_role,
                    diff_side,
                    file,
                    start_line,
                    start_column,
                    end_line,
                    end_column,
                    edit_key,
                    fact_id)
                VALUES (
                    $transform_id,
                    $target_id,
                    $instance_id,
                    $occurrence_id,
                    $pattern_id,
                    $form_name,
                    $form_role,
                    $diff_side,
                    $file,
                    $start_line,
                    $start_column,
                    $end_line,
                    $end_column,
                    $edit_key,
                    $fact_id);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$instance_id", instanceId);
            AddParameter(command, "$occurrence_id", occurrence.OccurrenceId);
            AddParameter(command, "$pattern_id", occurrence.PatternId);
            AddParameter(command, "$form_name", occurrence.FormName);
            AddParameter(command, "$form_role", occurrence.FormRole);
            AddParameter(command, "$diff_side", occurrence.Side);
            AddParameter(command, "$file", occurrence.FilePath);
            AddParameter(command, "$start_line", occurrence.StartLine);
            AddParameter(command, "$start_column", occurrence.StartColumn);
            AddParameter(command, "$end_line", occurrence.EndLine);
            AddParameter(command, "$end_column", occurrence.EndColumn);
            AddParameter(command, "$edit_key", occurrence.EditKey);
            AddParameter(command, "$fact_id", occurrence.SelectedFactId);
            command.ExecuteNonQuery();
        }
        /// <summary>
        /// Returns whether one occurrence can create an authoritative edit edge.
        /// </summary>
        private static bool PatternOccurrenceCreatesEdge(
            ChangePatternOccurrence occurrence) =>
            !string.IsNullOrWhiteSpace(occurrence?.EditKey)
            && !string.IsNullOrWhiteSpace(occurrence.SelectedFactId)
            && !string.Equals(
                occurrence.FormRole,
                ChangePattern.FormRoleContext,
                StringComparison.Ordinal);

        /// <summary>
        /// Inserts one normalized fact row.
        /// </summary>
        private static void InsertChangeFact(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            ChangeFactRecord fact)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO edit_code_fact (
                    transform_id,
                    target_id,
                    edit_key,
                    fact_id,
                    ordinal,
                    kind,
                    atom_kind,
                    extraction_method,
                    before_start_line,
                    before_start_column,
                    before_end_line,
                    before_end_column,
                    after_start_line,
                    after_start_column,
                    after_end_line,
                    after_end_column,
                    before_anchor_line,
                    before_anchor_column,
                    before_owner_kind,
                    before_owner_start_line,
                    before_owner_start_column,
                    before_owner_end_line,
                    before_owner_end_column,
                    after_owner_kind,
                    after_owner_start_line,
                    after_owner_start_column,
                    after_owner_end_line,
                    after_owner_end_column)
                VALUES (
                    $transform_id,
                    $target_id,
                    $edit_key,
                    $fact_id,
                    $ordinal,
                    $kind,
                    $atom_kind,
                    $extraction_method,
                    $before_start_line,
                    $before_start_column,
                    $before_end_line,
                    $before_end_column,
                    $after_start_line,
                    $after_start_column,
                    $after_end_line,
                    $after_end_column,
                    $before_anchor_line,
                    $before_anchor_column,
                    $before_owner_kind,
                    $before_owner_start_line,
                    $before_owner_start_column,
                    $before_owner_end_line,
                    $before_owner_end_column,
                    $after_owner_kind,
                    $after_owner_start_line,
                    $after_owner_start_column,
                    $after_owner_end_line,
                    $after_owner_end_column);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$edit_key", fact.EditKey);
            AddParameter(command, "$fact_id", fact.FactId);
            AddParameter(command, "$ordinal", fact.Ordinal);
            AddParameter(command, "$kind", fact.Kind);
            AddParameter(command, "$atom_kind", fact.AtomKind);
            AddParameter(command, "$extraction_method", fact.ExtractionMethod);
            AddFactRangeParameters(command, "before", fact.BeforeRange);
            AddFactRangeParameters(command, "after", fact.AfterRange);
            AddParameter(command, "$before_anchor_line", fact.BeforeAnchor?.Line);
            AddParameter(command, "$before_anchor_column", fact.BeforeAnchor?.Column);
            AddFactOwnerParameters(command, "before", fact.BeforeOwner);
            AddFactOwnerParameters(command, "after", fact.AfterOwner);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Adds nullable range parameters for one fact side.
        /// </summary>
        private static void AddFactRangeParameters(
            SqliteCommand command,
            string prefix,
            ChangeFactRange range)
        {
            AddParameter(command, $"${prefix}_start_line", range?.StartLine);
            AddParameter(command, $"${prefix}_start_column", range?.StartColumn);
            AddParameter(command, $"${prefix}_end_line", range?.EndLine);
            AddParameter(command, $"${prefix}_end_column", range?.EndColumn);
        }

        /// <summary>
        /// Adds nullable structural-owner parameters for one fact side.
        /// </summary>
        private static void AddFactOwnerParameters(
            SqliteCommand command,
            string prefix,
            ChangeFactOwner owner)
        {
            AddParameter(command, $"${prefix}_owner_kind", owner?.Kind);
            AddParameter(command, $"${prefix}_owner_start_line", owner?.Range?.StartLine);
            AddParameter(command, $"${prefix}_owner_start_column", owner?.Range?.StartColumn);
            AddParameter(command, $"${prefix}_owner_end_line", owner?.Range?.EndLine);
            AddParameter(command, $"${prefix}_owner_end_column", owner?.Range?.EndColumn);
        }

        /// <summary>
        /// Inserts one issue-level ambiguous structural attribution.
        /// </summary>
        private static void InsertIssueChangeAmbiguity(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            TransformIssueChangeAmbiguity ambiguity,
            int executionRevision,
            int sourceRevision)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO issue_change_attribution (
                    transform_id,
                    target_id,
                    issue_capture_id,
                    issue_row_ordinal,
                    execution_revision,
                    source_revision,
                    status,
                    candidate_count)
                VALUES (
                    $transform_id,
                    $target_id,
                    $issue_capture_id,
                    $issue_row_ordinal,
                    $execution_revision,
                    $source_revision,
                    $status,
                    $candidate_count);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$issue_capture_id", ambiguity.IssueCaptureId);
            AddParameter(command, "$issue_row_ordinal", ambiguity.IssueRowOrdinal);
            AddParameter(command, "$execution_revision", executionRevision);
            AddParameter(command, "$source_revision", sourceRevision);
            AddParameter(command, "$status", TransformIssueEvidenceStatuses.Ambiguous);
            AddParameter(command, "$candidate_count", ambiguity.CandidateCount);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one generic edit/evidence edge.
        /// </summary>
        private static void InsertEvidenceEdge(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId,
            int edgeId,
            string editKey,
            string evidenceKind,
            string evidenceId,
            string evidenceRole,
            string factId,
            string diffSide,
            string captureId,
            int? postFixLine,
            string method,
            string evidenceInstanceId = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO edit_evidence (
                    transform_id,
                    target_id,
                    edge_id,
                    edit_key,
                    evidence_kind,
                    evidence_id,
                    evidence_instance_id,
                    evidence_role,
                    fact_id,
                    diff_side,
                    capture_id,
                    post_fix_line,
                    method)
                VALUES (
                    $transform_id,
                    $target_id,
                    $edge_id,
                    $edit_key,
                    $evidence_kind,
                    $evidence_id,
                    $evidence_instance_id,
                    $evidence_role,
                    $fact_id,
                    $diff_side,
                    $capture_id,
                    $post_fix_line,
                    $method);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$edge_id", edgeId);
            AddParameter(command, "$edit_key", editKey);
            AddParameter(command, "$evidence_kind", evidenceKind);
            AddParameter(command, "$evidence_id", evidenceId);
            AddParameter(command, "$evidence_instance_id", evidenceInstanceId);
            AddParameter(command, "$evidence_role", evidenceRole);
            AddParameter(command, "$fact_id", factId);
            AddParameter(command, "$diff_side", diffSide);
            AddParameter(command, "$capture_id", captureId);
            AddParameter(command, "$post_fix_line", postFixLine);
            AddParameter(command, "$method", method);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Returns the natural diff side of one normalized fact.
        /// </summary>
        private static string ChangeFactDiffSide(
            ChangeFactRecord fact) =>
            fact?.Kind switch {
                "insert" => "new",
                "delete" => "old",
                "replace" => "both",
                _ => "both"
            };

        /// <summary>
        /// Returns current issue rows whose source paths resolve to one analyzed changed file.
        /// </summary>
        private static IReadOnlyList<TransformIssueEvidenceRow> IssuesForFile(
            ClassifiedFileChange fileChange,
            IReadOnlyList<TransformIssueEvidenceRow> issueRows,
            TransformIssueReviewPathContext pathContext)
        {
            if (fileChange is null) {
                return [];
            }
            pathContext ??= TransformIssueReviewPathContext.Empty;
            var aliases = pathContext.GetAliases(fileChange.PatchPath)
                .Concat(pathContext.GetAliases(fileChange.WorkspacePath))
                .ToHashSet(PathUtils.PathComparison);
            if (aliases.Count == 0) {
                return [];
            }
            return [.. (issueRows ?? [])
                .Where(issue => issue is not null
                    && pathContext.GetAliases(issue.FilePath).Any(aliases.Contains))
                .OrderBy(issue => issue.IssueCaptureId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(issue => issue.IssueRowOrdinal)];
        }

        /// <summary>
        /// Loads the transform-scoped semantic hierarchy, edit-group classifications, and latest pass state.
        /// </summary>
        internal TransformSemanticClassificationSnapshot LoadSemanticClassification(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            TransformSemanticClassificationState state = null;
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT iteration_id, input_hash, hierarchy_input_hash, status, edit_group_count,
                        classified_edit_group_count, semantic_group_count,
                        reason, started_at, completed_at
                    FROM semantic_classification_state
                    WHERE transform_id = $transform_id;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                if (reader.Read()) {
                    state = new TransformSemanticClassificationState {
                        IterationId = reader.IsDBNull(0) ? null : reader.GetInt64(0),
                        InputHash = reader.IsDBNull(1) ? null : reader.GetString(1),
                        HierarchyInputHash = reader.IsDBNull(2) ? null : reader.GetString(2),
                        Status = reader.GetString(3),
                        EditGroupCount = reader.GetInt32(4),
                        ClassifiedEditGroupCount = reader.GetInt32(5),
                        SemanticGroupCount = reader.GetInt32(6),
                        Reason = reader.IsDBNull(7) ? null : reader.GetString(7),
                        StartedAt = ReadDateTimeOffset(reader, 8),
                        CompletedAt = ReadDateTimeOffset(reader, 9)
                    };
                }
            }
            var groups = new List<SemanticGroup>();
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT id, parent_id, label, description
                    FROM semantic_groups
                    WHERE transform_id = $transform_id
                    ORDER BY label COLLATE NOCASE, id COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    groups.Add(new SemanticGroup {
                        Id = reader.GetString(0),
                        ParentId = reader.IsDBNull(1) ? null : reader.GetString(1),
                        Label = reader.GetString(2),
                        Description = reader.IsDBNull(3) ? null : reader.GetString(3)
                    });
                }
            }
            var classifications = new List<SemanticClassification>();
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT edit_group_id, input_hash, semantic_group_id, change_label, rationale
                    FROM semantic_classifications
                    WHERE transform_id = $transform_id
                    ORDER BY edit_group_id;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    classifications.Add(new SemanticClassification {
                        EditGroupId = reader.GetString(0),
                        InputHash = reader.GetString(1),
                        SemanticGroupId = reader.GetString(2),
                        ChangeLabel = reader.GetString(3),
                        Rationale = reader.GetString(4)
                    });
                }
            }
            snapshot.Commit();
            return new TransformSemanticClassificationSnapshot(state, groups, classifications);
        }

        /// <summary>
        /// Atomically publishes the accepted semantic hierarchy, classifications, and terminal pass state.
        /// </summary>
        internal void RecordSemanticClassification(
            Transform transform,
            TransformSemanticClassificationState state,
            IReadOnlyList<SemanticGroup> groups,
            IReadOnlyList<SemanticClassification> classifications)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentNullException.ThrowIfNull(state, nameof(state));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            PersistSemanticClassification(
                connection,
                transaction,
                transform.Id,
                state,
                groups,
                classifications);
            transaction.Commit();
        }

        /// <summary>
        /// Writes one semantic publication using the caller's transaction.
        /// </summary>
        private static void PersistSemanticClassification(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformSemanticClassificationState state,
            IReadOnlyList<SemanticGroup> groups,
            IReadOnlyList<SemanticClassification> classifications)
        {
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM semantic_classifications
                    WHERE transform_id = $transform_id;
                    DELETE FROM semantic_groups
                    WHERE transform_id = $transform_id;
                    DELETE FROM transform_review_summaries
                    WHERE transform_id = $transform_id;
                    """;
                AddParameter(command, "$transform_id", transformId);
                command.ExecuteNonQuery();
            }
            foreach (var group in OrderSemanticGroupsForPersistence(groups)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO semantic_groups (
                        transform_id, id, parent_id, label, description)
                    VALUES (
                        $transform_id, $id, $parent_id, $label, $description)
                    ON CONFLICT(transform_id, id) DO UPDATE SET
                        parent_id = excluded.parent_id,
                        label = excluded.label,
                        description = excluded.description;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$id", group.Id);
                AddParameter(command, "$parent_id", group.ParentId);
                AddParameter(command, "$label", group.Label);
                AddParameter(command, "$description", group.Description);
                command.ExecuteNonQuery();
            }
            foreach (var classification in (classifications ?? [])
                .Where(classification => classification is not null && !string.IsNullOrWhiteSpace(classification.EditGroupId))) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO semantic_classifications (
                        transform_id, edit_group_id, input_hash, semantic_group_id, change_label, rationale)
                    VALUES (
                        $transform_id, $edit_group_id, $input_hash, $semantic_group_id, $change_label, $rationale)
                    ON CONFLICT(transform_id, edit_group_id) DO UPDATE SET
                        input_hash = excluded.input_hash,
                        semantic_group_id = excluded.semantic_group_id,
                        change_label = excluded.change_label,
                        rationale = excluded.rationale;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$edit_group_id", classification.EditGroupId);
                AddParameter(command, "$input_hash", classification.InputHash);
                AddParameter(command, "$semantic_group_id", classification.SemanticGroupId);
                AddParameter(command, "$change_label", classification.ChangeLabel);
                AddParameter(command, "$rationale", classification.Rationale);
                command.ExecuteNonQuery();
            }
            UpsertSemanticClassificationState(connection, transaction, transformId, state);
        }

        /// <summary>
        /// Orders semantic groups parent-first and rejects cyclic in-memory hierarchies.
        /// </summary>
        private static IReadOnlyList<SemanticGroup> OrderSemanticGroupsForPersistence(
            IReadOnlyList<SemanticGroup> groups)
        {
            var byId = (groups ?? [])
                .Where(group => group is not null && !string.IsNullOrWhiteSpace(group.Id))
                .ToDictionary(group => group.Id, StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<SemanticGroup>();
            foreach (var group in byId.Values.OrderBy(group => group.Id, StringComparer.Ordinal)) {
                Visit(group);
            }
            return ordered;
            void Visit(SemanticGroup group)
            {
                if (visited.Contains(group.Id)) {
                    return;
                }
                if (!visiting.Add(group.Id)) {
                    throw new InvalidDataException($"Semantic group hierarchy contains a cycle at `{group.Id}`.");
                }
                if (!string.IsNullOrWhiteSpace(group.ParentId)
                    && byId.TryGetValue(group.ParentId, out var parent)) {
                    Visit(parent);
                }
                visiting.Remove(group.Id);
                visited.Add(group.Id);
                ordered.Add(group);
            }
        }

        /// <summary>
        /// Inserts or replaces the latest semantic classification pass state.
        /// </summary>
        private static void UpsertSemanticClassificationState(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformSemanticClassificationState state)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO semantic_classification_state (
                    transform_id, iteration_id, input_hash, hierarchy_input_hash, status, edit_group_count,
                    classified_edit_group_count, semantic_group_count,
                    reason, started_at, completed_at)
                VALUES (
                    $transform_id, $iteration_id, $input_hash, $hierarchy_input_hash, $status, $edit_group_count,
                    $classified_edit_group_count, $semantic_group_count,
                    $reason, $started_at, $completed_at)
                ON CONFLICT(transform_id) DO UPDATE SET
                    iteration_id = excluded.iteration_id,
                    input_hash = excluded.input_hash,
                    hierarchy_input_hash = excluded.hierarchy_input_hash,
                    status = excluded.status,
                    edit_group_count = excluded.edit_group_count,
                    classified_edit_group_count = excluded.classified_edit_group_count,
                    semantic_group_count = excluded.semantic_group_count,
                    reason = excluded.reason,
                    started_at = excluded.started_at,
                    completed_at = excluded.completed_at;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$iteration_id", state.IterationId);
            AddParameter(command, "$input_hash", state.InputHash);
            AddParameter(command, "$hierarchy_input_hash", state.HierarchyInputHash);
            AddParameter(command, "$status", state.Status);
            AddParameter(command, "$edit_group_count", state.EditGroupCount);
            AddParameter(command, "$classified_edit_group_count", state.ClassifiedEditGroupCount);
            AddParameter(command, "$semantic_group_count", state.SemanticGroupCount);
            AddParameter(command, "$reason", state.Reason);
            AddParameter(command, "$started_at", state.StartedAt);
            AddParameter(command, "$completed_at", state.CompletedAt);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Loads transform-wide edit groups by aggregating every target's stored groups on the content-addressed id
        /// and unioning their members. Ordered by edit count descending then id.
        /// </summary>
        internal IReadOnlyList<EditGroup> LoadTransformEditGroups(
            Transform transform,
            IReadOnlySet<string> targetIds = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            var editGroups = new Dictionary<string, (string ShapeName, string BeforeShape, string AfterShape, List<EditOccurrence> Edits)>(StringComparer.Ordinal);
            using (var command = connection.CreateCommand()) {
                command.CommandText = "SELECT id, shape_name, removed, added FROM edit_group WHERE transform_id = $transform_id;";
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var id = reader.GetString(0);
                    var shapeName = reader.GetString(1);
                    if (editGroups.TryGetValue(id, out var existing)) {
                        if (!string.Equals(existing.ShapeName, shapeName, StringComparison.Ordinal)) {
                            throw new InvalidDataException(
                                $"Transform `{transform.Id}` edit group `{id}` has conflicting shape names.");
                        }
                    }
                    else {
                        editGroups[id] = (
                            shapeName,
                            reader.IsDBNull(2) ? null : reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            []);
                    }
                }
            }
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT edit_group_id,
                        target_id,
                        edit_key,
                        file,
                        hunk_index,
                        old_start,
                        old_count,
                        new_start,
                        new_count
                    FROM edit
                    WHERE transform_id = $transform_id
                    ORDER BY target_id, file, new_start, old_start, edit_key;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    if ((targetIds is null || targetIds.Contains(reader.GetString(1)))
                        && editGroups.TryGetValue(reader.GetString(0), out var entry)) {
                        entry.Edits.Add(new EditOccurrence(
                            reader.GetString(2),
                            reader.GetString(3),
                            reader.GetInt32(4),
                            reader.GetInt32(5),
                            reader.GetInt32(6),
                            reader.GetInt32(7),
                            reader.GetInt32(8)) {
                            ScopeId = reader.GetString(1)
                        });
                    }
                }
            }
            return [.. editGroups
                .Select(pair => new EditGroup(
                    pair.Key,
                    pair.Value.ShapeName,
                    pair.Value.BeforeShape,
                    pair.Value.AfterShape,
                    pair.Value.Edits))
                .Where(group => targetIds is null || group.Edits.Count > 0)
                .OrderByDescending(editGroup => editGroup.Edits.Count)
                .ThenBy(editGroup => editGroup.Id, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Loads one edit group and its concrete edit locations.
        /// </summary>
        internal EditGroup LoadTransformEditGroup(
            Transform transform,
            string groupId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(groupId, nameof(groupId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            string shapeName;
            string beforeShape;
            string afterShape;
            using (var command = connection.CreateCommand()) {
                command.CommandText = """
                    SELECT shape_name,
                        removed,
                        added
                    FROM edit_group
                    WHERE transform_id = $transform_id
                        AND id = $group_id;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$group_id", groupId);
                using var reader = command.ExecuteReader();
                if (!reader.Read()) {
                    return null;
                }
                shapeName = reader.GetString(0);
                beforeShape = reader.IsDBNull(1) ? null : reader.GetString(1);
                afterShape = reader.IsDBNull(2) ? null : reader.GetString(2);
            }
            using var editsCommand = connection.CreateCommand();
            editsCommand.CommandText = """
                SELECT target_id,
                    edit_key,
                    file,
                    hunk_index,
                    old_start,
                    old_count,
                    new_start,
                    new_count
                FROM edit
                WHERE transform_id = $transform_id
                    AND edit_group_id = $group_id
                ORDER BY target_id,
                    file,
                    new_start,
                    old_start,
                    edit_key;
                """;
            AddParameter(editsCommand, "$transform_id", transform.Id);
            AddParameter(editsCommand, "$group_id", groupId);
            var edits = new List<EditOccurrence>();
            using (var reader = editsCommand.ExecuteReader()) {
                while (reader.Read()) {
                    edits.Add(new EditOccurrence(
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetInt32(3),
                        reader.GetInt32(4),
                        reader.GetInt32(5),
                        reader.GetInt32(6),
                        reader.GetInt32(7)) {
                        ScopeId = reader.GetString(0)
                    });
                }
            }
            return new EditGroup(
                groupId,
                shapeName,
                beforeShape,
                afterShape,
                edits);
        }

        /// <summary>
        /// Loads one exact review location identity.
        /// </summary>
        internal EditLookup LoadTransformEdit(
            Transform transform,
            string targetId,
            string editKey)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentException.ThrowIfNullOrWhiteSpace(editKey, nameof(editKey));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT edit_group_id,
                    file,
                    target_id,
                    edit_key,
                    hunk_index,
                    old_start,
                    old_count,
                    new_start,
                    new_count
                FROM edit
                WHERE transform_id = $transform_id
                    AND target_id = $target_id
                    AND edit_key = $edit_key
                LIMIT 1;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$edit_key", editKey);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new EditLookup(
                    reader.GetString(0),
                    new EditOccurrence(
                        reader.GetString(3),
                        reader.GetString(1),
                        reader.GetInt32(4),
                        reader.GetInt32(5),
                        reader.GetInt32(6),
                        reader.GetInt32(7),
                        reader.GetInt32(8)) {
                        ScopeId = reader.GetString(2)
                    })
                : null;
        }

        /// <summary>
        /// Loads one persisted semantic group by identity.
        /// </summary>
        internal SemanticGroup LoadSemanticGroup(Transform transform, string semanticGroupId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(semanticGroupId, nameof(semanticGroupId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id,
                    parent_id,
                    label,
                    description
                FROM semantic_groups
                WHERE transform_id = $transform_id
                    AND id = $semantic_group_id;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$semantic_group_id", semanticGroupId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new SemanticGroup {
                    Id = reader.GetString(0),
                    ParentId = reader.IsDBNull(1) ? null : reader.GetString(1),
                    Label = reader.GetString(2),
                    Description = reader.IsDBNull(3) ? null : reader.GetString(3)
                }
                : null;
        }

        /// <summary>
        /// Loads one persisted semantic classification by edit-group identity.
        /// </summary>
        internal SemanticClassification LoadSemanticClassificationForEditGroup(
            Transform transform,
            string groupId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(groupId, nameof(groupId));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT edit_group_id,
                    input_hash,
                    semantic_group_id,
                    change_label,
                    rationale
                FROM semantic_classifications
                WHERE transform_id = $transform_id
                    AND edit_group_id = $group_id;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$group_id", groupId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new SemanticClassification {
                    EditGroupId = reader.GetString(0),
                    InputHash = reader.GetString(1),
                    SemanticGroupId = reader.GetString(2),
                    ChangeLabel = reader.GetString(3),
                    Rationale = reader.GetString(4)
                }
                : null;
        }

        /// <summary>
        /// Loads evidence edges for one edit group.
        /// </summary>
        internal IReadOnlyList<TransformEvidenceEdge> LoadTransformEvidenceEdges(
            Transform transform,
            string groupId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(groupId, nameof(groupId));
            using var connectionLease = OpenConnectionLease();
            return ReadEvidenceEdges(
                connectionLease.Connection,
                transaction: null,
                transform.Id,
                groupId);
        }

        /// <summary>
        /// Loads all current deterministic evidence edges without derived relations or shape candidates.
        /// </summary>
        internal IReadOnlyList<TransformEvidenceEdge> LoadCurrentEvidenceEdges(
            Transform transform,
            IReadOnlyDictionary<string, TransformIssueEvidenceCapture> issueCaptures = null,
            bool includeFacts = false)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var edges = ReadEvidenceEdges(
                connectionLease.Connection,
                transaction: null,
                transform.Id,
                issueCaptures: issueCaptures,
                includeFacts: includeFacts);
            return edges;
        }

        /// <summary>
        /// Loads deterministic evidence edges and their derived relationships.
        /// </summary>
        internal TransformCorrelationReport LoadTransformCorrelationReport(Transform transform)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            var edges = ReadEvidenceEdges(
                connection,
                transaction: null,
                transform.Id,
                includeFacts: true);
            var report = new TransformCorrelationReport(
                edges,
                BuildDerivedEvidenceRelations(edges));
            return report;
        }

        /// <summary>
        /// Derives issue/edit-group, pattern/edit-group, and issue/pattern relationships through shared edit identities.
        /// </summary>
        private static IReadOnlyList<TransformDerivedEvidenceRelation> BuildDerivedEvidenceRelations(
            IReadOnlyList<TransformEvidenceEdge> edges)
        {
            var relations = new List<TransformDerivedEvidenceRelation>();
            foreach (var edge in edges ?? []) {
                relations.Add(new TransformDerivedEvidenceRelation(
                    $"{edge.EvidenceKind}-edit-group",
                    edge.EvidenceKind,
                    edge.EvidenceId,
                    "edit-group",
                    edge.EditGroupId,
                    edge.TargetId,
                    edge.EditKey,
                    edge.EditGroupId));
            }
            foreach (var membership in (edges ?? []).GroupBy(edge => (edge.TargetId, edge.EditKey, edge.EditGroupId))) {
                var issues = membership
                    .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Issue, StringComparison.Ordinal))
                    .Select(edge => edge.EvidenceId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var patterns = membership
                    .Where(edge => string.Equals(edge.EvidenceKind, TransformEvidenceKinds.Pattern, StringComparison.Ordinal))
                    .Select(edge => edge.EvidenceId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach (var issueId in issues) {
                    foreach (var patternId in patterns) {
                        relations.Add(new TransformDerivedEvidenceRelation(
                            "issue-pattern",
                            TransformEvidenceKinds.Issue,
                            issueId,
                            TransformEvidenceKinds.Pattern,
                            patternId,
                            membership.Key.TargetId,
                            membership.Key.EditKey,
                            membership.Key.EditGroupId));
                    }
                }
            }
            return [.. relations
                .DistinctBy(relation => (
                    relation.Relation,
                    relation.LeftKind,
                    relation.LeftId,
                    relation.RightKind,
                    relation.RightId,
                    relation.TargetId,
                    relation.EditKey,
                    relation.EditGroupId))
                .OrderBy(relation => relation.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(relation => relation.EditKey, StringComparer.Ordinal)
                .ThenBy(relation => relation.Relation, StringComparer.Ordinal)
                .ThenBy(relation => relation.LeftId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(relation => relation.RightId, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Reads issue and pattern relations joined with their edit group and latest evidence status.
        /// </summary>
        /// <remarks>
        /// Issue rows are ranked only for captures reachable by the final joins: captures referenced by
        /// issue edit evidence and each target's latest capture. Because capture id is part of the ranking
        /// partition, excluding all other captures cannot affect ranks within retained captures.
        /// </remarks>
        private static IReadOnlyList<TransformEvidenceEdge> ReadEvidenceEdges(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string groupId = null,
            string targetId = null,
            IReadOnlyDictionary<string, TransformIssueEvidenceCapture> issueCaptures = null,
            bool includeFacts = false)
        {
            var edges = new List<TransformEvidenceEdge>();
            var issueEdges = new List<StoredIssueEdge>();
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                var scopePredicate = AddEvidenceEdgeScopePredicate(command, groupId, targetId);
                command.CommandText = $"""
                    SELECT e.edit_key, e.edit_group_id, e.file, ee.post_fix_line, ee.evidence_id,
                        ee.evidence_role, ee.diff_side, ee.method, ee.target_id, ee.capture_id, ee.fact_id
                    FROM edit_evidence ee
                    JOIN edit e ON e.transform_id = ee.transform_id AND e.target_id = ee.target_id AND e.edit_key = ee.edit_key
                    JOIN target_execution_state current_state
                        ON current_state.transform_id = e.transform_id
                        AND current_state.target_id = e.target_id
                        AND current_state.source_revision = e.source_revision
                    WHERE ee.transform_id = $transform_id
                        AND ee.evidence_kind = '{TransformEvidenceKinds.Issue}'
                        {scopePredicate};
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    issueEdges.Add(new StoredIssueEdge(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.GetString(6),
                        reader.GetString(7),
                        reader.GetString(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(10) ? null : reader.GetString(10)));
                }
            }
            AppendIssueEdges(
                connection,
                transaction,
                transformId,
                issueEdges,
                issueCaptures,
                edges);
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                var scopePredicate = AddEvidenceEdgeScopePredicate(command, groupId, targetId);
                command.CommandText = $"""
                    SELECT e.edit_key, e.edit_group_id, e.file, ee.post_fix_line, ee.evidence_id,
                        ee.evidence_role, ee.diff_side, ee.method,
                        NULL,
                        instance.status,
                        ee.target_id,
                        ee.fact_id,
                        ee.evidence_instance_id,
                        e.hunk_index,
                        e.old_start,
                        e.old_count,
                        e.new_start,
                        e.new_count
                    FROM edit_evidence ee
                    JOIN edit e ON e.transform_id = ee.transform_id AND e.target_id = ee.target_id AND e.edit_key = ee.edit_key
                    JOIN target_execution_state current_state
                        ON current_state.transform_id = e.transform_id
                        AND current_state.target_id = e.target_id
                        AND current_state.source_revision = e.source_revision
                    LEFT JOIN pattern_change_instance instance
                        ON instance.transform_id = ee.transform_id
                        AND instance.target_id = ee.target_id
                        AND instance.instance_id = ee.evidence_instance_id
                        AND instance.source_revision = current_state.source_revision
                    WHERE ee.transform_id = $transform_id
                        AND ee.evidence_kind = '{TransformEvidenceKinds.Pattern}'
                        {scopePredicate};
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    edges.Add(ReadEvidenceEdge(reader, TransformEvidenceKinds.Pattern));
                }
            }
            var hydrated = includeFacts
                ? AttachEvidenceFacts(
                    connection,
                    transaction,
                    transformId,
                    edges)
                : edges;
            return [.. hydrated
                .OrderBy(edge => edge.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(edge => edge.File, StringComparer.OrdinalIgnoreCase)
                .ThenBy(edge => edge.PostFixLine)
                .ThenBy(edge => edge.EditKey, StringComparer.Ordinal)
                .ThenBy(edge => edge.EvidenceKind, StringComparer.Ordinal)
                .ThenBy(edge => edge.EvidenceId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(edge => edge.EvidenceRole, StringComparer.OrdinalIgnoreCase)
                .ThenBy(edge => edge.DiffSide, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Resolves stored issue edges against their original and latest capture rows in bounded indexed batches.
        /// </summary>
        private static void AppendIssueEdges(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyList<StoredIssueEdge> storedEdges,
            IReadOnlyDictionary<string, TransformIssueEvidenceCapture> suppliedCaptures,
            ICollection<TransformEvidenceEdge> edges)
        {
            if (storedEdges.Count == 0) return;
            var targetIds = storedEdges
                .Select(edge => edge.TargetId)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var currentCaptures = LoadCorrelationIssueEvidence(
                connection,
                transaction,
                transformId,
                targetIds,
                suppliedCaptures);
            var rowsByCapture = currentCaptures.Values
                .Where(capture => !string.IsNullOrWhiteSpace(capture.CaptureId))
                .ToDictionary(
                    capture => capture.CaptureId,
                    capture => capture.Rows ?? [],
                    StringComparer.Ordinal);
            var missingCaptureIds = storedEdges
                .Select(edge => edge.CaptureId)
                .Where(captureId => !string.IsNullOrWhiteSpace(captureId)
                    && !rowsByCapture.ContainsKey(captureId))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (missingCaptureIds.Count > 0) {
                foreach (var pair in LoadCorrelationIssueRows(
                    connection,
                    transaction,
                    transformId,
                    missingCaptureIds)) {
                    rowsByCapture[pair.Key] = pair.Value;
                }
            }
            var issueRows = IndexIssueRows(rowsByCapture);
            foreach (var stored in storedEdges) {
                var originalRows = FindIssueRows(
                    issueRows,
                    stored.CaptureId,
                    stored.EvidenceId);
                if (originalRows.Count == 0) continue;
                currentCaptures.TryGetValue(stored.TargetId, out var currentCapture);
                var currentRows = FindIssueRows(
                    issueRows,
                    currentCapture?.CaptureId,
                    stored.EvidenceId);
                foreach (var original in originalRows) {
                    if (currentRows.Count == 0) {
                        edges.Add(CreateIssueEdge(stored, original, null));
                        continue;
                    }
                    foreach (var current in currentRows) {
                        edges.Add(CreateIssueEdge(stored, original, current));
                    }
                }
            }
        }

        /// <summary>
        /// Loads the chronologically latest issue capture rows used by correlation status projection.
        /// </summary>
        private static IReadOnlyDictionary<string, TransformIssueEvidenceCapture> LoadCorrelationIssueEvidence(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyCollection<string> targetIds,
            IReadOnlyDictionary<string, TransformIssueEvidenceCapture> suppliedCaptures)
        {
            var captures = new Dictionary<string, TransformIssueEvidenceCapture>(StringComparer.Ordinal);
            foreach (var chunk in ChunkOrdinalIds(targetIds)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var targetPredicate = AddOrdinalIdPredicate(command, chunk, "target_id", "correlation_target");
                command.CommandText = $$"""
                    WITH ranked AS (
                        SELECT target_id,
                            capture_id,
                            captured_at,
                            ROW_NUMBER() OVER (
                                PARTITION BY target_id
                                ORDER BY captured_at DESC, capture_id DESC
                            ) AS rank
                        FROM issue_evidence_captures
                        WHERE transform_id = $transform_id
                            AND {{targetPredicate}}
                    )
                    SELECT target_id, capture_id
                    FROM ranked
                    WHERE rank = 1;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    captures[reader.GetString(0)] = new TransformIssueEvidenceCapture {
                        TargetId = reader.GetString(0),
                        CaptureId = reader.GetString(1)
                    };
                }
            }
            var rowsByCapture = new Dictionary<string, IReadOnlyList<TransformIssueEvidenceRow>>(
                StringComparer.Ordinal);
            var suppliedByTarget = (suppliedCaptures?.Values ?? [])
                .Where(capture => !string.IsNullOrWhiteSpace(capture.TargetId))
                .GroupBy(capture => capture.TargetId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            foreach (var pair in captures) {
                if (suppliedByTarget.TryGetValue(pair.Key, out var supplied)
                    && string.Equals(
                        supplied.CaptureId,
                        pair.Value.CaptureId,
                        StringComparison.Ordinal)) {
                    rowsByCapture[pair.Value.CaptureId] = supplied.Rows ?? [];
                }
            }
            var missingCaptureIds = captures.Values
                .Select(capture => capture.CaptureId)
                .Where(captureId => !rowsByCapture.ContainsKey(captureId))
                .ToList();
            if (missingCaptureIds.Count > 0) {
                foreach (var pair in LoadCorrelationIssueRows(
                    connection,
                    transaction,
                    transformId,
                    missingCaptureIds)) {
                    rowsByCapture[pair.Key] = pair.Value;
                }
            }
            return captures.ToDictionary(
                pair => pair.Key,
                pair => pair.Value with {
                    Rows = rowsByCapture.GetValueOrDefault(pair.Value.CaptureId) ?? []
                },
                StringComparer.Ordinal);
        }

        /// <summary>
        /// Loads the narrow issue identity/status rows required by correlation using SQLite binary identities.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<TransformIssueEvidenceRow>>
            LoadCorrelationIssueRows(
                SqliteConnection connection,
                SqliteTransaction transaction,
                string transformId,
                IEnumerable<string> captureIds)
        {
            var rows = new Dictionary<string, List<TransformIssueEvidenceRow>>(StringComparer.Ordinal);
            foreach (var chunk in ChunkOrdinalIds(captureIds)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var capturePredicate = AddOrdinalIdPredicate(
                    command,
                    chunk,
                    "capture_id",
                    "correlation_capture");
                command.CommandText = $$"""
                    SELECT capture_id,
                        ordinal,
                        issue_id,
                        fingerprint,
                        code,
                        status
                    FROM issue_evidence_rows
                    WHERE transform_id = $transform_id
                        AND {{capturePredicate}}
                    ORDER BY capture_id, ordinal;
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var captureId = reader.GetString(0);
                    if (!rows.TryGetValue(captureId, out var captureRows)) {
                        captureRows = [];
                        rows[captureId] = captureRows;
                    }
                    captureRows.Add(new TransformIssueEvidenceRow {
                        Ordinal = reader.GetInt32(1),
                        IssueId = reader.IsDBNull(2) ? null : reader.GetString(2),
                        Fingerprint = reader.IsDBNull(3) ? null : reader.GetString(3),
                        Code = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Status = reader.GetString(5)
                    });
                }
            }
            return rows.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TransformIssueEvidenceRow>)pair.Value,
                StringComparer.Ordinal);
        }

        /// <summary>
        /// Splits binary identifiers into bounded parameter batches.
        /// </summary>
        private static IEnumerable<IReadOnlyList<string>> ChunkOrdinalIds(IEnumerable<string> values)
        {
            var ids = (values ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            for (var index = 0; index < ids.Count; index += TargetIdPredicateChunkSize) {
                yield return ids.Skip(index).Take(TargetIdPredicateChunkSize).ToList();
            }
        }

        /// <summary>
        /// Adds binary identifier parameters and returns their predicate.
        /// </summary>
        private static string AddOrdinalIdPredicate(
            SqliteCommand command,
            IReadOnlyList<string> ids,
            string columnName,
            string parameterPrefix)
        {
            var parameters = (ids ?? [])
                .Select((id, index) => {
                    var name = $"${parameterPrefix}_{index}";
                    AddParameter(command, name, id);
                    return name;
                })
                .ToList();
            return parameters.Count == 0
                ? "0 = 1"
                : $"{columnName} IN ({string.Join(", ", parameters)})";
        }

        /// <summary>
        /// Retains one unresolved-first row per capture issue identity and indexes both supported identities.
        /// </summary>
        private static IReadOnlyDictionary<string, Dictionary<string, List<TransformIssueEvidenceRow>>>
            IndexIssueRows(
                IReadOnlyDictionary<string, IReadOnlyList<TransformIssueEvidenceRow>> rowsByCapture)
        {
            var indexed = new Dictionary<string, Dictionary<string, List<TransformIssueEvidenceRow>>>(
                StringComparer.Ordinal);
            foreach (var pair in rowsByCapture) {
                var byIdentity = new Dictionary<string, List<TransformIssueEvidenceRow>>(
                    StringComparer.Ordinal);
                indexed[pair.Key] = byIdentity;
                var representatives = (pair.Value ?? [])
                    .Where(row => !string.IsNullOrWhiteSpace(row.IssueId)
                        || !string.IsNullOrWhiteSpace(row.Fingerprint))
                    .GroupBy(
                        row => row.IssueId ?? row.Fingerprint,
                        StringComparer.Ordinal)
                    .Select(group => group
                        .OrderBy(row => IssueStatusRank(row.Status))
                        .ThenBy(row => row.Ordinal)
                        .First());
                foreach (var row in representatives) {
                    AddIssueIdentity(byIdentity, row.IssueId, row);
                    if (!string.Equals(row.IssueId, row.Fingerprint, StringComparison.Ordinal)) {
                        AddIssueIdentity(byIdentity, row.Fingerprint, row);
                    }
                }
            }
            return indexed;
        }

        /// <summary>
        /// Adds one issue identity to its capture index.
        /// </summary>
        private static void AddIssueIdentity(
            IDictionary<string, List<TransformIssueEvidenceRow>> rowsByIdentity,
            string identity,
            TransformIssueEvidenceRow row)
        {
            if (string.IsNullOrWhiteSpace(identity)) return;
            if (!rowsByIdentity.TryGetValue(identity, out var rows)) {
                rows = [];
                rowsByIdentity[identity] = rows;
            }
            rows.Add(row);
        }

        /// <summary>
        /// Finds ranked issue rows for one capture identity.
        /// </summary>
        private static IReadOnlyList<TransformIssueEvidenceRow> FindIssueRows(
            IReadOnlyDictionary<string, Dictionary<string, List<TransformIssueEvidenceRow>>> evidenceByCapture,
            string captureId,
            string evidenceId)
        {
            if (string.IsNullOrWhiteSpace(captureId)
                || string.IsNullOrWhiteSpace(evidenceId)
                || !evidenceByCapture.TryGetValue(captureId, out var byIdentity)
                || !byIdentity.TryGetValue(evidenceId, out var rows)) {
                return [];
            }
            return rows;
        }

        /// <summary>
        /// Creates one issue edge with current status override.
        /// </summary>
        private static TransformEvidenceEdge CreateIssueEdge(
            StoredIssueEdge stored,
            TransformIssueEvidenceRow original,
            TransformIssueEvidenceRow current) =>
            new(
                stored.EditKey,
                stored.EditGroupId,
                stored.File,
                stored.PostFixLine,
                TransformEvidenceKinds.Issue,
                stored.EvidenceId,
                stored.EvidenceRole,
                stored.DiffSide,
                stored.Method,
                current?.Code ?? original.Code,
                current?.Status ?? original.Status,
                stored.TargetId,
                stored.FactId);

        /// <summary>
        /// Returns unresolved-first issue status rank.
        /// </summary>
        private static int IssueStatusRank(string status) =>
            status switch {
                TransformIssueEvidenceStatuses.Unresolved => 0,
                TransformIssueEvidenceStatuses.Unverified => 1,
                TransformIssueEvidenceStatuses.Resolved => 2,
                _ => 3
            };

        /// <summary>
        /// Stored issue edge awaiting current status projection.
        /// </summary>
        /// <param name="EditKey">Concrete edit identity.</param>
        /// <param name="EditGroupId">Containing edit-group identity.</param>
        /// <param name="File">Changed file path.</param>
        /// <param name="PostFixLine">New-side changed line.</param>
        /// <param name="EvidenceId">Issue identity.</param>
        /// <param name="EvidenceRole">Optional issue role.</param>
        /// <param name="DiffSide">Correlated diff side.</param>
        /// <param name="Method">Correlation method.</param>
        /// <param name="TargetId">Owning target identity.</param>
        /// <param name="CaptureId">Original issue capture identity.</param>
        /// <param name="FactId">Selected normalized fact identity.</param>
        private sealed record StoredIssueEdge(
            string EditKey,
            string EditGroupId,
            string File,
            int? PostFixLine,
            string EvidenceId,
            string EvidenceRole,
            string DiffSide,
            string Method,
            string TargetId,
            string CaptureId,
            string FactId);

        /// <summary>
        /// Adds optional edit-group and target predicates shared by evidence-edge queries.
        /// </summary>
        private static string AddEvidenceEdgeScopePredicate(
            SqliteCommand command,
            string groupId,
            string targetId)
        {
            var predicates = new List<string>();
            if (!string.IsNullOrWhiteSpace(groupId)) {
                AddParameter(command, "$scope_group_id", groupId);
                predicates.Add("e.edit_group_id = $scope_group_id");
            }
            if (!string.IsNullOrWhiteSpace(targetId)) {
                AddParameter(command, "$scope_target_id", targetId);
                predicates.Add("ee.target_id = $scope_target_id COLLATE NOCASE");
            }
            return predicates.Count == 0
                ? string.Empty
                : $"AND {string.Join(" AND ", predicates)}";
        }

        /// <summary>
        /// Reads one generic deterministic evidence relation from a common query projection.
        /// </summary>
        private static TransformEvidenceEdge ReadEvidenceEdge(SqliteDataReader reader, string evidenceKind) =>
            new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                evidenceKind,
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                null,
                reader.FieldCount > 12 && !reader.IsDBNull(12)
                    ? reader.GetString(12)
                    : null,
                ReadEvidenceEdit(reader));

        /// <summary>
        /// Hydrates persisted edit geometry appended to an evidence-edge projection.
        /// </summary>
        private static EditOccurrence ReadEvidenceEdit(SqliteDataReader reader) =>
            reader.FieldCount <= 17
                ? null
                : new EditOccurrence(
                   reader.GetString(0),
                   reader.GetString(2),
                   reader.GetInt32(13),
                   reader.GetInt32(14),
                   reader.GetInt32(15),
                   reader.GetInt32(16),
                   reader.GetInt32(17)) {
                   ScopeId = reader.GetString(10)
                };

        /// <summary>
        /// Hydrates selected facts once per unique edge identity.
        /// </summary>
        private static IReadOnlyList<TransformEvidenceEdge> AttachEvidenceFacts(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyList<TransformEvidenceEdge> edges)
        {
            var factIds = (edges ?? [])
                .Select(edge => edge.FactId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (factIds.Count == 0) return edges ?? [];
            var facts = ReadChangeFactsById(
                connection,
                transaction,
                transformId,
                factIds);
            return [.. edges.Select(edge =>
                edge with {
                    Fact = edge.FactId is null
                        ? null
                        : facts.GetValueOrDefault(ChangeFactIdentity(
                            edge.TargetId,
                            edge.EditKey,
                            edge.FactId))
                })];
        }

        /// <summary>
        /// Reads normalized facts by bounded id batches.
        /// </summary>
        private static IReadOnlyDictionary<string, ChangeFactRecord> ReadChangeFactsById(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyCollection<string> factIds)
        {
            var facts = new Dictionary<string, ChangeFactRecord>(StringComparer.Ordinal);
            foreach (var chunk in ChunkOrdinalIds(factIds)) {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var predicate = AddOrdinalIdPredicate(
                    command,
                    chunk,
                    "f.fact_id",
                    "change_fact");
                command.CommandText = $"""
                    SELECT {ChangeFactColumnProjection}
                    FROM edit_code_fact f
                    WHERE f.transform_id = $transform_id
                        AND {predicate};
                    """;
                AddParameter(command, "$transform_id", transformId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    var fact = ReadChangeFact(reader);
                    facts[ChangeFactIdentity(
                        targetId,
                        fact.EditKey,
                        fact.FactId)] = fact;
                }
            }
            return facts;
        }

        /// <summary>
        /// Reads one normalized fact from the shared projection.
        /// </summary>
        private static ChangeFactRecord ReadChangeFact(
            SqliteDataReader reader) =>
            new(
                reader.GetString(2),
                reader.GetString(1),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                ReadChangeFactRange(reader, 7),
                ReadChangeFactRange(reader, 11),
                reader.IsDBNull(15)
                    ? null
                    : new ChangeFactPoint(
                        reader.GetInt32(15),
                        reader.GetInt32(16)),
                ReadChangeFactOwner(reader, 17, 18),
                ReadChangeFactOwner(reader, 22, 23));

        /// <summary>
        /// Reads one nullable range from four consecutive columns.
        /// </summary>
        private static ChangeFactRange ReadChangeFactRange(
            SqliteDataReader reader,
            int startIndex) =>
            reader.IsDBNull(startIndex)
                ? null
                : new ChangeFactRange(
                    reader.GetInt32(startIndex),
                    reader.GetInt32(startIndex + 1),
                    reader.GetInt32(startIndex + 2),
                    reader.GetInt32(startIndex + 3));

        /// <summary>
        /// Reads one nullable structural owner and range.
        /// </summary>
        private static ChangeFactOwner ReadChangeFactOwner(
            SqliteDataReader reader,
            int kindIndex,
            int rangeIndex) =>
            reader.IsDBNull(kindIndex)
                ? null
                : new ChangeFactOwner(
                    reader.GetString(kindIndex),
                    ReadChangeFactRange(reader, rangeIndex));

        /// <summary>
        /// Creates one binary lookup key for a persisted fact.
        /// </summary>
        private static string ChangeFactIdentity(
            string targetId,
            string editKey,
            string factId) =>
            string.Join(
                '\u001f',
                targetId ?? string.Empty,
                editKey ?? string.Empty,
                factId ?? string.Empty);
        /// <summary>
        /// Loads current source-revision pattern instances and exact occurrences.
        /// </summary>
        internal IReadOnlyDictionary<string, IReadOnlyList<ChangePatternInstance>> LoadCurrentPatternChangeInstances(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            string patternId = null)
        {
            ArgumentNullException.ThrowIfNull(transform);
            var selectedTargets = (targetIds ?? [])
                .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var snapshot = BeginReadSnapshot(connection);
            var result = LoadCurrentPatternChangeInstances(
                connection,
                transform.Id,
                selectedTargets,
                patternId);
            snapshot.Commit();
            return result;
        }
        /// <summary>
        /// Loads current pattern instances using an existing read snapshot.
        /// </summary>
        private static IReadOnlyDictionary<string, IReadOnlyList<ChangePatternInstance>> LoadCurrentPatternChangeInstances(
            SqliteConnection connection,
            string transformId,
            IReadOnlyCollection<string> selectedTargets,
            string patternId = null)
        {
            var instances = new Dictionary<string, ChangePatternInstance>(StringComparer.Ordinal);
            var occurrences = new Dictionary<string, List<ChangePatternOccurrence>>(StringComparer.Ordinal);
            foreach (var chunk in ChunkTargetIds(selectedTargets)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(
                    command,
                    chunk,
                    "instance.target_id");
                command.CommandText = $"""
                    SELECT instance.target_id,
                        instance.instance_id,
                        instance.pattern_id,
                        instance.status,
                        instance.reason_code,
                        instance.file,
                        instance.edit_key,
                        occurrence.occurrence_id,
                        occurrence.form_name,
                        occurrence.form_role,
                        occurrence.diff_side,
                        occurrence.file,
                        occurrence.start_line,
                        occurrence.start_column,
                        occurrence.end_line,
                        occurrence.end_column,
                        occurrence.edit_key,
                        occurrence.fact_id
                    FROM pattern_change_instance instance
                    JOIN target_execution_state current_state
                        ON current_state.transform_id = instance.transform_id
                        AND current_state.target_id = instance.target_id
                        AND current_state.source_revision = instance.source_revision
                    LEFT JOIN pattern_change_occurrence occurrence
                        ON occurrence.transform_id = instance.transform_id
                        AND occurrence.target_id = instance.target_id
                        AND occurrence.instance_id = instance.instance_id
                    WHERE instance.transform_id = $transform_id
                        AND {targetPredicate}
                        AND ($pattern_id IS NULL
                            OR instance.pattern_id = $pattern_id COLLATE NOCASE)
                    ORDER BY instance.target_id COLLATE NOCASE,
                        instance.pattern_id COLLATE NOCASE,
                        instance.file COLLATE NOCASE,
                        instance.instance_id,
                        occurrence.diff_side,
                        occurrence.start_line,
                        occurrence.start_column,
                        occurrence.occurrence_id;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$pattern_id", patternId.TrimToNull());
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var targetId = reader.GetString(0);
                    var instanceId = reader.GetString(1);
                    var key = string.Join('\u001f', targetId, instanceId);
                    if (!instances.ContainsKey(key)) {
                        instances[key] = new ChangePatternInstance(
                            instanceId,
                            reader.GetString(2),
                            reader.GetString(3),
                            reader.GetString(4),
                            reader.GetString(5),
                            reader.IsDBNull(6) ? null : reader.GetString(6),
                            []);
                        occurrences[key] = [];
                    }
                    if (reader.IsDBNull(7)) {
                        continue;
                    }
                    occurrences[key].Add(new ChangePatternOccurrence(
                        reader.GetString(7),
                        reader.GetString(2),
                        reader.GetString(8),
                        reader.GetString(9),
                        reader.GetString(10),
                        reader.GetString(11),
                        reader.GetInt32(12),
                        reader.GetInt32(13),
                        reader.GetInt32(14),
                        reader.GetInt32(15),
                        reader.IsDBNull(16) ? null : reader.GetString(16),
                        reader.IsDBNull(17) ? null : reader.GetString(17)));
                }
            }
            return instances
                .Select(pair => new {
                    TargetId = pair.Key.Split('\u001f', 2)[0],
                    Instance = pair.Value with {
                        Occurrences = occurrences[pair.Key]
                    }
                })
                .GroupBy(item => item.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<ChangePatternInstance>)[.. group
                        .Select(item => item.Instance)
                        .OrderBy(instance => instance.PatternId, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(instance => instance.FilePath, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(instance => instance.EditKey, StringComparer.Ordinal)
                        .ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)],
                    StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads lightweight fact counts for current target files.
        /// </summary>
        internal IReadOnlyList<TransformChangeFactFileCount> LoadCurrentChangeFactFileCounts(
            Transform transform,
            IReadOnlyCollection<string> targetIds)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var counts = new List<TransformChangeFactFileCount>();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(
                    command,
                    chunk,
                    "e.target_id");
                command.CommandText = $"""
                    SELECT e.target_id, e.file, COUNT(*)
                    FROM edit_code_fact f
                    JOIN edit e
                        ON e.transform_id = f.transform_id
                        AND e.target_id = f.target_id
                        AND e.edit_key = f.edit_key
                    JOIN target_execution_state current_state
                        ON current_state.transform_id = e.transform_id
                        AND current_state.target_id = e.target_id
                        AND current_state.source_revision = e.source_revision
                    WHERE f.transform_id = $transform_id
                        AND {targetPredicate}
                    GROUP BY e.target_id, e.file
                    ORDER BY e.target_id COLLATE NOCASE, e.file COLLATE NOCASE;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    counts.Add(new TransformChangeFactFileCount(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetInt32(2)));
                }
            }
            return counts;
        }

        /// <summary>
        /// Loads all normalized facts for one current changed file.
        /// </summary>
        internal IReadOnlyList<ChangeFactRecord> LoadChangeFactsForFile(
            Transform transform,
            string targetId,
            params string[] filePaths)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            var paths = (filePaths ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (paths.Count == 0) return [];
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var command = connection.CreateCommand();
            var predicates = paths.Select((path, index) => {
                var parameter = $"$change_fact_path_{index}";
                AddParameter(command, parameter, path);
                return $"e.file = {parameter} COLLATE NOCASE";
            });
            command.CommandText = $"""
                SELECT {ChangeFactColumnProjection}
                FROM edit_code_fact f
                JOIN edit e
                    ON e.transform_id = f.transform_id
                    AND e.target_id = f.target_id
                    AND e.edit_key = f.edit_key
                JOIN target_execution_state current_state
                    ON current_state.transform_id = e.transform_id
                    AND current_state.target_id = e.target_id
                    AND current_state.source_revision = e.source_revision
                WHERE f.transform_id = $transform_id
                    AND f.target_id = $target_id COLLATE NOCASE
                    AND ({string.Join(" OR ", predicates)})
                ORDER BY e.hunk_index, e.old_start, e.new_start, f.ordinal;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", targetId);
            using var reader = command.ExecuteReader();
            var facts = new List<ChangeFactRecord>();
            while (reader.Read()) {
                facts.Add(ReadChangeFact(reader));
            }
            return facts;
        }

        /// <summary>
        /// Returns persisted shape names for the supplied subject hashes.
        /// </summary>
        internal IReadOnlyDictionary<string, IReadOnlySet<string>> LoadExistingCodeShapeNames(
            Transform transform,
            IReadOnlyCollection<string> subjectHashes)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var existing = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            if (subjectHashes is null || subjectHashes.Count == 0) {
                return new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            foreach (var chunk in ChunkTargetIds(subjectHashes)) {
                using var command = connection.CreateCommand();
                var predicate = AddCaptureIdPredicate(command, chunk, "subject_hash");
                command.CommandText = $"SELECT subject_hash, name FROM code_shapes WHERE transform_id = $transform_id AND {predicate}";
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    var subjectHash = reader.GetString(0);
                    if (!existing.TryGetValue(subjectHash, out var names)) {
                        names = new HashSet<string>(StringComparer.Ordinal);
                        existing.Add(subjectHash, names);
                    }
                    names.Add(reader.GetString(1));
                }
            }
            return existing.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlySet<string>)pair.Value,
                StringComparer.Ordinal);
        }

        /// <summary>
        /// Loads current-revision issue-level change attribution outcomes for selected targets.
        /// </summary>
        internal IReadOnlyDictionary<TransformIssueChangeAttributionKey, TransformIssueChangeAttribution>
            LoadCurrentIssueChangeAttributions(
                Transform transform,
                IReadOnlyCollection<string> targetIds)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var attributions = new Dictionary<
                TransformIssueChangeAttributionKey,
                TransformIssueChangeAttribution>();
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            foreach (var chunk in ChunkTargetIds(targetIds)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(
                    command,
                    chunk,
                    "attribution.target_id");
                command.CommandText = $"""
                    SELECT attribution.target_id,
                        attribution.issue_capture_id,
                        attribution.issue_row_ordinal,
                        attribution.status
                    FROM issue_change_attribution attribution
                    JOIN target_execution_state current_state
                        ON current_state.transform_id = attribution.transform_id
                        AND current_state.target_id = attribution.target_id
                        AND current_state.source_revision = attribution.source_revision
                    WHERE attribution.transform_id = $transform_id
                        AND {targetPredicate}
                    ORDER BY attribution.target_id,
                        attribution.issue_capture_id,
                        attribution.issue_row_ordinal;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    attributions.Add(
                        new TransformIssueChangeAttributionKey(
                            reader.GetString(0),
                            reader.GetString(1),
                            reader.GetInt32(2)),
                        new TransformIssueChangeAttribution(
                            reader.GetString(3)));
                }
            }
            return attributions;
        }

        /// <summary>
        /// Loads original capture-scoped issue shapes referenced by selected targets.
        /// </summary>
        internal IReadOnlyDictionary<TransformIssueCaptureShapeKey, CodeShapeSet> LoadIssueCaptureCodeShapes(
            Transform transform,
            IReadOnlyCollection<string> targetIds)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var selectedTargets = (targetIds ?? [])
                .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selectedTargets.Count == 0) {
                return new Dictionary<TransformIssueCaptureShapeKey, CodeShapeSet>();
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            var contractRevision = transform.ContractMetadata?.Revision;
            var rows = new List<PersistedIssueShapeRow>();
            foreach (var chunk in ChunkTargetIds(selectedTargets)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(
                    command,
                    chunk,
                    "target_issue.target_id");
                command.CommandText = $"""
                    SELECT DISTINCT binding.source_id,
                        binding.source_ordinal,
                        subject.language,
                        shape.name,
                        shape.shape_key,
                        shape.representation
                    FROM code_shape_bindings binding
                    JOIN target_issues target_issue
                        ON target_issue.transform_id = binding.transform_id
                        AND target_issue.issue_capture_id = binding.source_id
                        AND target_issue.issue_row_ordinal = binding.source_ordinal
                    JOIN issue_captures capture
                        ON capture.transform_id = target_issue.transform_id
                        AND capture.capture_id = target_issue.issue_capture_id
                    JOIN code_shape_subjects subject
                        ON subject.transform_id = binding.transform_id
                        AND subject.subject_hash = binding.subject_hash
                    JOIN code_shapes shape
                        ON shape.transform_id = binding.transform_id
                        AND shape.subject_hash = binding.subject_hash
                    WHERE binding.transform_id = $transform_id
                        AND binding.role = $role
                        AND binding.target_id IS NULL
                        AND binding.execution_revision IS NULL
                        AND target_issue.contract_revision IS $contract_revision
                        AND capture.contract_digest = $contract_digest
                        AND {targetPredicate}
                    ORDER BY binding.source_id, binding.source_ordinal, shape.name;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$role", TransformCodeShapeRoles.IssueLocation);
                AddParameter(command, "$contract_revision", contractRevision);
                AddParameter(command, "$contract_digest", transform.ContractMetadata?.Digest);
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    rows.Add(new PersistedIssueShapeRow(
                        new TransformIssueCaptureShapeKey(
                            reader.GetString(0),
                            reader.GetInt32(1)),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetString(4),
                        reader.GetString(5)));
                }
            }
            return rows
                .GroupBy(row => row.Key)
                .ToDictionary(
                    group => group.Key,
                    group => BuildCodeShapeSet(
                        group.First().Language,
                        group.Select(row => (
                            row.Name,
                            row.ShapeKey,
                            row.Representation))));
        }

        /// <summary>
        /// Loads persisted real-source shapes for current pattern occurrences.
        /// </summary>
        internal IReadOnlyDictionary<string, IReadOnlyDictionary<string, CodeShapeSet>> LoadCurrentPatternOccurrenceCodeShapes(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            string patternId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var selectedTargets = (targetIds ?? [])
                .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selectedTargets.Count == 0) {
                return new Dictionary<string, IReadOnlyDictionary<string, CodeShapeSet>>(
                    StringComparer.OrdinalIgnoreCase);
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            var rows = new List<PersistedPatternOccurrenceShapeRow>();
            foreach (var chunk in ChunkTargetIds(selectedTargets)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(
                    command,
                    chunk,
                    "occurrence.target_id");
                command.CommandText = $"""
                    SELECT occurrence.target_id,
                        occurrence.occurrence_id,
                        subject.language,
                        shape.name,
                        shape.shape_key,
                        shape.representation
                    FROM pattern_change_occurrence occurrence
                    JOIN pattern_change_instance instance
                        ON instance.transform_id = occurrence.transform_id
                        AND instance.target_id = occurrence.target_id
                        AND instance.instance_id = occurrence.instance_id
                    JOIN code_shape_bindings binding
                        ON binding.transform_id = occurrence.transform_id
                        AND binding.target_id = occurrence.target_id
                        AND binding.source_id = occurrence.occurrence_id
                        AND binding.source_ordinal = 0
                    JOIN code_shape_subjects subject
                        ON subject.transform_id = binding.transform_id
                        AND subject.subject_hash = binding.subject_hash
                    JOIN code_shapes shape
                        ON shape.transform_id = binding.transform_id
                        AND shape.subject_hash = binding.subject_hash
                    WHERE occurrence.transform_id = $transform_id
                        AND {targetPredicate}
                        AND ($pattern_id IS NULL
                            OR occurrence.pattern_id = $pattern_id COLLATE NOCASE)
                    ORDER BY occurrence.target_id COLLATE NOCASE,
                        occurrence.occurrence_id,
                        shape.name;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$pattern_id", patternId.TrimToNull());
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    rows.Add(new PersistedPatternOccurrenceShapeRow(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetString(4),
                        reader.GetString(5)));
                }
            }
            return rows
                .GroupBy(row => row.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    targetGroup => targetGroup.Key,
                    targetGroup => (IReadOnlyDictionary<string, CodeShapeSet>)targetGroup
                        .GroupBy(row => row.OccurrenceId, StringComparer.Ordinal)
                        .ToDictionary(
                            occurrenceGroup => occurrenceGroup.Key,
                            occurrenceGroup => BuildCodeShapeSet(
                                occurrenceGroup.First().Language,
                                occurrenceGroup.Select(row => (
                                    row.Name,
                                    row.ShapeKey,
                                    row.Representation))),
                            StringComparer.Ordinal),
                    StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads distinct current real-source shape candidates for one pattern.
        /// </summary>
        internal IReadOnlyList<TransformPatternShapeCandidate> LoadCurrentPatternShapeCandidates(
            Transform transform,
            IReadOnlyCollection<string> targetIds,
            string patternId)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var selectedTargets = (targetIds ?? [])
                .Where(targetId => !string.IsNullOrWhiteSpace(targetId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selectedTargets.Count == 0) {
                return [];
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            var rows = new List<PersistedPatternShapeCandidateRow>();
            foreach (var chunk in ChunkTargetIds(selectedTargets)) {
                using var command = connection.CreateCommand();
                var targetPredicate = AddTargetIdPredicate(
                    command,
                    chunk,
                    "occurrence.target_id");
                command.CommandText = $"""
                    SELECT occurrence.target_id,
                        occurrence.instance_id,
                        occurrence.form_name,
                        occurrence.form_role,
                        occurrence.diff_side,
                        binding.subject_hash,
                        subject.language,
                        shape.name,
                        shape.shape_key,
                        shape.representation
                    FROM pattern_change_occurrence occurrence
                    JOIN pattern_change_instance instance
                        ON instance.transform_id = occurrence.transform_id
                        AND instance.target_id = occurrence.target_id
                        AND instance.instance_id = occurrence.instance_id
                    JOIN code_shape_bindings binding
                        ON binding.transform_id = occurrence.transform_id
                        AND binding.target_id = occurrence.target_id
                        AND binding.source_id = occurrence.occurrence_id
                        AND binding.source_ordinal = 0
                    JOIN code_shape_subjects subject
                        ON subject.transform_id = binding.transform_id
                        AND subject.subject_hash = binding.subject_hash
                    JOIN code_shapes shape
                        ON shape.transform_id = binding.transform_id
                        AND shape.subject_hash = binding.subject_hash
                    WHERE occurrence.transform_id = $transform_id
                        AND {targetPredicate}
                        AND ($pattern_id IS NULL
                            OR occurrence.pattern_id = $pattern_id COLLATE NOCASE)
                    GROUP BY occurrence.target_id,
                        occurrence.instance_id,
                        occurrence.form_name,
                        occurrence.form_role,
                        occurrence.diff_side,
                        binding.subject_hash,
                        subject.language,
                        shape.name,
                        shape.shape_key,
                        shape.representation
                    ORDER BY occurrence.target_id,
                        occurrence.instance_id,
                        occurrence.form_name,
                        occurrence.form_role,
                        occurrence.diff_side,
                        binding.subject_hash,
                        shape.name;
                    """;
                AddParameter(command, "$transform_id", transform.Id);
                AddParameter(command, "$pattern_id", patternId.TrimToNull());
                using var reader = command.ExecuteReader();
                while (reader.Read()) {
                    rows.Add(new PersistedPatternShapeCandidateRow(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetString(4),
                        reader.GetString(5),
                        reader.GetString(6),
                        reader.GetString(7),
                        reader.GetString(8),
                        reader.GetString(9)));
                }
            }
            var subjectCandidates = rows
                .GroupBy(row => (
                    row.TargetId,
                    row.InstanceId,
                    row.FormName,
                    row.FormRole,
                    row.Side,
                    row.SubjectHash))
                .Select(group => new TransformPatternShapeCandidate(
                    group.Key.TargetId,
                    group.Key.InstanceId,
                    group.Key.FormName,
                    group.Key.FormRole,
                    group.Key.Side,
                    BuildCodeShapeSet(
                        group.First().Language,
                        group.Select(row => (
                            row.Name,
                            row.ShapeKey,
                            row.Representation)))))
                .ToList();
            return [.. subjectCandidates
                .OrderBy(candidate => candidate.TargetId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(candidate => candidate.InstanceId, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.FormName, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.FormRole, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Side, StringComparer.Ordinal)
                .ThenBy(PatternShapeCandidateIdentity, StringComparer.Ordinal)];
        }

        /// <summary>
        /// Builds the stable identity used to merge equivalent pattern shape candidates.
        /// </summary>
        private static string PatternShapeCandidateIdentity(
            TransformPatternShapeCandidate candidate) =>
            string.Join('\u001f',
                candidate.FormName,
                candidate.FormRole,
                candidate.Side,
                candidate.Shapes?.Language,
                string.Join('\u001e', (candidate.Shapes?.Shapes ?? []).Select(shape =>
                    string.Join('\u001d',
                        shape.Name,
                        shape.Key,
                        shape.Representation))));

        /// <summary>
        /// Projects persisted shape rows into one stable, name-deduplicated shape set.
        /// </summary>
        private static CodeShapeSet BuildCodeShapeSet(
            string language,
            IEnumerable<(string Name, string ShapeKey, string Representation)> rows) =>
            new(
                language,
                [.. rows
                    .GroupBy(row => row.Name, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .OrderBy(row => row.Name, StringComparer.Ordinal)
                    .Select(row => new CodeShape(
                        row.Name,
                        row.ShapeKey,
                        row.Representation))]);

        /// <summary>
        /// Loads current edit regions and their optional persisted before and after shapes.
        /// </summary>
        internal TransformDiffStructure LoadDiffStructure(
            Transform transform,
            string targetId,
            string sourcePath,
            string filePath)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId, nameof(targetId));
            ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath, nameof(sourcePath));
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var revisionCommand = connection.CreateCommand();
            revisionCommand.CommandText = """
                SELECT MIN(execution_revision), MAX(execution_revision)
                FROM edit
                WHERE transform_id = $transform_id
                    AND target_id = $target_id COLLATE NOCASE
                    AND file = $file COLLATE NOCASE;
                """;
            AddParameter(revisionCommand, "$transform_id", transform.Id);
            AddParameter(revisionCommand, "$target_id", targetId);
            AddParameter(revisionCommand, "$file", filePath);
            int? executionRevision = null;
            using (var revisionReader = revisionCommand.ExecuteReader()) {
                if (revisionReader.Read() && !revisionReader.IsDBNull(0)) {
                    var minimumRevision = revisionReader.GetInt32(0);
                    var maximumRevision = revisionReader.GetInt32(1);
                    if (minimumRevision != maximumRevision) {
                        throw new InvalidDataException(
                            $"Current edits for target `{targetId}` and file `{filePath}` span multiple execution revisions.");
                    }
                    executionRevision = minimumRevision;
                }
            }
            if (executionRevision is null) return null;
            var sourceId = TransformCodeShapeStore.CreateDiffSourceId(
                targetId,
                sourcePath,
                executionRevision.Value);
            using var command = connection.CreateCommand();
            command.CommandText = """
                WITH ordered_edits AS (
                    SELECT old_start,
                        old_count,
                        new_start,
                        new_count,
                        ROW_NUMBER() OVER (
                            ORDER BY hunk_index, old_start, new_start, edit_key) AS ordinal
                    FROM edit
                    WHERE transform_id = $transform_id
                        AND target_id = $target_id COLLATE NOCASE
                        AND file = $file COLLATE NOCASE
                )
                SELECT e.ordinal,
                    e.old_start,
                    e.old_count,
                    e.new_start,
                    e.new_count,
                    binding.role,
                    binding.subject_hash,
                    subject.language,
                    shape.name,
                    shape.shape_key,
                    shape.representation
                FROM ordered_edits e
                LEFT JOIN code_shape_bindings binding
                    ON binding.transform_id = $transform_id
                    AND binding.role IN ('diff-before', 'diff-after')
                    AND binding.source_id = $source_id
                    AND binding.source_ordinal = e.ordinal
                LEFT JOIN code_shape_subjects subject
                    ON subject.transform_id = binding.transform_id
                    AND subject.subject_hash = binding.subject_hash
                LEFT JOIN code_shapes shape
                    ON shape.transform_id = binding.transform_id
                    AND shape.subject_hash = binding.subject_hash
                ORDER BY e.ordinal, binding.role, shape.name;
                """;
            AddParameter(command, "$transform_id", transform.Id);
            AddParameter(command, "$target_id", targetId);
            AddParameter(command, "$file", filePath);
            AddParameter(command, "$source_id", sourceId);
            var rows = new List<PersistedShapeRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) {
                rows.Add(new PersistedShapeRow(
                    reader.GetInt32(0),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10)));
            }
            var regionGroups = rows
                .GroupBy(row => (
                    row.Index,
                    row.OldStart,
                    row.OldCount,
                    row.NewStart,
                    row.NewCount))
                .OrderBy(group => group.Key.Index)
                .ToList();
            var shapeSetIds = new Dictionary<string, string>(StringComparer.Ordinal);
            var shapeSetIdsByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            var shapeSets = new List<TransformDiffShapeSet>();
            foreach (var subjectGroup in rows
                .Where(row => row.SubjectHash is not null
                    && row.Name is not null
                    && row.Key is not null)
                .GroupBy(row => row.SubjectHash, StringComparer.Ordinal)) {
                var orderedShapes = subjectGroup
                    .DistinctBy(row => row.Name)
                    .OrderBy(row => row.Name, StringComparer.Ordinal)
                    .ToList();
                var language = subjectGroup.First().Language ?? "Text";
                var shapeSetKeyParts = new List<string> { language };
                shapeSetKeyParts.AddRange(orderedShapes.SelectMany(row => new[] {
                        row.Name,
                        row.Key,
                        row.Representation
                    }));
                var shapeSetKey = string.Join(
                    '\u001f',
                    shapeSetKeyParts);
                if (shapeSetIdsByKey.TryGetValue(shapeSetKey, out var existingId)) {
                    shapeSetIds.Add(subjectGroup.Key, existingId);
                    continue;
                }
                var id = $"s{shapeSets.Count + 1}";
                shapeSetIds.Add(subjectGroup.Key, id);
                shapeSetIdsByKey.Add(shapeSetKey, id);
                shapeSets.Add(new TransformDiffShapeSet(
                    id,
                    language,
                    [.. orderedShapes.Select(row => new CodeShape(
                            row.Name,
                            row.Key,
                            row.Representation))]));
            }
            var editRegions = regionGroups.Select(group => {
                var before = ReadSubjectHash(
                    group,
                    TransformCodeShapeRoles.DiffBefore);
                var after = ReadSubjectHash(
                    group,
                    TransformCodeShapeRoles.DiffAfter);
                return new TransformDiffEditRegion(
                    group.Key.Index,
                    group.Key.OldStart,
                    group.Key.OldCount,
                    group.Key.NewStart,
                    group.Key.NewCount,
                    before is null ? null : shapeSetIds.GetValueOrDefault(before),
                    after is null ? null : shapeSetIds.GetValueOrDefault(after));
            }).ToList();
            var pairs = new Dictionary<(string Before, string After), int>();
            foreach (var region in editRegions) {
                if (region.BeforeShapeSetId is null && region.AfterShapeSetId is null) {
                    continue;
                }
                var key = (region.BeforeShapeSetId, region.AfterShapeSetId);
                pairs[key] = pairs.GetValueOrDefault(key) + 1;
            }
            return editRegions.Count == 0
                ? null
                : new TransformDiffStructure {
                    EditRegions = editRegions,
                    ShapeSets = shapeSets,
                    ShapePairs = [.. pairs.Select(pair =>
                        new TransformDiffShapePair(
                            pair.Key.Before,
                            pair.Key.After,
                            pair.Value))]
                };
        }

        /// <summary>
        /// Returns one side's persisted subject hash.
        /// </summary>
        private static string ReadSubjectHash(
            IEnumerable<PersistedShapeRow> rows,
            string role) =>
            rows
                .Where(row => string.Equals(
                    row.Role,
                    role,
                    StringComparison.Ordinal))
                .Select(row => row.SubjectHash)
                .FirstOrDefault(hash => hash is not null);

        /// <summary>
        /// One joined edit, binding, and persisted shape row used for diff hydration.
        /// </summary>
        private sealed record PersistedShapeRow(
            int Index,
            int OldStart,
            int OldCount,
            int NewStart,
            int NewCount,
            string Role,
            string SubjectHash,
            string Language,
            string Name,
            string Key,
            string Representation);

        /// <summary>
        /// One persisted named original issue shape with its capture-row identity.
        /// </summary>
        private sealed record PersistedIssueShapeRow(
            TransformIssueCaptureShapeKey Key,
            string Language,
            string Name,
            string ShapeKey,
            string Representation);

        /// <summary>
        /// One persisted named shape with its target and occurrence identity.
        /// </summary>
        private sealed record PersistedPatternOccurrenceShapeRow(
            string TargetId,
            string OccurrenceId,
            string Language,
            string Name,
            string ShapeKey,
            string Representation);

        /// <summary>
        /// One grouped persisted shape row contributing to a pattern candidate.
        /// </summary>
        private sealed record PersistedPatternShapeCandidateRow(
            string TargetId,
            string InstanceId,
            string FormName,
            string FormRole,
            string Side,
            string SubjectHash,
            string Language,
            string Name,
            string ShapeKey,
            string Representation);

        /// <summary>
        /// Creates connection-local staging tables for bounded shape preparation.
        /// </summary>
        private static void CreateCodeShapeStagingTables(
            SqliteConnection connection)
        {
            DropCodeShapeStagingTables(connection);
            ExecuteNonQuery(connection, """
                CREATE TEMP TABLE prepared_code_shape_subjects (
                    subject_hash TEXT NOT NULL PRIMARY KEY,
                    language TEXT NOT NULL
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE TEMP TABLE prepared_code_shapes (
                    subject_hash TEXT NOT NULL,
                    name TEXT NOT NULL,
                    shape_key TEXT NOT NULL,
                    representation TEXT NOT NULL,
                    PRIMARY KEY (subject_hash, name)
                ) WITHOUT ROWID;
                """);
            ExecuteNonQuery(connection, """
                CREATE TEMP TABLE prepared_code_shape_bindings (
                    role TEXT NOT NULL,
                    source_id TEXT NOT NULL,
                    source_ordinal INTEGER NOT NULL,
                    target_id TEXT NULL,
                    execution_revision INTEGER NULL,
                    subject_hash TEXT NOT NULL,
                    PRIMARY KEY (role, source_id, source_ordinal)
                ) WITHOUT ROWID;
                """);
        }

        /// <summary>
        /// Removes connection-local prepared shapes and bindings.
        /// </summary>
        private static void DropCodeShapeStagingTables(SqliteConnection connection) =>
            ExecuteNonQuery(connection, """
                DROP TABLE IF EXISTS prepared_code_shape_bindings;
                DROP TABLE IF EXISTS prepared_code_shapes;
                DROP TABLE IF EXISTS prepared_code_shape_subjects;
                """);

        /// <summary>
        /// Stages one file's prepared shape rows and releases its managed payload afterward.
        /// </summary>
        private static void StageCodeShapes(
            SqliteConnection connection,
            TransformPreparedCodeShapes prepared)
        {
            using var transaction = connection.BeginTransaction();
            using var subjectCommand = connection.CreateCommand();
            subjectCommand.Transaction = transaction;
            subjectCommand.CommandText = """
                INSERT OR REPLACE INTO prepared_code_shape_subjects (
                    subject_hash,
                    language)
                VALUES (
                    $subject_hash,
                    $language);
                """;
            AddParameter(subjectCommand, "$subject_hash", string.Empty);
            AddParameter(subjectCommand, "$language", string.Empty);
            subjectCommand.Prepare();
            foreach (var subject in prepared.Subjects) {
                subjectCommand.Parameters["$subject_hash"].Value = subject.SubjectHash;
                subjectCommand.Parameters["$language"].Value = subject.Language;
                subjectCommand.ExecuteNonQuery();
            }
            using var shapeCommand = connection.CreateCommand();
            shapeCommand.Transaction = transaction;
            shapeCommand.CommandText = """
                INSERT OR REPLACE INTO prepared_code_shapes (
                    subject_hash,
                    name,
                    shape_key,
                    representation)
                VALUES (
                    $subject_hash,
                    $name,
                    $shape_key,
                    $representation);
                """;
            AddParameter(shapeCommand, "$subject_hash", string.Empty);
            AddParameter(shapeCommand, "$name", string.Empty);
            AddParameter(shapeCommand, "$shape_key", string.Empty);
            AddParameter(shapeCommand, "$representation", string.Empty);
            shapeCommand.Prepare();
            foreach (var shape in prepared.Shapes) {
                shapeCommand.Parameters["$subject_hash"].Value = shape.SubjectHash;
                shapeCommand.Parameters["$name"].Value = shape.Name;
                shapeCommand.Parameters["$shape_key"].Value = shape.Key;
                shapeCommand.Parameters["$representation"].Value = shape.Representation;
                shapeCommand.ExecuteNonQuery();
            }
            using var bindingCommand = connection.CreateCommand();
            bindingCommand.Transaction = transaction;
            bindingCommand.CommandText = """
                INSERT OR REPLACE INTO prepared_code_shape_bindings (
                    role,
                    source_id,
                    source_ordinal,
                    target_id,
                    execution_revision,
                    subject_hash)
                VALUES (
                    $role,
                    $source_id,
                    $source_ordinal,
                    $target_id,
                    $execution_revision,
                    $subject_hash);
                """;
            AddParameter(bindingCommand, "$role", string.Empty);
            AddParameter(bindingCommand, "$source_id", string.Empty);
            AddParameter(bindingCommand, "$source_ordinal", 0);
            AddParameter(bindingCommand, "$target_id", null);
            AddParameter(bindingCommand, "$execution_revision", null);
            AddParameter(bindingCommand, "$subject_hash", string.Empty);
            bindingCommand.Prepare();
            foreach (var binding in prepared.Bindings) {
                bindingCommand.Parameters["$role"].Value = binding.Role;
                bindingCommand.Parameters["$source_id"].Value = binding.SourceId;
                bindingCommand.Parameters["$source_ordinal"].Value = binding.SourceOrdinal;
                bindingCommand.Parameters["$target_id"].Value = binding.Scope is null
                    ? DBNull.Value
                    : binding.Scope.TargetId;
                bindingCommand.Parameters["$execution_revision"].Value = binding.Scope is null
                    ? DBNull.Value
                    : binding.Scope.ExecutionRevision;
                bindingCommand.Parameters["$subject_hash"].Value = binding.SubjectHash;
                bindingCommand.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        /// <summary>
        /// Copies staged rows into durable shape tables inside the guarded materialization transaction.
        /// </summary>
        private static void PersistStagedCodeShapes(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT OR IGNORE INTO code_shape_subjects (
                        transform_id,
                        subject_hash,
                        language,
                        created_at)
                    SELECT $transform_id,
                        subject_hash,
                        language,
                        $created_at
                    FROM prepared_code_shape_subjects;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$created_at", DateTime.UtcNow);
                command.ExecuteNonQuery();
            }
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT OR REPLACE INTO code_shapes (
                        transform_id,
                        subject_hash,
                        name,
                        shape_key,
                        representation)
                    SELECT $transform_id,
                        subject_hash,
                        name,
                        shape_key,
                        representation
                    FROM prepared_code_shapes;
                    """;
                AddParameter(command, "$transform_id", transformId);
                command.ExecuteNonQuery();
            }
            using (var command = connection.CreateCommand()) {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT OR REPLACE INTO code_shape_bindings (
                        transform_id,
                        role,
                        source_id,
                        source_ordinal,
                        target_id,
                        execution_revision,
                        subject_hash,
                        created_at)
                    SELECT $transform_id,
                        role,
                        source_id,
                        source_ordinal,
                        target_id,
                        execution_revision,
                        subject_hash,
                        $created_at
                    FROM prepared_code_shape_bindings;
                    """;
                AddParameter(command, "$transform_id", transformId);
                AddParameter(command, "$created_at", DateTime.UtcNow);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Persists freshly computed subjects, shapes, and bindings in one short transaction.
        /// </summary>
        internal void PersistCodeShapes(
            Transform transform,
            IReadOnlyList<TransformCodeShapeSubjectRow> subjects,
            IReadOnlyList<TransformCodeShapeRow> shapes,
            IReadOnlyList<TransformCodeShapeBinding> bindings,
            IReadOnlyList<string> replaceRoles = null)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            var subjectRows = subjects ?? [];
            var rows = shapes ?? [];
            var links = bindings ?? [];
            if (subjectRows.Count == 0
                && rows.Count == 0
                && links.Count == 0
                && (replaceRoles?.Count ?? 0) == 0) {
                return;
            }
            using var connectionLease = OpenConnectionLease();
            var connection = connectionLease.Connection;
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            AcquireTransformWriteLock(connection, transaction, transform.Id);
            DeleteCodeShapeBindingsByRole(
                connection,
                transaction,
                transform.Id,
                replaceRoles);
            PersistCodeShapes(
                connection,
                transaction,
                transform,
                subjectRows,
                rows,
                links);
            DeleteOrphanedCodeShapeSubjects(
                connection,
                transaction,
                transform.Id);
            transaction.Commit();
        }

        /// <summary>
        /// Persists prepared shapes and bindings in an existing classification transaction.
        /// </summary>
        private static void PersistCodeShapes(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Transform transform,
            IReadOnlyList<TransformCodeShapeSubjectRow> subjects,
            IReadOnlyList<TransformCodeShapeRow> rows,
            IReadOnlyList<TransformCodeShapeBinding> links)
        {
            ArgumentNullException.ThrowIfNull(connection, nameof(connection));
            ArgumentNullException.ThrowIfNull(transaction, nameof(transaction));
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            foreach (var subject in subjects) {
                InsertCodeShapeSubject(
                    connection,
                    transaction,
                    transform.Id,
                    subject);
            }
            foreach (var row in rows) {
                InsertCodeShape(connection, transaction, transform.Id, row);
            }
            foreach (var binding in links) {
                InsertCodeShapeBinding(connection, transaction, transform.Id, binding);
            }
        }

        /// <summary>
        /// Inserts one durable shape subject.
        /// </summary>
        private static void InsertCodeShapeSubject(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformCodeShapeSubjectRow subject)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO code_shape_subjects (
                    transform_id,
                    subject_hash,
                    language,
                    created_at)
                VALUES (
                    $transform_id,
                    $subject_hash,
                    $language,
                    $created_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$subject_hash", subject.SubjectHash);
            AddParameter(command, "$language", subject.Language);
            AddParameter(command, "$created_at", DateTime.UtcNow);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Inserts one durable named shape, replacing prior extraction output.
        /// </summary>
        private static void InsertCodeShape(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformCodeShapeRow shape)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO code_shapes (
                    transform_id,
                    subject_hash,
                    name,
                    shape_key,
                    representation)
                VALUES (
                    $transform_id,
                    $subject_hash,
                    $name,
                    $shape_key,
                    $representation);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$subject_hash", shape.SubjectHash);
            AddParameter(command, "$name", shape.Name);
            AddParameter(command, "$shape_key", shape.Key);
            AddParameter(command, "$representation", shape.Representation);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Binds a transform entity to one persisted shape subject, replacing its prior binding.
        /// </summary>
        private static void InsertCodeShapeBinding(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            TransformCodeShapeBinding binding)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO code_shape_bindings (
                    transform_id,
                    role,
                    source_id,
                    source_ordinal,
                    target_id,
                    execution_revision,
                    subject_hash,
                    created_at)
                VALUES (
                    $transform_id,
                    $role,
                    $source_id,
                    $source_ordinal,
                    $target_id,
                    $execution_revision,
                    $subject_hash,
                    $created_at);
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$role", binding.Role);
            AddParameter(command, "$source_id", binding.SourceId);
            AddParameter(command, "$source_ordinal", binding.SourceOrdinal);
            AddParameter(command, "$target_id", binding.Scope?.TargetId);
            AddParameter(command, "$execution_revision", binding.Scope?.ExecutionRevision);
            AddParameter(command, "$subject_hash", binding.SubjectHash);
            AddParameter(command, "$created_at", DateTime.UtcNow);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Deletes bindings replaced by one complete role-scoped materialization.
        /// </summary>
        private static void DeleteCodeShapeBindingsByRole(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            IReadOnlyList<string> roles)
        {
            if (roles is null || roles.Count == 0) {
                return;
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var predicate = AddCaptureIdPredicate(
                command,
                [.. roles.Distinct(StringComparer.Ordinal)],
                "role");
            command.CommandText = $"""
                DELETE FROM code_shape_bindings
                WHERE transform_id = $transform_id
                    AND {predicate};
                """;
            AddParameter(command, "$transform_id", transformId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Deletes prior diff bindings for one target before inserting its current revision.
        /// </summary>
        private static void DeleteTargetCodeShapeBindings(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId,
            string targetId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM code_shape_bindings
                WHERE transform_id = $transform_id
                    AND target_id = $target_id COLLATE NOCASE;
                """;
            AddParameter(command, "$transform_id", transformId);
            AddParameter(command, "$target_id", targetId);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Deletes shape subjects no longer referenced by any evidence entity.
        /// </summary>
        private static void DeleteOrphanedCodeShapeSubjects(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string transformId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM code_shape_subjects AS subject
                WHERE subject.transform_id = $transform_id
                    AND NOT EXISTS (
                        SELECT 1
                        FROM code_shape_bindings AS binding
                        WHERE binding.transform_id = subject.transform_id
                            AND binding.subject_hash = subject.subject_hash
                    );
                """;
            AddParameter(command, "$transform_id", transformId);
            command.ExecuteNonQuery();
        }
    }
}
