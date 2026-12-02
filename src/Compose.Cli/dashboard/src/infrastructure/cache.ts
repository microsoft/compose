////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/cache.ts
//
//  Abstract:
//      Bounded dashboard caches and current-transform resource reuse.
//

import { getJson,scopedApiPath } from "./api";
import type {
  TransformContractResponse,
  TransformDashboardEventFacets,
  TransformDashboardEventInsights,
  TransformDashboardResource,
  TransformDashboardTargetPage,
  TransformDashboardTargetProgress
} from "../types";

/** Limits and callbacks for one weighted least-recently-used cache. */
export interface WeightedLruCacheOptions<TKey, TValue> {
  maxEntries: number;
  maxWeight: number;
  weight: (value: TValue, key: TKey) => number;
  evicted?: (key: TKey, value: TValue) => void;
}

/** Current bounded-cache entry, weight, and pinned-entry diagnostics. */
export interface WeightedLruCacheStatistics {
  entryCount: number;
  totalWeight: number;
  pinnedCount: number;
}

/** Bookkeeping wrapper storing a cached value alongside its weight and pin state. */
interface WeightedLruCacheEntry<TValue> {
  value: TValue;
  weight: number;
  pinned: boolean;
  accessed: number;
}

/** Generic weighted LRU with deterministic eviction and optional pinned entries. */
export class WeightedLruCache<TKey, TValue> {
  private readonly entries = new Map<TKey, WeightedLruCacheEntry<TValue>>();
  private accessSequence = 0;
  private totalWeight = 0;

  constructor(private readonly options: WeightedLruCacheOptions<TKey, TValue>) {
    if (!(options.maxEntries > 0) || !(options.maxWeight > 0)) {
      throw new RangeError("Weighted cache limits must be positive.");
    }
  }

  /** Returns and marks one retained value as recently used. */
  get(key: TKey): TValue | undefined {
    const entry = this.entries.get(key);
    if (!entry) return undefined;
    entry.accessed = ++this.accessSequence;
    return entry.value;
  }

  /** Stores one value and evicts the oldest unpinned entries to the configured bounds. */
  set(key: TKey, value: TValue, pinned = false): void {
    this.remove(key, false);
    const weight = Math.max(0, Math.ceil(this.options.weight(value, key)));
    this.entries.set(key, {
      value,
      weight,
      pinned,
      accessed: ++this.accessSequence,
    });
    this.totalWeight += weight;
    this.evictToBounds();
  }

  /** Marks one retained value as recently used. */
  touch(key: TKey): boolean {
    const entry = this.entries.get(key);
    if (!entry) return false;
    entry.accessed = ++this.accessSequence;
    return true;
  }

  /** Updates whether one retained value is protected from automatic eviction. */
  pin(key: TKey, pinned: boolean): boolean {
    const entry = this.entries.get(key);
    if (!entry) return false;
    entry.pinned = pinned;
    entry.accessed = ++this.accessSequence;
    if (!pinned) this.evictToBounds();
    return true;
  }

  /** Removes one retained value and invokes its eviction callback. */
  delete(key: TKey): boolean {
    return this.remove(key, true);
  }

  /** Drops metadata rejected by one authoritative validity predicate without evicting newer values. */
  prune(retain: (value: TValue, key: TKey) => boolean): void {
    for (const [key, entry] of [...this.entries]) {
      if (!retain(entry.value, key)) this.remove(key, false);
    }
  }

  /** Clears every retained value and invokes eviction callbacks. */
  clear(): void {
    for (const key of [...this.entries.keys()]) this.remove(key, true);
  }

  /** Returns current bounded-cache diagnostics. */
  getStatistics(): WeightedLruCacheStatistics {
    let pinnedCount = 0;
    for (const entry of this.entries.values()) {
      if (entry.pinned) pinnedCount++;
    }
    return {
      entryCount: this.entries.size,
      totalWeight: this.totalWeight,
      pinnedCount,
    };
  }

