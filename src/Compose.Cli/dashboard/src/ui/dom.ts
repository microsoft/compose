////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/dom.ts
//
//  Abstract:
//      DOM construction helpers for the Compose dashboard.
//

/** Defines the SVG namespace. */
export const svgNamespace = "http://www.w3.org/2000/svg";
/** Announces the exact pre-mutation boundary for shared DOM subtree replacement. */
export const dashboardDomWillReplaceEvent = "dashboard:dom-will-replace";
/** Tracks per-element cleanup callbacks without preventing garbage collection. */
const domDisposers = new WeakMap<Element, () => void>();

/**
 * Creates an element with optional class/text while keeping text insertion safe.
 * Dashboard rendering should prefer this over string-built HTML.
 */
export function el<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  className = "",
  textValue: string | number | null = null,
): HTMLElementTagNameMap[K] {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (textValue != null) node.textContent = String(textValue);
  return node;
}

/** Replaces the text content of an optional element id. */
export function text(id: string, value: string | number | null | undefined): void {
  const node = document.getElementById(id);
  if (node) node.textContent = value == null ? "" : String(value);
}

/**
 * Replaces children for an id or element and drops null/undefined children.
 * This keeps renderer code concise without using unsafe HTML interpolation.
 */
export function replace(target: string | Element, children: Array<Node | null | undefined | false>): void {
  const node = typeof target === "string" ? document.getElementById(target) : target;
  if (!node) return;
  document.dispatchEvent(new CustomEvent(dashboardDomWillReplaceEvent, { detail: node }));
  disposeDomTree(node);
  node.replaceChildren(...children.filter(Boolean) as Node[]);
}

/** Registers cleanup that runs before an owning DOM subtree is replaced. */
export function registerDomDisposer(node: Element, dispose: () => void): void {
  node.setAttribute("data-dashboard-disposable", "");
  domDisposers.set(node, dispose);
}

/** Disposes registered resources owned by one existing DOM subtree. */
export function disposeDomTree(root: Element): void {
  const nodes = root.matches("[data-dashboard-disposable]")
    ? [root, ...root.querySelectorAll("[data-dashboard-disposable]")]
    : [...root.querySelectorAll("[data-dashboard-disposable]")];
  for (const node of nodes) {
    const dispose = domDisposers.get(node);
    if (!dispose) continue;
    node.removeAttribute("data-dashboard-disposable");
    domDisposers.delete(node);
    dispose();
  }
}
