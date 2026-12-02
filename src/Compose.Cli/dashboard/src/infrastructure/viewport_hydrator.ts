////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/viewport_hydrator.ts
//
//  Abstract:
//      Directional viewport prefetch, materialization, and bounded retention.
//

/** Domain callbacks and limits for one directional viewport hydration lifecycle. */
export interface BoundedViewportHydratorOptions<TKey, TContext> {
  marginPixels: number;
  prefetchAheadViewports: number;
  maxPrefetchAheadViewports: number;
  prefetchBehindViewports: number;
  lookaheadMilliseconds: number;
  retentionViewports: number;
  maxMaterialized: number;
  concurrency: number;
  root: () => HTMLElement | null;
  enabled: () => boolean;
  lists: () => Iterable<HTMLElement>;
  includeList: (list: HTMLElement) => boolean;
  key: (item: HTMLElement) => TKey | null;
  focusedKey?: () => TKey | null;
  context: (key: TKey) => TContext;
  canPrefetch: (key: TKey) => boolean;
  prefetch: (key: TKey, context: TContext) => Promise<boolean>;
  canMaterialize: (key: TKey) => boolean;
  materialize: (key: TKey, context: TContext) => void;
  canRetain: (key: TKey, context: TContext) => boolean;
  hydrated: (key: TKey, context: TContext) => void;
  evict: (key: TKey, context?: TContext) => void;
  failed?: (key: TKey, error: unknown, context: TContext) => void;
}

/** Vertical bounds of one row measured relative to its viewport. */
interface ViewportRowPosition {
  top: number;
  bottom: number;
}

/** Coordinates directional prefetch and bounded DOM materialization for stable ordered rows. */
export class BoundedViewportHydrator<TKey, TContext> {
  readonly options: BoundedViewportHydratorOptions<TKey, TContext>;
  readonly prefetchKeys = new Set<TKey>();
  readonly materializeKeys = new Set<TKey>();
  readonly retentionKeys = new Set<TKey>();
  readonly retainedKeys = new Set<TKey>();
  readonly queuedKeys = new Set<TKey>();
  readonly contexts = new Map<TKey, TContext>();
  readonly materializedAccess = new Map<TKey, number>();
  queue: TKey[] = [];
  root: HTMLElement | null = null;
  frame = 0;
  generation = 0;
  activeCount = 0;
  accessSequence = 0;
  lastScrollTop = 0;
  lastScrollTimestamp = 0;
  direction: -1 | 0 | 1 = 0;
  aheadViewports: number;

  constructor(options: BoundedViewportHydratorOptions<TKey, TContext>) {
    if (!(options.concurrency > 0)
      || !(options.maxMaterialized > 0)
      || options.prefetchAheadViewports < 0
      || options.maxPrefetchAheadViewports < options.prefetchAheadViewports
      || options.prefetchBehindViewports < 0
      || options.lookaheadMilliseconds < 0
      || options.retentionViewports < 0) {
      throw new RangeError("Viewport hydration limits must be positive and non-negative.");
    }
    this.options = options;
    this.aheadViewports = options.prefetchAheadViewports;
  }

  /** Rebinds the current scroll root after a complete owning-page render. */
  refresh(): void {
    this.detach();
    if (!this.options.enabled()) {
      for (const key of [...this.retainedKeys]) this.evictKey(key);
      this.prefetchKeys.clear();
      this.materializeKeys.clear();
      this.retentionKeys.clear();
      this.contexts.clear();
      this.direction = 0;
      this.aheadViewports = this.options.prefetchAheadViewports;
      return;
    }
    const root = this.options.root();
    if (!root) return;
    this.root = root;
    this.lastScrollTop = root.scrollTop;
    this.lastScrollTimestamp = performance.now();
    root.addEventListener("scroll", this.schedule, { passive: true });
    window.addEventListener("resize", this.schedule, { passive: true });
    this.schedule();
  }

  /** Suspends viewport work while retaining caller-owned materialization and data. */
  pause(): void {
    this.detach();
    this.prefetchKeys.clear();
    this.materializeKeys.clear();
    this.retentionKeys.clear();
    this.direction = 0;
    this.aheadViewports = this.options.prefetchAheadViewports;
    this.generation++;
  }

