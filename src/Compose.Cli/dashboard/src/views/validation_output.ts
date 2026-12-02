////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/validation_output.ts
//
//  Abstract:
//      Page-owned lazy validation output previews.
//

import { getJson,scopedApiPath } from "../infrastructure/api";
import { PageResource } from "../infrastructure/page_resource";
import { activePageSession,state } from "../state";
import type { TransformDashboardValidationOutputPreview } from "../types";

/** Builds the page-owned cache identity for one validation output artifact. */
export function validationOutputPreviewKey(
  targetId: string,
  validationId: string,
  outputPath: string): string {
  return `validation-output:${targetId}\u001f${validationId}\u001f${outputPath}`;
}

/** Drops preview errors recorded before the current page generation. */
function reconcileValidationOutputPreviewErrors(): void {
  const resource = state.activePage;
  if (!resource) return;
  const session = activePageSession(resource);
  if (session.validationOutputPreviewErrorRevision === resource.revision) return;
  session.validationOutputPreviewErrors.clear();
  session.validationOutputPreviewErrorRevision = resource.revision;
}

/** Returns a loaded validation output preview owned by the active page. */
export function loadedValidationOutputPreview(
  targetId: string,
  validationId: string,
  outputPath: string): TransformDashboardValidationOutputPreview | undefined {
  if (!state.activePage) return undefined;
  return state.activePage.details.get(
    validationOutputPreviewKey(targetId, validationId, outputPath)) as
      TransformDashboardValidationOutputPreview | undefined;
}

/** Returns a page-local validation output preview failure. */
export function validationOutputPreviewError(
  targetId: string,
  validationId: string,
  outputPath: string): string | undefined {
  if (!state.activePage) return undefined;
  reconcileValidationOutputPreviewErrors();
  return activePageSession().validationOutputPreviewErrors.get(
    validationOutputPreviewKey(targetId, validationId, outputPath));
}

/** Loads one bounded preview through the active page's abortable detail owner. */
export async function ensureValidationOutputPreview(
  targetId: string,
  validationId: string,
  outputPath: string): Promise<boolean> {
  const resource = state.activePage;
  if (!resource || !targetId || !validationId) return false;
  const session = activePageSession(resource);
  reconcileValidationOutputPreviewErrors();
  const key = validationOutputPreviewKey(targetId, validationId, outputPath);
  if (resource.details.has(key)
    || session.validationOutputPreviewErrors.has(key)
    || session.detailLoadingKeys.has(key)) return false;
  session.detailLoadingKeys.add(key);
  try {
    await resource.loadDetail(
      key,
      signal => getJson<TransformDashboardValidationOutputPreview>(
        `${scopedApiPath(`evidence/validation-output/${encodeURIComponent(targetId)}`)}?key=${encodeURIComponent(validationId)}`,
        signal));
    session.validationOutputPreviewErrors.delete(key);
    return true;
  }
  catch (error) {
    if (PageResource.isCancellation(error)) {
      return state.activePage === resource;
    }
    console.warn("Failed to load validation output preview.", error);
    if (state.activePage !== resource) return false;
    reconcileValidationOutputPreviewErrors();
    session.validationOutputPreviewErrors.set(
      key,
      error instanceof Error && error.message.trim()
        ? error.message
        : "Unable to load output preview.");
    return true;
  }
  finally {
    session.detailLoadingKeys.delete(key);
  }
}
