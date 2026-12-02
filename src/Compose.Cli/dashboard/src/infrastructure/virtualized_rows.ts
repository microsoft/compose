////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/virtualized_rows.ts
//
//  Abstract:
//      Bounded fixed-height row materialization for large local collections.
//

import { registerDomDisposer } from "../ui/dom";

/** Selector for interactive elements whose focus should survive a virtualized row re-render. */
const focusableRowControlSelector =
  "button, [href], input, select, textarea, [tabindex]";

/** Notifies diff controls when their visible rows have changed. */
export const virtualRowsRenderedEvent = "dashboard:virtual-rows-rendered";

/** Stable rendered range and spacer sizes for one fixed-height row collection. */
export interface FixedRowWindow {
  start: number;
  end: number;
  beforePixels: number;
  afterPixels: number;
}

/** Options for one threshold-gated fixed-height row collection. */
export interface VirtualizedFixedRowsOptions<T> {
  threshold: number;
  estimatedRowHeight: number;
  overscanViewports: number;
  retentionViewports: number;
  root: () => HTMLElement | null;
  render: (item: T, index: number) => HTMLElement;
  width: (item: T) => number;
}

/** Finds the nearest ancestor that currently owns vertical scrolling. */
export function nearestVerticalScrollRoot(host: HTMLElement): HTMLElement | null {
  for (let current = host.parentElement; current; current = current.parentElement) {
    const overflow = getComputedStyle(current).overflowY;
    if (overflow === "auto" || overflow === "scroll") return current;
  }
  return null;
}

/** Calculates one bounded row window while preserving the full scroll extent. */
export function fixedRowWindow(
  count: number,
  viewportStart: number,
  viewportHeight: number,
  rowHeight: number,
  overscanPixels: number): FixedRowWindow {
  const safeCount = Math.max(0, Math.floor(count));
  const safeRowHeight = Math.max(1, rowHeight);
  const startPixels = Math.max(0, viewportStart - Math.max(0, overscanPixels));
  const endPixels = Math.max(
    startPixels,
    viewportStart + Math.max(1, viewportHeight) + Math.max(0, overscanPixels));
  const start = Math.min(safeCount, Math.floor(startPixels / safeRowHeight));
  const end = Math.min(
    safeCount,
    Math.max(start + 1, Math.ceil(endPixels / safeRowHeight)));
  return {
    start,
    end,
    beforePixels: start * safeRowHeight,
    afterPixels: Math.max(0, (safeCount - end) * safeRowHeight),
  };
}

/** Renders every small collection and windows only collections above the threshold. */
export function renderVirtualizedFixedRows<T>(
  host: HTMLElement,
  items: readonly T[],
  options: VirtualizedFixedRowsOptions<T>): void {
  if (items.length <= options.threshold) {
    host.append(...items.map((item, index) => options.render(item, index)));
    return;
  }
  new FixedRowVirtualizer(host, items, options).install();
}

/** Owns one fixed-height virtual row window and its scroll listener. */
class FixedRowVirtualizer<T> {
  readonly host: HTMLElement;
  readonly items: readonly T[];
  readonly options: VirtualizedFixedRowsOptions<T>;
  readonly before = document.createElement("div");
  readonly window = document.createElement("div");
  readonly after = document.createElement("div");
  readonly sentinel: HTMLElement;
  root: HTMLElement | null = null;
  rowHeight: number;
  frame = 0;
  start = -1;
  end = -1;

  constructor(
    host: HTMLElement,
    items: readonly T[],
    options: VirtualizedFixedRowsOptions<T>) {
    this.host = host;
    this.items = items;
    this.options = options;
    this.rowHeight = Math.max(1, options.estimatedRowHeight);
    this.before.className = "dashboard-virtual-row-spacer";
    this.window.className = "dashboard-virtual-row-window";
    this.after.className = "dashboard-virtual-row-spacer";
    const widthIndex = this.widestItemIndex();
    this.sentinel = options.render(items[widthIndex], widthIndex);
    this.sentinel.classList.add("dashboard-virtual-row-sentinel");
    this.sentinel.setAttribute("aria-hidden", "true");
    for (const control of this.sentinel.querySelectorAll<HTMLElement>(
      focusableRowControlSelector)) {
      control.tabIndex = -1;
    }
  }

  /** Installs the virtual structure and binds it after the owning view enters the DOM. */
  install(): void {
    this.host.classList.add("dashboard-virtual-rows");
    this.host.setAttribute("role", "list");
    this.host.append(this.before, this.window, this.after, this.sentinel);
    registerDomDisposer(this.host, () => this.disconnect());
    this.renderWindow(fixedRowWindow(
      this.items.length,
      0,
      this.rowHeight * 30,
      this.rowHeight,
      this.rowHeight * 30));
    requestAnimationFrame(() => this.connect());
  }

  /** Attaches to the resolved vertical scroll owner without introducing global listeners. */
  connect(): void {
    if (!this.host.isConnected) return;
    this.root = this.options.root();
    if (!this.root) {
      this.renderWindow({
        start: 0,
        end: this.items.length,
        beforePixels: 0,
        afterPixels: 0,
      });
      return;
    }
    this.root.addEventListener("scroll", this.schedule, { passive: true });
    this.reconcile(true);
  }

