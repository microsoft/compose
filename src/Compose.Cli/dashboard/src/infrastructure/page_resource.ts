////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/page_resource.ts
//
//  Abstract:
//      Active-page ownership layered on sequenced dashboard resources.
//

import {
  SequencedResource,
  StaleResourceResponseError,
  type SequencedResourceValue,
} from "./sequenced_resource";

/**
 * Owns the index and focused details for exactly one active page.
 * Disposing it aborts every request and drops all retained page data.
 */
export class PageResource<
  TPage extends SequencedResourceValue,
  TDetail extends SequencedResourceValue = SequencedResourceValue> extends SequencedResource<TPage> {
  /** Stable dashboard view key owning this page. */
  readonly key: string;

  /** Transform resource route loaded by this page. */
  private currentRoute: string;

  /** Focused detail payloads keyed by page-owned slots. */
  readonly details = new Map<string, TDetail>();

  /** Active focused-detail requests keyed by their owning slots. */
  private readonly detailRequests = new Map<string, AbortController>();

  /** Decides whether a detail remains addressable after a page refresh. */
  private readonly retainDetail: (detail: TDetail, page: TPage) => boolean;

  /** Creates an independently abortable owner for one page route. */
  constructor(
    key: string,
    route: string,
    loader: (signal: AbortSignal) => Promise<TPage>,
    retainDetail: (detail: TDetail, page: TPage) => boolean = () => false)
  {
    super(loader);
    this.key = key;
    this.currentRoute = route;
    this.retainDetail = retainDetail;
  }

  /** Returns the route used by the current page request and subsequent refreshes. */
  get route(): string {
    return this.currentRoute;
  }

  /** Changes the page query without disposing unrelated details or page-local UI state. */
  loadRoute(
    route: string,
    loader: (signal: AbortSignal) => Promise<TPage>,
    minimumSequence = 0): Promise<TPage>
  {
    this.replaceLoader(loader);
    this.currentRoute = route;
    return this.load(minimumSequence);
  }

  /** Loads the page index and reconciles details after accepting its replacement. */
  override async load(minimumSequence = 0): Promise<TPage>
  {
    const value = await super.load(minimumSequence);
    this.reconcileDetails(value);
    return value;
  }

  /** Loads one focused detail, replacing any request and value for the same slot. */
  async loadDetail<TValue extends TDetail>(
    slot: string,
    loader: (signal: AbortSignal) => Promise<TValue>,
    minimumSequence = this.lastEventSequence): Promise<TValue>
  {
    return this.replaceDetail(slot, loader, minimumSequence, false);
  }

  /** Refreshes one focused detail while retaining its accepted value until replacement. */
  async refreshDetail<TValue extends TDetail>(
    slot: string,
    loader: (signal: AbortSignal) => Promise<TValue>,
    minimumSequence = this.lastEventSequence): Promise<TValue>
  {
    return this.replaceDetail(slot, loader, minimumSequence, true);
  }

  /** Loads one focused detail with explicit retained-value behavior. */
  private async replaceDetail<TValue extends TDetail>(
    slot: string,
    loader: (signal: AbortSignal) => Promise<TValue>,
    minimumSequence: number,
    retainValue: boolean): Promise<TValue>
  {
    this.throwIfDisposed();
    this.detailRequests.get(slot)?.abort();
    this.detailRequests.delete(slot);
    if (!retainValue) this.details.delete(slot);
    const controller = new AbortController();
    const requestRevision = this.revision;
    this.detailRequests.set(slot, controller);
    try {
      const value = await loader(controller.signal);
      if (this.detailRequests.get(slot) !== controller) {
        throw new StaleResourceResponseError(
          requestRevision,
          this.revision,
          value.lastEventSequence,
          Math.max(minimumSequence, this.lastEventSequence));
      }
      this.accept(value, requestRevision, minimumSequence);
      this.details.set(slot, value);
      return value;
    }
    finally {
      if (this.detailRequests.get(slot) === controller) this.detailRequests.delete(slot);
    }
  }

  /** Stores an already accepted derived detail under this page's ownership. */
  cacheDetail<TValue extends TDetail>(
    slot: string,
    value: TValue,
    minimumSequence = this.lastEventSequence): TValue
  {
    this.throwIfDisposed();
    this.accept(value, this.revision, minimumSequence);
    this.disposeDetail(slot);
    this.details.set(slot, value);
    return value;
  }

  /** Aborts and forgets one focused detail. */
  disposeDetail(slot: string): void
  {
    this.detailRequests.get(slot)?.abort();
    this.detailRequests.delete(slot);
    this.details.delete(slot);
  }

  /** Aborts and forgets all focused details while retaining the page index. */
  clearDetails(): void
  {
    this.cancelDetailRequests();
    this.details.clear();
  }

  /** Aborts obsolete detail loads without discarding accepted revision-bound values. */
  cancelDetailRequests(): void
  {
    for (const controller of this.detailRequests.values()) controller.abort();
    this.detailRequests.clear();
  }

  /** Retains still-addressable details while replacing the page index. */
  private reconcileDetails(page: TPage): void
  {
    this.cancelDetailRequests();
    for (const [slot, detail] of this.details) {
      if (!this.retainDetail(detail, page)) this.details.delete(slot);
    }
  }

  /** Aborts all work and immediately releases every page-owned value. */
  override dispose(): void
  {
    super.dispose();
    this.clearDetails();
  }

  /** Aborts active requests while retaining accepted page and detail values. */
  override pause(): void
  {
    super.pause();
    this.cancelDetailRequests();
  }
}