  /** Permanently releases materialized rows and all viewport-owned work. */
  reset(): void {
    this.pause();
    for (const key of [...this.retainedKeys]) this.evictKey(key);
    this.contexts.clear();
    this.materializedAccess.clear();
    this.direction = 0;
    this.aheadViewports = this.options.prefetchAheadViewports;
  }

  /** Prioritizes one row reached through focus or assistive navigation. */
  focus(key: TKey): void {
    this.prefetchKeys.add(key);
    this.materializeKeys.add(key);
    this.retentionKeys.add(key);
    this.materializeKey(key);
    this.enforceMaterializedLimit(key);
    this.enqueueMany([key], true);
  }

  /** Coalesces scroll and resize activity to one reconciliation per frame. */
  readonly schedule = (): void => {
    if (this.frame) return;
    this.frame = requestAnimationFrame(() => {
      this.frame = 0;
      this.reconcile();
    });
  };

  private detach(): void {
    if (this.root) {
      this.root.removeEventListener("scroll", this.schedule);
      window.removeEventListener("resize", this.schedule);
    }
    this.root = null;
    if (this.frame) cancelAnimationFrame(this.frame);
    this.frame = 0;
    this.queue = [];
    this.queuedKeys.clear();
  }

  /** Reconciles directional prefetch, materialization, and retention windows. */
  private reconcile(): void {
    const root = this.root;
    if (!root || !this.options.enabled()) return;
    const rootBounds = root.getBoundingClientRect();
    const viewportHeight = Math.max(1, rootBounds.height);
    this.updateDirection(root.scrollTop, viewportHeight);
    const ahead = this.aheadViewports * viewportHeight;
    const behind = this.options.prefetchBehindViewports * viewportHeight;
    const prefetchBefore = Math.max(
      this.options.marginPixels,
      this.direction < 0 ? ahead : behind);
    const prefetchAfter = Math.max(
      this.options.marginPixels,
      this.direction > 0 ? ahead : behind);
    const materializeMinimum = rootBounds.top - this.options.marginPixels;
    const materializeMaximum = rootBounds.bottom + this.options.marginPixels;
    const prefetchMinimum = rootBounds.top - prefetchBefore;
    const prefetchMaximum = rootBounds.bottom + prefetchAfter;
    const retentionMargin = Math.max(
      this.options.marginPixels,
      this.options.retentionViewports * viewportHeight);
    const retentionMinimum = rootBounds.top - retentionMargin;
    const retentionMaximum = rootBounds.bottom + retentionMargin;
    const outerMinimum = Math.min(prefetchMinimum, retentionMinimum, materializeMinimum);
    const outerMaximum = Math.max(prefetchMaximum, retentionMaximum, materializeMaximum);
    const nextPrefetch = new Set<TKey>();
    const nextMaterialize = new Set<TKey>();
    const nextRetention = new Set<TKey>();
    const rowPositions = new Map<TKey, ViewportRowPosition>();
    for (const list of this.options.lists()) {
      if (!this.options.includeList(list)
        || !list.checkVisibility({ checkVisibilityCSS: true, checkOpacity: false })) continue;
      const listBounds = list.getBoundingClientRect();
      if (listBounds.bottom < outerMinimum || listBounds.top > outerMaximum) continue;
      const children = list.children;
      const first = this.firstItemIndex(children, outerMinimum);
      const last = this.lastItemIndex(children, outerMaximum);
      for (let index = first; index <= last; index++) {
        const item = children.item(index) as HTMLElement | null;
        if (!item) continue;
        const bounds = item.getBoundingClientRect();
        const key = this.options.key(item);
        if (key === null) continue;
        rowPositions.set(key, { top: bounds.top, bottom: bounds.bottom });
        if (this.intersects(bounds, prefetchMinimum, prefetchMaximum)) nextPrefetch.add(key);
        if (this.intersects(bounds, materializeMinimum, materializeMaximum)) {
          nextMaterialize.add(key);
        }
        if (this.intersects(bounds, retentionMinimum, retentionMaximum)) nextRetention.add(key);
      }
    }
    const focusedKey = this.options.focusedKey?.();
    if (focusedKey !== undefined && focusedKey !== null) {
      nextPrefetch.delete(focusedKey);
      nextMaterialize.add(focusedKey);
      nextRetention.add(focusedKey);
    }
    const materializeOrder = this.orderKeys(
      nextMaterialize,
      rowPositions,
      rootBounds,
      focusedKey);
    if (nextMaterialize.size > this.options.maxMaterialized) {
      const nearest = materializeOrder.slice(0, this.options.maxMaterialized);
      this.replaceKeys(nextMaterialize, new Set(nearest));
    }
    for (const key of [...this.retainedKeys]) {
      const context = this.contexts.get(key);
      if (!nextRetention.has(key)
        || context !== undefined && !this.options.canRetain(key, context)) {
        this.evictKey(key, context);
      }
    }
    this.replaceKeys(this.prefetchKeys, nextPrefetch);
    this.replaceKeys(this.materializeKeys, nextMaterialize);
    this.replaceKeys(this.retentionKeys, nextRetention);
    const boundedMaterializeOrder = materializeOrder.filter(key =>
      nextMaterialize.has(key));
    for (const key of boundedMaterializeOrder) {
      this.materializeKey(key);
    }
    this.enqueueMany(boundedMaterializeOrder, true);
    this.enforceMaterializedLimit();
    const prefetchOrder = this.orderKeys(
      nextPrefetch,
      rowPositions,
      rootBounds,
      focusedKey);
    this.enqueueMany(prefetchOrder);
    if (focusedKey !== undefined && focusedKey !== null) {
      this.materializeKeys.add(focusedKey);
      this.prefetchKeys.add(focusedKey);
      this.materializeKey(focusedKey);
      this.enqueueMany([focusedKey], true);
      this.enforceMaterializedLimit();
    }
    for (const key of [...this.contexts.keys()]) {
      if (!this.prefetchKeys.has(key)
        && !this.retentionKeys.has(key)
        && !this.retainedKeys.has(key)) {
        this.contexts.delete(key);
      }
    }
  }

