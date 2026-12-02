////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/continuation_chain.ts
//
//  Abstract:
//      Shared sequential loading for bounded dashboard continuation pages.
//

/** Minimal shape shared by index-based continuation pages. */
export interface IndexedContinuationPage {
  pageIndex: number;
  pageCount: number;
}

/** Loads one complete continuation chain while its owning resource remains active. */
export async function loadContinuationChain<TPage, TCursor>(
  initialCursor: TCursor,
  load: (cursor: TCursor) => Promise<TPage | null>,
  next: (page: TPage) => TCursor | null,
  cursorKey: (cursor: TCursor) => string,
  valid: () => boolean): Promise<TPage[]> {
  const pages: TPage[] = [];
  const seen = new Set<string>();
  let cursor: TCursor | null = initialCursor;
  while (cursor !== null && valid()) {
    const key = cursorKey(cursor);
    if (!seen.add(key)) throw new Error(`Continuation cursor repeated: ${key}`);
    const page = await load(cursor);
    if (!page) break;
    pages.push(page);
    cursor = next(page);
  }
  return pages;
}

/** Returns the accepted contiguous prefix of one index-based page collection. */
export function contiguousIndexedPages<TPage extends IndexedContinuationPage>(
  pages: Iterable<TPage>): TPage[] {
  const ordered = [...pages].sort((left, right) => left.pageIndex - right.pageIndex);
  const contiguous: TPage[] = [];
  for (const page of ordered) {
    if (page.pageIndex !== contiguous.length + 1) break;
    contiguous.push(page);
  }
  return contiguous;
}

/** Reports whether one index-based continuation chain is complete. */
export function indexedPageChainComplete<TPage extends IndexedContinuationPage>(
  pages: readonly TPage[]): boolean {
  const lastPage = pages.at(-1);
  return Boolean(lastPage && lastPage.pageIndex >= Math.max(1, lastPage.pageCount));
}