  private evictToBounds(): void {
    while (this.entries.size > this.options.maxEntries
      || this.totalWeight > this.options.maxWeight) {
      let candidate: [TKey, WeightedLruCacheEntry<TValue>] | null = null;
      for (const item of this.entries) {
        if (item[1].pinned) continue;
        if (!candidate || item[1].accessed < candidate[1].accessed) candidate = item;
      }
      if (!candidate) return;
      this.remove(candidate[0], true);
    }
  }

  private remove(key: TKey, notify: boolean): boolean {
    const entry = this.entries.get(key);
    if (!entry) return false;
    this.entries.delete(key);
    this.totalWeight -= entry.weight;
    if (notify) this.options.evicted?.(key, entry.value);
    return true;
  }
}

/** Identifies one whole-resource entry cached per active transform scope. */
type CacheKey = "contract" | "target-progress" | "event-facets" | "event-insights";

/** Latest cached value for each whole-resource cache key. */
const cache = new Map<CacheKey, TransformDashboardResource>();
/** In-flight fetch promise for each whole-resource cache key, used to dedupe concurrent requests. */
const pending = new Map<CacheKey, Promise<TransformDashboardResource>>();
/** Lowest server sequence number accepted for each whole-resource cache key. */
const minimumSequences = new Map<CacheKey, number>();
/** Monotonic revision counter per whole-resource cache key, bumped whenever its value changes. */
const cacheRevisions = new Map<CacheKey, number>();
/** Maximum number of target progress pages retained in the bounded cache. */
const targetPageCacheCapacity = 8;
/** Bounded cache of per-target progress pages, evicted least-recently-used first. */
const targetPages = new WeightedLruCache<string, TransformDashboardTargetPage>({
  maxEntries: targetPageCacheCapacity,
  maxWeight: targetPageCacheCapacity,
  weight: () => 1,
});
/** In-flight fetch promise for each target progress page query, used to dedupe concurrent requests. */
const pendingTargetPages = new Map<string, Promise<TransformDashboardTargetPage>>();
/** Lowest server sequence number accepted for cached target progress pages. */
let minimumTargetPageSequence = 0;
/** Whether the cache currently has an active workspace/transform scope selected. */
let cacheScopeReady = false;
/** Transform identifier the current cache contents are scoped to, if any. */
let cacheTransformId: string | null = null;
/** Monotonic counter bumped whenever the active cache scope is reset. */
let cacheGeneration = 0;

/** Resets cached resources when the current dashboard transform changes. */
export function resetCurrentTransformResourceCache(workspaceId: string | null, transformId: string | null): void {
  cacheGeneration++;
  cacheScopeReady = Boolean(workspaceId);
  cacheTransformId = transformId;
  clearCurrentTransformResourceCache();
  minimumSequences.clear();
  cacheRevisions.clear();
  minimumTargetPageSequence = 0;
}

/** Clears selected cache entries, or all current-transform entries when omitted. */
export function clearCurrentTransformResourceCache(keys?: Iterable<string>): void {
  const rawKeys = keys ? new Set(keys) : null;
  const selected = normalizeCacheKeys(rawKeys);
  for (const key of [...cache.keys()]) {
    if (!selected || selected.has(key)) cache.delete(key);
  }
  for (const key of [...pending.keys()]) {
    if (!selected || selected.has(key)) pending.delete(key);
  }
  for (const key of selected ?? ["contract", "target-progress", "event-facets", "event-insights"] as CacheKey[]) {
    cacheRevisions.set(key, (cacheRevisions.get(key) ?? 0) + 1);
  }
  if (!rawKeys || rawKeys.has("status") || rawKeys.has("targets")) {
    targetPages.clear();
    pendingTargetPages.clear();
  }
}

