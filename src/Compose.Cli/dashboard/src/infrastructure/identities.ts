////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/identities.ts
//
//  Abstract:
//      Shared compound identities used across dashboard state and views.
//

/** Builds the canonical client identity for one target/path pair. */
export function targetPathKey(targetId: string, path: string): string {
  return `${targetId}\u001f${path}`;
}