  private updateDirection(scrollTop: number, viewportHeight: number): void {
    const now = performance.now();
    const delta = scrollTop - this.lastScrollTop;
    if (Math.abs(delta) > 1) {
      this.direction = delta > 0 ? 1 : -1;
      const elapsedMilliseconds = Math.max(16, now - this.lastScrollTimestamp);
      const jumpViewports = Math.abs(delta) / viewportHeight;
      const velocityViewportsPerSecond = jumpViewports * 1000 / elapsedMilliseconds;
      const anticipatedViewports = velocityViewportsPerSecond
        * this.options.lookaheadMilliseconds / 1000;
      const target = Math.ceil(Math.max(
        this.options.prefetchAheadViewports + jumpViewports,
        anticipatedViewports));
      this.aheadViewports = Math.min(
        this.options.maxPrefetchAheadViewports,
        Math.max(
          this.options.prefetchAheadViewports,
          this.aheadViewports - 1,
          target));
    }
    else {
      this.aheadViewports = Math.max(
        this.options.prefetchAheadViewports,
        this.aheadViewports - 1);
    }
    this.lastScrollTop = scrollTop;
    this.lastScrollTimestamp = now;
  }

  private intersects(bounds: DOMRect, minimum: number, maximum: number): boolean {
    return bounds.bottom >= minimum && bounds.top <= maximum;
  }

  /** Orders visible rows for reading, then directional lookahead, then trailing rows. */
  private orderKeys(
    keys: Iterable<TKey>,
    positions: Map<TKey, ViewportRowPosition>,
    viewport: DOMRect,
    focusedKey?: TKey | null): TKey[] {
    return [...keys].sort((left, right) => {
      if (focusedKey !== undefined && focusedKey !== null) {
        if (left === focusedKey) return -1;
        if (right === focusedKey) return 1;
      }
      const leftPriority = this.rowPriority(positions.get(left), viewport);
      const rightPriority = this.rowPriority(positions.get(right), viewport);
      return leftPriority[0] - rightPriority[0]
        || leftPriority[1] - rightPriority[1];
    });
  }

  private rowPriority(
    position: ViewportRowPosition | undefined,
    viewport: DOMRect): [number, number] {
    if (!position) return [3, Number.POSITIVE_INFINITY];
    if (position.bottom >= viewport.top && position.top <= viewport.bottom) {
      return [0, position.top];
    }
    const above = position.bottom < viewport.top;
    if (this.direction < 0) {
      return above ? [1, -position.bottom] : [2, position.top];
    }
    return above ? [2, -position.bottom] : [1, position.top];
  }

  private replaceKeys(target: Set<TKey>, source: Set<TKey>): void {
    target.clear();
    for (const key of source) target.add(key);
  }

