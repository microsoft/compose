import type { SequencedResourceValue } from "./sequenced_resource";

/** Callbacks binding generic retry ownership to one page-specific resource. */
export interface SupplementalResourceControllerOptions<TOwner, TValue extends SequencedResourceValue> {
  /** Human-readable resource name used in diagnostics. */
  name: string;
  /** Canonical owner slot for accepted data. */
  slot: string;
  /** Returns the resource owner currently allowed to accept work. */
  currentOwner(): TOwner | null;
  /** Loads one canonical or temporary resource slot. */
  load(owner: TOwner, minimumSequence: number, slot: string): Promise<TValue>;
  /** Promotes one accepted temporary value into its canonical slot. */
  commit(
    owner: TOwner,
    value: TValue,
    minimumSequence: number,
    requestSlot: string): void;
  /** Releases one temporary request slot. */
  release(owner: TOwner, requestSlot: string): void;
  /** Renders accepted data without replacing retained sibling content. */
  render(): void;
  /** Clears this resource's scoped loading presentation. */
  clearLoading(): void;
  /** Identifies expected cancellation and stale-response failures. */
  isCancellation(error: unknown): boolean;
  /** Delay before retrying one unexpected load failure. */
  retryDelayMilliseconds?: number;
}

/** Owns retained supplemental resource loading, retry, and lifecycle state. */
export class SupplementalResourceController<TOwner, TValue extends SequencedResourceValue> {
  private pending = false;
  private pendingSequence = 0;
  private activeSequence = 0;
  private running = false;
  private retryTimer: ReturnType<typeof globalThis.setTimeout> | null = null;
  private generation = 0;
  private paused = false;

  constructor(
    private readonly options: SupplementalResourceControllerOptions<TOwner, TValue>) {}

  /** Loads the canonical slot and records accepted freshness. */
  async load(owner: TOwner, minimumSequence = 0): Promise<TValue> {
    const value = await this.options.load(
      owner,
      minimumSequence,
      this.options.slot);
    this.accept(value.lastEventSequence);
    return value;
  }

  /** Coalesces a refresh to the newest required sequence. */
  refresh(minimumSequence: number): void {
    this.pending = true;
    this.pendingSequence = Math.max(this.pendingSequence, minimumSequence);
    if (this.running || this.paused) return;
    if (this.retryTimer !== null) {
      globalThis.clearTimeout(this.retryTimer);
      this.retryTimer = null;
    }
    void this.drain();
  }

  /** Cancels all retained retry state for a new owner. */
  reset(): void {
    this.generation++;
    this.paused = false;
    this.pending = false;
    this.pendingSequence = 0;
    this.activeSequence = 0;
    this.running = false;
    if (this.retryTimer !== null) globalThis.clearTimeout(this.retryTimer);
    this.retryTimer = null;
  }

  /** Suspends retry timers without losing required freshness. */
  pause(): void {
    this.paused = true;
    if (this.running) this.pending = true;
    this.pendingSequence = Math.max(
      this.pendingSequence,
      this.activeSequence);
    if (this.retryTimer !== null) globalThis.clearTimeout(this.retryTimer);
    this.retryTimer = null;
  }

  /** Resumes queued work for the current owner. */
  resume(): void {
    this.paused = false;
    if (this.pending && !this.running) this.refresh(this.pendingSequence);
  }

  /** Clears pending work satisfied by one accepted sequence. */
  private accept(lastEventSequence: number): void {
    if (this.pendingSequence <= lastEventSequence) {
      this.pending = false;
      this.pendingSequence = 0;
    }
    if (this.activeSequence <= lastEventSequence) this.activeSequence = 0;
  }

  /** Drains coalesced work until paused, replaced, or fully accepted. */
  private async drain(): Promise<void> {
    const generation = this.generation;
    this.running = true;
    try {
      while (!this.paused
        && generation === this.generation
        && this.pending) {
        const minimumSequence = this.pendingSequence;
        this.pending = false;
        this.pendingSequence = 0;
        this.activeSequence = minimumSequence;
        const owner = this.options.currentOwner();
        if (!owner) return;
        const requestSlot = `${this.options.slot}-refresh`;
        try {
          const value = await this.options.load(
            owner,
            minimumSequence,
            requestSlot);
          if (this.paused) {
            this.options.release(owner, requestSlot);
            this.pending = true;
            this.pendingSequence = Math.max(
              this.pendingSequence,
              minimumSequence);
            return;
          }
          if (this.options.currentOwner() !== owner) {
            this.options.release(owner, requestSlot);
            return;
          }
          this.options.commit(
            owner,
            value,
            minimumSequence,
            requestSlot);
          this.options.release(owner, requestSlot);
          this.accept(value.lastEventSequence);
          this.options.clearLoading();
          this.options.render();
        }
        catch (error) {
          this.options.release(owner, requestSlot);
          if (generation !== this.generation) return;
          this.activeSequence = 0;
          if (this.options.isCancellation(error)) continue;
          console.warn(`Failed to refresh ${this.options.name}.`, error);
          this.pending = true;
          this.pendingSequence = Math.max(
            this.pendingSequence,
            minimumSequence);
          if (this.paused) return;
          this.retryTimer = globalThis.setTimeout(() => {
            this.retryTimer = null;
            this.refresh(this.pendingSequence);
          }, this.options.retryDelayMilliseconds ?? 1_000);
          return;
        }
      }
    }
    finally {
      if (generation === this.generation) {
        this.activeSequence = 0;
        this.running = false;
        if (!this.paused && this.pending && this.retryTimer === null) {
          this.refresh(this.pendingSequence);
        }
      }
    }
  }
}
