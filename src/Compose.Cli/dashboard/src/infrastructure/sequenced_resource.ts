////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/sequenced_resource.ts
//
//  Abstract:
//      Sequenced dashboard resource ownership and invalidation.
//

/** Sequence metadata required on every transform-scoped resource response. */
export interface SequencedResourceValue {
  /** Highest event sequence included in the resource value. */
  lastEventSequence: number;
}

/** Validates and returns a dashboard resource event sequence. */
export function validateResourceSequence(sequence: unknown): number {
  if (typeof sequence !== "number" || !Number.isSafeInteger(sequence) || sequence < 0) {
    throw new RangeError("Dashboard resource sequences must be non-negative safe integers.");
  }
  return sequence;
}

/** Error raised when a response belongs to an obsolete request or sequence. */
export class StaleResourceResponseError extends Error {
  /** Revision assigned to the rejected request. */
  readonly requestRevision: number;

  /** Current resource revision when the response was rejected. */
  readonly currentRevision: number;

  /** Event sequence included in the rejected response. */
  readonly responseSequence: number;

  /** Minimum event sequence required from the response. */
  readonly minimumSequence: number;

  /** Captures the request and sequence bounds that rejected a response. */
  constructor(
    requestRevision: number,
    currentRevision: number,
    responseSequence: number,
    minimumSequence: number)
  {
    super("Discarded a stale dashboard resource response.");
    this.name = "StaleResourceResponseError";
    this.requestRevision = requestRevision;
    this.currentRevision = currentRevision;
    this.responseSequence = responseSequence;
    this.minimumSequence = minimumSequence;
  }
}

/** Owns one abortable, sequence-aware dashboard resource. */
export class SequencedResource<TValue extends SequencedResourceValue> {
  /** Latest accepted resource value. */
  private value: TValue | null = null;

  /** Generation used to reject superseded work. */
  private currentRevision = 0;

  /** Highest event sequence included in accepted data. */
  private acceptedSequence = 0;

  /** Newest sequence that the next accepted response must include. */
  private minimumSequence = 0;

  /** Whether the resource must be refreshed before it is current. */
  private refreshRequired = false;

  /** Whether this resource has released its request and retained data. */
  private disposed = false;

  /** Current resource request, if one is active. */
  private request: AbortController | null = null;

  /** Loads one current resource value. */
  private loader: (signal: AbortSignal) => Promise<TValue>;

  /** Creates an independently abortable resource owner. */
  constructor(loader: (signal: AbortSignal) => Promise<TValue>)
  {
    this.loader = loader;
  }

  /** Returns the latest accepted resource value. */
  get data(): TValue | null {
    return this.value;
  }

  /** Returns the current request generation. */
  get revision(): number {
    return this.currentRevision;
  }

  /** Returns the highest event sequence included in accepted data. */
  get lastEventSequence(): number {
    return this.acceptedSequence;
  }

  /** Reports whether the resource has work that still needs a successful response. */
  get needsRefresh(): boolean {
    return this.value === null || this.refreshRequired;
  }

  /** Reports whether one resource request is active. */
  get isLoading(): boolean {
    return this.request !== null;
  }

  /** Returns the newest sequence required by an invalidation. */
  get requiredSequence(): number {
    return this.minimumSequence;
  }

  /** Marks the resource stale through the supplied sequence. */
  invalidate(sequence = this.lastEventSequence): void
  {
    this.throwIfDisposed();
    const requiredSequence = validateResourceSequence(sequence);
    this.minimumSequence = Math.max(this.minimumSequence, requiredSequence);
    this.refreshRequired = true;
  }

  /** Replaces the next request while retaining accepted data and sequence requirements. */
  protected replaceLoader(loader: (signal: AbortSignal) => Promise<TValue>): void
  {
    this.invalidate();
    this.loader = loader;
  }

  /** Loads the resource while retaining current data until its replacement is accepted. */
  async load(minimumSequence = 0): Promise<TValue>
  {
    this.throwIfDisposed();
    const requiredSequence = validateResourceSequence(minimumSequence);
    if (requiredSequence > 0) this.invalidate(requiredSequence);
    this.request?.abort();
    const controller = new AbortController();
    const requestRevision = ++this.currentRevision;
    this.request = controller;
    try {
      const value = await this.loader(controller.signal);
      const responseSequence = this.accept(value, requestRevision, requiredSequence);
      this.value = value;
      this.acceptedSequence = Math.max(this.acceptedSequence, responseSequence);
      if (this.acceptedSequence >= this.minimumSequence) {
        this.minimumSequence = 0;
        this.refreshRequired = false;
      }
      return value;
    }
    finally {
      if (this.request === controller) this.request = null;
    }
  }

  /** Aborts active work while retaining accepted data and invalidation state. */
  pause(): void
  {
    if (this.disposed) return;
    ++this.currentRevision;
    this.request?.abort();
    this.request = null;
  }

  /** Aborts active work and releases all retained resource state. */
  dispose(): void
  {
    if (this.disposed) return;
    this.disposed = true;
    ++this.currentRevision;
    this.request?.abort();
    this.request = null;
    this.value = null;
    this.acceptedSequence = 0;
    this.minimumSequence = 0;
    this.refreshRequired = false;
  }

  /** Reports whether an exception is an expected cancellation or stale response. */
  static isCancellation(error: unknown): boolean
  {
    return error instanceof StaleResourceResponseError
      || error instanceof DOMException && error.name === "AbortError";
  }

  /** Validates and returns the sequence of an acceptable response. */
  protected accept(
    value: SequencedResourceValue,
    requestRevision: number,
    minimumSequence: number): number
  {
    const responseSequence = validateResourceSequence(value.lastEventSequence);
    const requiredSequence = Math.max(
      minimumSequence,
      this.minimumSequence,
      this.acceptedSequence);
    if (this.disposed
      || requestRevision !== this.currentRevision
      || responseSequence < requiredSequence) {
      throw new StaleResourceResponseError(
        requestRevision,
        this.currentRevision,
        responseSequence,
        requiredSequence);
    }
    return responseSequence;
  }

  /** Prevents new work after ownership has been released. */
  protected throwIfDisposed(): void
  {
    if (this.disposed) throw new DOMException("The resource was disposed.", "AbortError");
  }
}