/** Marks cached resources stale after a durable invalidation sequence. */
export function invalidateCurrentTransformResourceCache(keys: Iterable<string>, minimumSequence: number): void {
  const rawKeys = new Set(keys);
  const selected = normalizeCacheKeys(rawKeys);
  if (!selected) return;
  for (const key of selected) {
    minimumSequences.set(key, Math.max(minimumSequences.get(key) ?? 0, minimumSequence));
    const current = cache.get(key);
    if (current && current.lastEventSequence <= minimumSequence) cache.delete(key);
    pending.delete(key);
    cacheRevisions.set(key, (cacheRevisions.get(key) ?? 0) + 1);
  }
  if (rawKeys.has("status") || rawKeys.has("targets")) {
    minimumTargetPageSequence = Math.max(minimumTargetPageSequence, minimumSequence);
    targetPages.prune(page => page.lastEventSequence >= minimumTargetPageSequence);
    pendingTargetPages.clear();
  }
}

/** Loads the Contract page through the current-transform cache. */
export function loadCachedContract(signal?: AbortSignal): Promise<TransformContractResponse> {
  return loadCachedResource("contract", "contract", signal) as Promise<TransformContractResponse>;
}

/** Loads cumulative target progress through the current-transform cache. */
export function loadCachedTargetProgress(signal?: AbortSignal): Promise<TransformDashboardTargetProgress> {
  return loadCachedResource("target-progress", "target-progress", signal) as Promise<TransformDashboardTargetProgress>;
}

/** Loads one bounded target page through a sequence-aware query cache. */
export function loadCachedTargetPage(query: string, signal?: AbortSignal): Promise<TransformDashboardTargetPage> {
  if (signal?.aborted) return Promise.reject(new DOMException("The dashboard resource request was aborted.", "AbortError"));
  const cached = targetPages.get(query);
  if (cached && cached.lastEventSequence >= minimumTargetPageSequence) {
    return Promise.resolve(cached);
  }
  const activeRequest = pendingTargetPages.get(query);
  if (activeRequest) return abortable(activeRequest, signal);
  const route = query ? `targets?${query}` : "targets";
  const requestGeneration = cacheGeneration;
  const request = getJson<TransformDashboardTargetPage>(scopedApiPath(route))
    .then(page => {
      if (requestGeneration === cacheGeneration
        && isCurrentTransform(page)
        && page.lastEventSequence >= minimumTargetPageSequence) {
        targetPages.set(query, page);
      }
      return page;
    })
    .finally(() => {
      if (pendingTargetPages.get(query) === request) pendingTargetPages.delete(query);
    });
  pendingTargetPages.set(query, request);
  return abortable(request, signal);
}

/** Warms one target page without bypassing cache generation or sequence guards. */
export function warmCachedTargetPage(query: string): void {
  void loadCachedTargetPage(query).catch(ignoreWarmupFailure);
}

/** Loads Events filter facets through the current-transform cache. */
export function loadCachedEventFacets(signal?: AbortSignal): Promise<TransformDashboardEventFacets> {
  return loadCachedResource("event-facets", "event-facets", signal) as Promise<TransformDashboardEventFacets>;
}

/** Loads transform-wide Events insights through the current-transform cache. */
export function loadCachedEventInsights(
  signal?: AbortSignal,
  minimumSequence = 0): Promise<TransformDashboardEventInsights> {
  const cached = cache.get("event-insights") as TransformDashboardEventInsights | undefined;
  const requiredSequence = minimumSequences.get("event-insights") ?? 0;
  if (minimumSequence > requiredSequence) {
    pending.delete("event-insights");
    minimumSequences.set("event-insights", minimumSequence);
    cacheRevisions.set(
      "event-insights",
      (cacheRevisions.get("event-insights") ?? 0) + 1);
  }
  if (cached && cached.lastEventSequence < minimumSequence) {
    cache.delete("event-insights");
  }
  return loadCachedResource("event-insights", "event-insights", signal) as Promise<TransformDashboardEventInsights>;
}

/** Returns cached transform-wide Events insights, when available. */
export function cachedEventInsights(): TransformDashboardEventInsights | null {
  return cache.get("event-insights") as TransformDashboardEventInsights | undefined ?? null;
}

/** Returns cached Events filter facets, when available. */
export function cachedEventFacets(): TransformDashboardEventFacets | null {
  return cache.get("event-facets") as TransformDashboardEventFacets | undefined ?? null;
}

