////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/automatic_continuation.ts
//
//  Abstract:
//      Resource-owned automatic continuation observers for paged dashboard collections.
//

interface AutomaticContinuationEntry<TOwner extends object> {
  owner: TOwner;
  observer: IntersectionObserver;
  valid: () => boolean;
}

/** Owns automatic paging sentinels and disconnects them with their page resource. */
export class AutomaticContinuationRegistry<TOwner extends object> {
  private readonly entries = new Map<string, AutomaticContinuationEntry<TOwner>>();

  /** Replaces one continuation sentinel and starts observing it after attachment. */
  render(options: {
    key: string;
    owner: TOwner;
    className: string;
    valid: () => boolean;
    load: () => void;
    rootMargin?: string;
  }): HTMLElement {
    this.disconnect(options.key);
    const sentinel = document.createElement("span");
    sentinel.className = options.className;
    sentinel.setAttribute("aria-hidden", "true");
    const observer = new IntersectionObserver(entries => {
      if (!entries.some(entry => entry.isIntersecting)) return;
      observer.disconnect();
      if (this.entries.get(options.key)?.observer === observer) {
        this.entries.delete(options.key);
      }
      if (options.valid()) options.load();
    }, { rootMargin: options.rootMargin ?? "600px 0px" });
    this.entries.set(options.key, {
      owner: options.owner,
      observer,
      valid: options.valid,
    });
    requestAnimationFrame(() => {
      if (sentinel.isConnected) observer.observe(sentinel);
      else this.disconnect(options.key, observer);
    });
    return sentinel;
  }

  /** Disconnects continuations whose captured ownership is no longer valid. */
  prune(): void {
    for (const [key, entry] of this.entries) {
      if (entry.valid()) continue;
      entry.observer.disconnect();
      this.entries.delete(key);
    }
  }

  /** Disconnects one continuation, optionally only when it still owns the observer. */
  disconnect(key: string, expected?: IntersectionObserver): void {
    const entry = this.entries.get(key);
    if (!entry || expected && entry.observer !== expected) return;
    entry.observer.disconnect();
    this.entries.delete(key);
  }

  /** Disconnects every continuation, optionally limited to one page owner. */
  clear(owner?: TOwner): void {
    for (const [key, entry] of this.entries) {
      if (owner && entry.owner !== owner) continue;
      entry.observer.disconnect();
      this.entries.delete(key);
    }
  }
}