  /** Releases the scroll listener and pending animation-frame work. */
  disconnect(): void {
    this.root?.removeEventListener("scroll", this.schedule);
    this.root = null;
    if (this.frame) cancelAnimationFrame(this.frame);
    this.frame = 0;
  }

  /** Coalesces scroll work to one row-window replacement per animation frame. */
  readonly schedule = (): void => {
    if (this.frame) return;
    this.frame = requestAnimationFrame(() => {
      this.frame = 0;
      this.reconcile();
    });
  };

  /** Recalculates the visible window and corrects the initial row-height estimate once. */
  reconcile(force = false): void {
    if (!this.root || !this.host.isConnected) return;
    const viewport = this.viewport();
    const visible = fixedRowWindow(
      this.items.length,
      viewport.start,
      viewport.height,
      this.rowHeight,
      0);
    const retentionRows = Math.ceil(
      viewport.height * this.options.retentionViewports / this.rowHeight);
    const retainedBefore = this.start === 0
      || visible.start >= this.start + retentionRows;
    const retainedAfter = this.end === this.items.length
      || visible.end <= this.end - retentionRows;
    if (!force && retainedBefore && retainedAfter) return;
    const next = fixedRowWindow(
      this.items.length,
      viewport.start,
      viewport.height,
      this.rowHeight,
      viewport.height * this.options.overscanViewports);
    if (force || next.start !== this.start || next.end !== this.end) {
      this.renderWindow(next);
    }
    const measured = this.window.firstElementChild?.getBoundingClientRect().height ?? 0;
    if (measured > 0 && Math.abs(measured - this.rowHeight) > 0.25) {
      this.rowHeight = measured;
      this.renderWindow(fixedRowWindow(
        this.items.length,
        viewport.start,
        viewport.height,
        this.rowHeight,
        viewport.height * this.options.overscanViewports));
    }
  }

  /** Returns the viewport offset relative to the virtual row content. */
  viewport(): { start: number; height: number } {
    const root = this.root!;
    if (root === this.host) {
      return {
        start: root.scrollTop,
        height: Math.max(1, root.clientHeight),
      };
    }
    const rootBounds = root.getBoundingClientRect();
    const hostBounds = this.host.getBoundingClientRect();
    const paddingTop = Number.parseFloat(getComputedStyle(this.host).paddingTop) || 0;
    return {
      start: Math.max(0, rootBounds.top - hostBounds.top - paddingTop),
      height: Math.max(1, rootBounds.height),
    };
  }

  /** Replaces only the bounded materialized rows while retaining exact spacer height. */
  renderWindow(next: FixedRowWindow): void {
    const active = document.activeElement;
    const focus = active instanceof HTMLElement && this.window.contains(active)
      ? this.focusedControl(active, next)
      : null;
    if (focus?.outside) {
      this.host.tabIndex = -1;
      this.host.focus({ preventScroll: true });
    }
    const fragment = document.createDocumentFragment();
    for (let index = next.start; index < next.end; index++) {
      const row = this.options.render(this.items[index], index);
      row.dataset.virtualRowIndex = String(index);
      row.setAttribute("role", "listitem");
      row.setAttribute("aria-posinset", String(index + 1));
      row.setAttribute("aria-setsize", String(this.items.length));
      fragment.append(row);
    }
    this.before.style.blockSize = `${next.beforePixels}px`;
    this.after.style.blockSize = `${next.afterPixels}px`;
    this.window.replaceChildren(fragment);
    if (focus && !focus.outside) {
      const row = this.window.querySelector<HTMLElement>(
        `[data-virtual-row-index="${focus.rowIndex}"]`);
      const controls = row?.querySelectorAll<HTMLElement>(
        focusableRowControlSelector);
      controls?.item(focus.controlIndex)?.focus({ preventScroll: true });
    }
    this.start = next.start;
    this.end = next.end;
    this.host.dispatchEvent(new CustomEvent(virtualRowsRenderedEvent, { bubbles: true }));
  }

  /** Captures one focused row control so its replacement can regain focus. */
  focusedControl(
    active: HTMLElement,
    next: FixedRowWindow): { rowIndex: number; controlIndex: number; outside: boolean } | null {
    const row = active.closest<HTMLElement>("[data-virtual-row-index]");
    const index = Number(row?.dataset.virtualRowIndex);
    if (!row || !Number.isInteger(index)) return null;
    const controls = [...row.querySelectorAll<HTMLElement>(
      focusableRowControlSelector)];
    const controlIndex = controls.indexOf(active);
    if (controlIndex < 0) return null;
    return {
      rowIndex: index,
      controlIndex,
      outside: index < next.start || index >= next.end,
    };
  }

  /** Selects one width sentinel without materializing every row. */
  widestItemIndex(): number {
    let widestIndex = 0;
    let widest = -1;
    for (let index = 0; index < this.items.length; index++) {
      const width = this.options.width(this.items[index]);
      if (width <= widest) continue;
      widest = width;
      widestIndex = index;
    }
    return widestIndex;
  }
}