/** Returns cached cumulative target progress, when available. */
export function cachedTargetProgress(): TransformDashboardTargetProgress | null {
  return cache.get("target-progress") as TransformDashboardTargetProgress | undefined ?? null;
}

/** Saves a resource already returned by a page read into the current-transform cache. */
export function rememberCurrentTransformResource<T extends TransformDashboardResource>(key: CacheKey, value: T | null | undefined): void {
  if (!value || !isCurrentTransform(value)) return;
  const minimumSequence = minimumSequences.get(key) ?? 0;
  if (value.lastEventSequence < minimumSequence) return;
  const current = cache.get(key);
  if (!current || value.lastEventSequence >= current.lastEventSequence) {
    cache.set(key, value);
  }
}

/** Warms always-cached resources without blocking the active page. */
export function warmCurrentTransformResourceCache(): void {
  void loadCachedContract().catch(ignoreWarmupFailure);
  void loadCachedTargetProgress().catch(ignoreWarmupFailure);
}

/** Loads a cached resource, sharing in-flight reads by resource key. */
async function loadCachedResource(key: CacheKey, route: string, signal?: AbortSignal): Promise<TransformDashboardResource> {
  if (signal?.aborted) throw new DOMException("The dashboard resource request was aborted.", "AbortError");
  const cached = cache.get(key);
  const minimumSequence = minimumSequences.get(key) ?? 0;
  if (cached && cached.lastEventSequence >= minimumSequence) return cached;
  const activeRequest = pending.get(key);
  if (activeRequest) return abortable(activeRequest, signal);
  const requestGeneration = cacheGeneration;
  const requestRevision = cacheRevisions.get(key) ?? 0;
  const request = getJson<TransformDashboardResource>(scopedApiPath(route))
    .then(value => {
      if (requestGeneration !== cacheGeneration
        || requestRevision !== (cacheRevisions.get(key) ?? 0)) {
        throw new DOMException("The dashboard cache request became stale.", "AbortError");
      }
      rememberCurrentTransformResource(key, value);
      return value;
    })
    .finally(() => {
      if (pending.get(key) === request) pending.delete(key);
    });
  pending.set(key, request);
  return abortable(request, signal);
}

/** Returns whether a resource belongs to the current dashboard transform. */
function isCurrentTransform(value: TransformDashboardResource): boolean {
  return Boolean(cacheScopeReady
    && cacheTransformId
    && value.transformId === cacheTransformId);
}

/** Maps invalidated dashboard resources onto cache keys. */
function normalizeCacheKeys(keys?: Iterable<string>): Set<CacheKey> | null {
  if (!keys) return null;
  const selected = new Set<CacheKey>();
  for (const key of keys) {
    if (key === "contract" || key === "target-progress" || key === "event-facets" || key === "event-insights") {
      selected.add(key);
    }
    else if (key === "status") selected.add("target-progress");
  }
  return selected;
}

/** Lets page-owned callers stop waiting without canceling the shared cache fill. */
function abortable<T>(request: Promise<T>, signal?: AbortSignal): Promise<T> {
  if (!signal) return request;
  if (signal.aborted) return Promise.reject(new DOMException("The dashboard resource request was aborted.", "AbortError"));
  return new Promise<T>((resolve, reject) => {
    const abort = () => reject(new DOMException("The dashboard resource request was aborted.", "AbortError"));
    signal.addEventListener("abort", abort, { once: true });
    request.then(
      value => {
        signal.removeEventListener("abort", abort);
        if (signal.aborted) abort();
        else resolve(value);
      },
      error => {
        signal.removeEventListener("abort", abort);
        reject(error);
      });
  });
}

/** Swallows speculative cache warm-up failures; active page loads still surface errors. */
function ignoreWarmupFailure(error: unknown): void {
  if (error instanceof DOMException && error.name === "AbortError") return;
  console.debug("Dashboard cache warm-up skipped.", error);
}