  private materializeKey(key: TKey): void {
    if (!this.options.canMaterialize(key)) return;
    const context = this.contextFor(key);
    this.options.materialize(key, context);
    this.retainedKeys.add(key);
    this.materializedAccess.set(key, ++this.accessSequence);
  }

  private enforceMaterializedLimit(protectedKey?: TKey): void {
    while (this.retainedKeys.size > this.options.maxMaterialized) {
      let candidate: TKey | null = null;
      let candidateAccess = Number.POSITIVE_INFINITY;
      for (const key of this.retainedKeys) {
        if (key === protectedKey || this.materializeKeys.has(key)) continue;
        const accessed = this.materializedAccess.get(key) ?? 0;
        if (accessed < candidateAccess) {
          candidate = key;
          candidateAccess = accessed;
        }
      }
      if (candidate === null) {
        for (const key of this.retainedKeys) {
          if (key === protectedKey) continue;
          const accessed = this.materializedAccess.get(key) ?? 0;
          if (accessed < candidateAccess) {
            candidate = key;
            candidateAccess = accessed;
          }
        }
      }
      if (candidate === null) return;
      this.evictKey(candidate);
    }
  }

  private evictKey(key: TKey, context = this.contexts.get(key)): void {
    if (!this.retainedKeys.delete(key)) return;
    this.materializedAccess.delete(key);
    this.options.evict(key, context);
  }

  /** Finds the first ordered row whose lower edge reaches the outer window. */
  private firstItemIndex(children: HTMLCollection, minimum: number): number {
    let low = 0;
    let high = children.length;
    while (low < high) {
      const middle = (low + high) >>> 1;
      const item = children.item(middle) as HTMLElement;
      if (item.getBoundingClientRect().bottom < minimum) low = middle + 1;
      else high = middle;
    }
    return Math.min(low, Math.max(0, children.length - 1));
  }

  /** Finds the last ordered row whose upper edge remains inside the outer window. */
  private lastItemIndex(children: HTMLCollection, maximum: number): number {
    let low = 0;
    let high = children.length;
    while (low < high) {
      const middle = (low + high) >>> 1;
      const item = children.item(middle) as HTMLElement;
      if (item.getBoundingClientRect().top <= maximum) low = middle + 1;
      else high = middle;
    }
    return Math.max(0, low - 1);
  }

  private enqueueMany(keys: Iterable<TKey>, priority = false): void {
    const accepted: TKey[] = [];
    for (const key of keys) {
      if (!this.prefetchKeys.has(key)
        || !this.options.canPrefetch(key)) continue;
      if (this.queuedKeys.has(key)) {
        if (!priority) continue;
        this.queue = this.queue.filter(candidate => candidate !== key);
      }
      else {
        this.queuedKeys.add(key);
      }
      accepted.push(key);
    }
    if (priority) this.queue = [...accepted, ...this.queue];
    else this.queue.push(...accepted);
    this.pump();
  }

  private pump(): void {
    while (this.activeCount < this.options.concurrency && this.queue.length > 0) {
      const key = this.queue.shift()!;
      this.queuedKeys.delete(key);
      if (!this.prefetchKeys.has(key) || !this.options.canPrefetch(key)) continue;
      const generation = this.generation;
      const context = this.contextFor(key);
      this.activeCount++;
      let hydration: Promise<boolean>;
      try {
        hydration = this.options.prefetch(key, context);
      }
      catch (error) {
        this.fail(key, error, context);
        this.activeCount--;
        continue;
      }
      void hydration
        .then(loaded => {
          if (generation !== this.generation) {
            this.evictKey(key, context);
            return;
          }
          if (!loaded) {
            this.evictKey(key, context);
            return;
          }
          if (this.retainedKeys.has(key) && this.options.canRetain(key, context)) {
            this.options.hydrated(key, context);
          }
        })
        .catch(error => this.fail(key, error, context))
        .finally(() => {
          this.activeCount--;
          this.pump();
        });
    }
  }

  private contextFor(key: TKey): TContext {
    let context = this.contexts.get(key);
    if (context !== undefined) return context;
    context = this.options.context(key);
    this.contexts.set(key, context);
    return context;
  }

  private fail(key: TKey, error: unknown, context: TContext): void {
    if (this.options.failed) this.options.failed(key, error, context);
    else console.warn("Viewport hydration failed.", error);
    this.evictKey(key, context);
  }
}
