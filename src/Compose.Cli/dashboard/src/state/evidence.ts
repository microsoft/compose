////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/evidence.ts
//
//  Abstract:
//      Evidence view state and file identity helpers.
//

import { targetPathKey } from "../infrastructure/identities";
import { state } from "../state";
import type { LooseRecord } from "../types";

/** Defines a source record that can be rendered in the evidence ledger. */
export interface EvidenceLedgerSource {
  type: "issue" | "validation" | "pattern";
  item: LooseRecord;
}

/** File fields used to compare evidence locations without depending on a full diff payload. */
export interface EvidenceFileIdentity {
  targetId?: string | null;
  filePath?: string | null;
  path?: string | null;
  targetWorkspaceDirectory?: string | null;
}

/** Returns the backend evidence records that should appear in the evidence ledger. */
export function evidenceLedgerSources(snapshot: LooseRecord | null | undefined): EvidenceLedgerSource[] {
  const evidence = snapshot?.evidence ?? {};
  return [
    ...((evidence.issues ?? []) as LooseRecord[]).map(item => ({ type: "issue" as const, item })),
    ...((evidence.validations ?? []) as LooseRecord[]).map(item => ({ type: "validation" as const, item })),
    ...((evidence.patterns ?? []) as LooseRecord[]).map(item => ({ type: "pattern" as const, item })),
  ];
}

/** Returns one stable target-and-path identity for an evidence file. */
export function evidenceFileKey(file: EvidenceFileIdentity | null | undefined): string {
  return targetPathKey(file?.targetId ?? "", evidenceFileDisplayPath(file));
}

/** Returns the workspace-relative display path for one evidence file. */
export function evidenceFileDisplayPath(file: EvidenceFileIdentity | null | undefined): string {
  const value = String(file?.filePath ?? "file");
  const targetId = file?.targetId;
  if (targetId) {
    const marker = `/targets/${targetId}/`;
    const markerIndex = value.indexOf(marker);
    if (markerIndex >= 0) return value.slice(markerIndex + marker.length);
  }
  const targetWorkspace = file?.targetWorkspaceDirectory;
  if (targetWorkspace && value.startsWith(`${targetWorkspace}/`)) {
    return value.slice(String(targetWorkspace).length + 1);
  }
  const workspace = state.workspaces.find(item =>
    item.workspace?.workspaceId === state.selectedWorkspaceId)?.workspace?.workspaceDirectory;
  if (workspace && value.startsWith(`${workspace}/`)) return value.slice(workspace.length + 1);
  return value;
}

/** Reports whether two evidence file identities refer to the same target-local path. */
export function evidenceFileMatches(
  left: EvidenceFileIdentity | null | undefined,
  right: EvidenceFileIdentity | null | undefined): boolean {
  if (!left || !right) return false;
  const leftTarget = String(left.targetId ?? "");
  const rightTarget = String(right.targetId ?? "");
  return (!leftTarget || !rightTarget || leftTarget === rightTarget)
    && evidenceFilePathCandidates(left).some(leftPath =>
      evidenceFilePathCandidates(right).some(rightPath =>
        evidenceFilePathMatches(leftPath, rightPath)));
}

/** Returns normalized candidate paths for evidence file comparison. */
function evidenceFilePathCandidates(file: EvidenceFileIdentity): string[] {
  const values = [
    evidenceFileDisplayPath(file),
    file?.filePath,
    file?.path,
  ].map(evidenceNormalizeFilePath).filter(Boolean);
  return [...new Set(values)];
}

/** Reports whether two normalized evidence paths have an equivalent suffix. */
function evidenceFilePathMatches(left: string, right: string): boolean {
  return left === right || left.endsWith(`/${right}`) || right.endsWith(`/${left}`);
}

/** Normalizes one evidence path for dashboard identity comparison. */
function evidenceNormalizeFilePath(value: unknown): string {
  return String(value ?? "").replace(/\\/g, "/").replace(/^\.\//, "").replace(/\/+/g, "/");
}
