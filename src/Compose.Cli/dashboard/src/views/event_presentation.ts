////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/event_presentation.ts
//
//  Abstract:
//      Shared event detail and filter presentation.
//

import { el } from "../ui/dom";
import { titleLabel } from "../ui/format";
import { icon,iconBadge } from "../ui/icons";
import { copyValueButton } from "../ui/dashboard";
import { detailFacts } from "./view_shared";

/** Builds one compact overview activity item. */
export function overviewActivityItem(label, value, href = null, tone = null) {
  const item = el(href ? "a" : "span", `overview-activity-item${tone ? ` ${tone}` : ""}`);
  if (href) item.setAttribute("href", href);
  item.append(el("span", "", label), el("strong", "mono", value));
  return item;
}
/** Returns event filter chip for the active Events view. */
export function eventFilterChip(label, value, onClear) {
  const button = el("button", "chip dashboard-filter-chip");
  button.type = "button";
  button.setAttribute("aria-label", `Clear ${label} filter ${value}`);
  button.append(
    el("span", "dashboard-filter-chip-text", `${label}: ${value}`),
    icon("x", "dashboard-filter-chip-close"),
  );
  button.addEventListener("click", onClear);
  return button;
}
/** Returns an event detail section with a reusable single- or double-column fact layout. */
export function eventDetailSection(title, children, factLayout = "double") {
  const presentChildren = children.filter(Boolean);
  if (!presentChildren.length) return null;
  const section = el(
    "section",
    `dashboard-detail-section dashboard-detail-section-special dashboard-detail-section-facts-${factLayout}`);
  section.append(el("h3", "", title), ...presentChildren);
  return section;
}
/** Returns event status text for the active Events view. */
export function eventStatusText(value) {
  return isPresentEventValue(value) ? titleLabel(value) : null;
}
/** Returns event detail facts for the active Events view. */
export function eventDetailFacts(items) {
  const filtered = items.filter(([, value]) => isPresentEventValue(value));
  if (!filtered.length) return null;
  return detailFacts(filtered);
}
/** Returns first present event value for the active Events view. */
export function firstPresentEventValue(...values) {
  return values.find(isPresentEventValue) ?? null;
}
/** Reports whether is present event value. */
export function isPresentEventValue(value) {
  if (value instanceof Node) return true;
  if (value == null) return false;
  if (typeof value === "boolean") return true;
  if (typeof value === "number") return true;
  const textValue = String(value).trim();
  return textValue !== "" && textValue !== "-" && textValue.toLowerCase() !== "null";
}
/** Returns event json disclosure for the active Events view. */
export function eventJsonDisclosure(event, payloadJson, json, label = "JSON payload", copyLabel = `event #${event.sequence ?? ""} JSON`) {
  const disclosure = el("details", "dashboard-disclosure");
  const summary = el("summary", "dashboard-disclosure-summary");
  summary.append(
    iconBadge("chevron-right", "dashboard-disclosure-chevron"),
    el("span", "dashboard-disclosure-label", label),
    copyValueButton(payloadJson, copyLabel, "inline-copy-button dashboard-copy-button"),
  );
  disclosure.append(summary);
  const body = el("div", "dashboard-disclosure-body");
  body.append(json);
  disclosure.append(body);
  return disclosure;
}
