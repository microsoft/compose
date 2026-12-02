////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      state/review_expansion.ts
//
//  Abstract:
//      Change and location expansion invariants for review.
//

/** Persisted review expansion intent that excludes viewport-only materialization. */
export interface ReviewExpansionSnapshot {
  expandedChangeKeys: string[];
  explicitLocationKeys: string[];
  bulkChangeKeys: string[];
  suppressedLocationKeys: string[];
}

/** Owns explicit and viewport-driven review expansion as one coherent state machine. */
export class ReviewExpansionState {
  private readonly changes = new Set<string>();
  private readonly explicitLocations = new Set<string>();
  private readonly bulkChanges = new Set<string>();
  private readonly materializedLocations = new Set<string>();
  private readonly suppressedLocations = new Set<string>();

  /** Number of expanded change disclosures. */
  get changeCount(): number {
    return this.changes.size;
  }

  /** Number of change groups carrying logical bulk intent. */
  get bulkChangeCount(): number {
    return this.bulkChanges.size;
  }

  /** Explicit location keys retained independent of viewport position. */
  get explicitLocationKeys(): ReadonlySet<string> {
    return this.explicitLocations;
  }

  /** Viewport-owned location keys eligible for offscreen eviction. */
  get materializedLocationKeys(): ReadonlySet<string> {
    return this.materializedLocations;
  }

  /** Logical bulk-expanded change keys. */
  get bulkChangeKeys(): ReadonlySet<string> {
    return this.bulkChanges;
  }

  /** Reports whether one change disclosure is expanded. */
  isChangeExpanded(key: string): boolean {
    return this.changes.has(key);
  }

  /** Expands one change disclosure. */
  expandChange(key: string): void {
    this.changes.add(key);
  }

  /** Collapses one change disclosure without changing its child state. */
  collapseChange(key: string): boolean {
    return this.changes.delete(key);
  }

  /** Reports whether one location is explicitly or viewport expanded. */
  isLocationExpanded(key: string): boolean {
    return this.explicitLocations.has(key) || this.materializedLocations.has(key);
  }

  /** Reports whether one change carries logical bulk expansion intent. */
  isBulkChangeExpanded(key: string): boolean {
    return this.bulkChanges.has(key);
  }

  /** Reports whether one location was explicitly suppressed inside bulk intent. */
  isLocationSuppressed(key: string): boolean {
    return this.suppressedLocations.has(key);
  }

  /** Opens one location explicitly and removes conflicting viewport state. */
  openLocation(changeKey: string, key: string): void {
    this.changes.add(changeKey);
    this.materializedLocations.delete(key);
    this.suppressedLocations.delete(key);
    this.explicitLocations.add(key);
  }

  /** Collapses one location and suppresses automatic reopening while bulk intent remains. */
  collapseLocation(changeKey: string, key: string): void {
    this.explicitLocations.delete(key);
    this.materializedLocations.delete(key);
    if (this.bulkChanges.has(changeKey)) this.suppressedLocations.add(key);
    else this.suppressedLocations.delete(key);
  }

  /** Removes one failed or stale location without creating suppression intent. */
  discardLocation(key: string): void {
    this.explicitLocations.delete(key);
    this.materializedLocations.delete(key);
  }

  /** Starts logical bulk expansion for one change disclosure. */
  expandBulkChange(key: string): void {
    this.changes.add(key);
    this.bulkChanges.add(key);
  }

  /** Reports whether one location can be materialized for active bulk intent. */
  canMaterialize(changeKey: string, key: string): boolean {
    return this.bulkChanges.has(changeKey)
      && !this.suppressedLocations.has(key)
      && !this.isLocationExpanded(key);
  }

  /** Materializes one eligible bulk location near the viewport. */
  materialize(changeKey: string, key: string): boolean {
    if (!this.canMaterialize(changeKey, key)) return false;
    this.materializedLocations.add(key);
    return true;
  }

  /** Reports whether a loaded bulk location remains logically retained. */
  canRetainMaterialized(changeKey: string, key: string): boolean {
    return this.bulkChanges.has(changeKey)
      && this.materializedLocations.has(key)
      && !this.suppressedLocations.has(key);
  }

  /** Evicts one viewport-owned location while retaining explicit expansions. */
  evictMaterialized(changeKey: string, key: string): boolean {
    if (!this.bulkChanges.has(changeKey) || this.explicitLocations.has(key)) return false;
    return this.materializedLocations.delete(key);
  }

  /** Discards stale viewport materialization regardless of current bulk intent. */
  discardMaterialized(key: string): boolean {
    return this.materializedLocations.delete(key);
  }

  /** Releases materialized locations while retaining explicit user intent. */
  takeMaterializedLocations(): string[] {
    const keys = [...this.materializedLocations];
    this.materializedLocations.clear();
    return keys;
  }

  /** Returns every retained location-state key owned by one change. */
  locationKeysForChange(changeKey: string): string[] {
    const prefix = `${changeKey}\u001f`;
    return [...new Set([
      ...this.explicitLocations,
      ...this.materializedLocations,
      ...this.suppressedLocations,
    ])].filter(key => key.startsWith(prefix));
  }

  /** Collapses every location owned by one change and returns keys requiring detail disposal. */
  collapseChangeLocations(
    changeKey: string,
    locationKeys: Iterable<string>,
    keepChangeExpanded: boolean): string[] {
    if (keepChangeExpanded) this.changes.add(changeKey);
    else this.changes.delete(changeKey);
    this.bulkChanges.delete(changeKey);
    const disposed: string[] = [];
    for (const key of locationKeys) {
      if (this.isLocationExpanded(key)) disposed.push(key);
      this.explicitLocations.delete(key);
      this.materializedLocations.delete(key);
      this.suppressedLocations.delete(key);
    }
    return disposed;
  }

  /** Clears every location and bulk state while retaining expanded change disclosures. */
  clearLocations(): string[] {
    const disposed = new Set([...this.explicitLocations, ...this.materializedLocations]);
    this.explicitLocations.clear();
    this.materializedLocations.clear();
    this.suppressedLocations.clear();
    this.bulkChanges.clear();
    return [...disposed];
  }

  /** Clears every change and location expansion. */
  clear(): string[] {
    this.changes.clear();
    return this.clearLocations();
  }

  /** Captures only reconstructable user intent for contextual navigation. */
  capture(): ReviewExpansionSnapshot {
    return {
      expandedChangeKeys: [...this.changes],
      explicitLocationKeys: [...this.explicitLocations],
      bulkChangeKeys: [...this.bulkChanges],
      suppressedLocationKeys: [...this.suppressedLocations],
    };
  }

  /** Restores user intent without reviving viewport-only materialization. */
  restore(snapshot: ReviewExpansionSnapshot): void {
    this.clear();
    for (const key of snapshot.expandedChangeKeys) this.changes.add(key);
    for (const key of snapshot.explicitLocationKeys) this.explicitLocations.add(key);
    for (const key of snapshot.bulkChangeKeys) this.bulkChanges.add(key);
    for (const key of snapshot.suppressedLocationKeys) this.suppressedLocations.add(key);
  }
}
