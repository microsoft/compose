////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/icons.ts
//
//  Abstract:
//      Inline SVG icon helpers for the Compose dashboard.
//

import { el,svgNamespace } from "./dom";

/**
 * Inline SVG icon registry for the static dashboard bundle.
 *
 * Keeping icons local avoids external CDN/font dependencies and keeps the
 * C#-served dashboard fully self-contained.
 */
const iconPaths: Record<string, Array<[string, Record<string, string | number>]>> = {
  file: [
    ["path", { d: "M6 4.2h7.2L18 9v10.2H6z" }],
    ["path", { d: "M13.2 4.2v5.4H18" }],
  ],
  folder: [
    ["path", { d: "M3 7V5a1 1 0 0 1 1-1h5l2 3h9a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V7z" }],
  ],
  transform: [
    ["path", { d: "M7.7 8.5 4.2 12l3.5 3.5" }],
    ["path", { d: "M16.3 8.5 19.8 12l-3.5 3.5" }],
    ["path", { d: "M13.4 5.6 10.6 18.4" }],
  ],
  target: [
    ["circle", { cx: 12, cy: 12, r: 8 }],
    ["circle", { cx: 12, cy: 12, r: 3 }],
    ["path", { d: "M12 2v3M12 19v3M2 12h3M19 12h3" }],
  ],
  "metric-target": [
    ["circle", { cx: 12, cy: 12, r: 5 }],
    ["circle", { cx: 12, cy: 12, r: 1.7 }],
    ["path", { d: "M12 3.5v3M12 17.5v3M3.5 12h3M17.5 12h3" }],
  ],
  "metric-check": [
    ["path", { d: "m7 12.2 3.2 3.2L17.2 8" }],
  ],
  sparkles: [
    ["path", { d: "M12 4.2 13.8 9l4.8 1.8-4.8 1.8L12 17.4l-1.8-4.8-4.8-1.8L10.2 9z" }],
    ["path", { d: "M18.6 15.2 19.4 17l1.8.8-1.8.8-.8 1.8-.8-1.8-1.8-.8 1.8-.8z" }],
  ],
  eraser: [
    ["path", { d: "m7 21-4.3-4.3a2.35 2.35 0 0 1 0-3.3L13.4 2.7a2.35 2.35 0 0 1 3.3 0l4.6 4.6a2.35 2.35 0 0 1 0 3.3L11 21z" }],
    ["path", { d: "m5 11 9 9" }],
    ["path", { d: "M7 21h15" }],
  ],
  refresh: [
    ["path", { d: "M3 11a9 9 0 0 1 15.36-6.36L21 7" }],
    ["path", { d: "M21 3v4h-4" }],
    ["path", { d: "M21 13a9 9 0 0 1-15.36 6.36L3 17" }],
    ["path", { d: "M3 21v-4h4" }],
  ],
  restart: [
    ["path", { d: "M20 12a8 8 0 1 1-2.34-5.66L20 8" }],
    ["path", { d: "M20 4v4h-4" }],
  ],
  download: [
    ["path", { d: "M12 3v12" }],
    ["path", { d: "m7 10 5 5 5-5" }],
    ["path", { d: "M5 16v5h14v-5" }],
  ],
  lens: [
    ["circle", { cx: 10.2, cy: 10.2, r: 5.4 }],
    ["path", { d: "M14.4 14.4 19.2 19.2" }],
  ],
  "lens-check": [
    ["circle", { cx: 10.5, cy: 10.5, r: 7.5 }],
    ["path", { d: "M15.8 15.8 21 21" }],
    ["path", { d: "m7.2 10.5 2.2 2.2 4.4-4.4" }],
  ],
  filter: [
    ["path", { d: "M4 5h16l-6.5 7.2v5.3l-3 1.5v-6.8z" }],
  ],
  "sort-descending": [
    ["path", { d: "M4 6h16" }],
    ["path", { d: "M4 12h11" }],
    ["path", { d: "M4 18h6" }],
  ],
  fingerprint: [
    ["path", { d: "M2 12C2 6.5 6.5 2 12 2a10 10 0 0 1 8 4" }],
    ["path", { d: "M5 19.5C5.5 18 6 15 6 12c0-.7.12-1.37.34-2" }],
    ["path", { d: "M17.29 21.02c.12-.6.43-2.3.5-3.02" }],
    ["path", { d: "M12 10a2 2 0 0 0-2 2c0 1.02-.1 2.51-.26 4" }],
    ["path", { d: "M8.65 22c.21-.66.45-1.32.57-2" }],
    ["path", { d: "M14 13.12c0 2.38 0 6.38-1 8.88" }],
    ["path", { d: "M2 16h.01" }],
    ["path", { d: "M21.8 16c.2-2 .13-5.35 0-6" }],
    ["path", { d: "M9 6.8a6 6 0 0 1 9 5.2c0 .47 0 1.17-.02 2" }],
  ],
  "prompt-message": [
    ["path", { d: "M5 5h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-7l-4.5 3v-3H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z" }],
    ["path", { d: "M7.5 9.5h9" }],
    ["path", { d: "M7.5 12.5h7" }],
  ],
  send: [
    ["path", { d: "m21 3-6.3 18-3.6-8.1L3 9.3Z" }],
    ["path", { d: "M21 3 11.1 12.9" }],
  ],
  iteration: [
    ["path", {
      d: "M2.5 7.25a4.75 4.75 0 0 1 9.5 0 .75.75 0 0 0 1.5 0 6.25 6.25 0 1 0-6.25 6.25H12v2.146c0 .223.27.335.427.177l2.896-2.896a.25.25 0 0 0 0-.354l-2.896-2.896A.25.25 0 0 0 12 9.854V12H7.25A4.75 4.75 0 0 1 2.5 7.25Z",
      fill: "currentColor",
      stroke: "none",
      transform: "scale(1.4)",
    }],
  ],
  bot: [
    ["path", { d: "M12 4v3" }],
    ["rect", { x: 5, y: 7, width: 14, height: 11, rx: 2.5 }],
    ["path", { d: "M4 12h1" }],
    ["path", { d: "M19 12h1" }],
    ["circle", { cx: 9.2, cy: 12, r: 0.8, fill: "currentColor", stroke: "none" }],
    ["circle", { cx: 14.8, cy: 12, r: 0.8, fill: "currentColor", stroke: "none" }],
    ["path", { d: "M9.5 15h5" }],
  ],
  compass: [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "M15.8 8.2 13.4 13.4 8.2 15.8l2.4-5.2z" }],
  ],
  "metric-file": [
    ["path", { d: "M8.5 6.2h6.2l2.8 2.8v10.8h-9z" }],
    ["path", { d: "M14.7 6.2V9h2.8" }],
    ["path", { d: "M6.5 17.8h-1V4.2h8.2v1.2" }],
  ],
  "metric-alert": [
    ["path", { d: "M12 5 20 18.5H4z" }],
    ["path", { d: "M12 10v3.6" }],
    ["path", { d: "M12 16.3h.01" }],
  ],
  "alert-circle": [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "M12 7.8v5.4" }],
    ["path", { d: "M12 16.3h.01" }],
  ],
  ban: [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "M6.2 6.2 17.8 17.8" }],
  ],
  "decision-diamond": [
    ["path", { d: "M12 3.8 20.2 12 12 20.2 3.8 12z" }],
    ["path", { d: "M9.2 12.1 11.1 14l3.8-4.2" }],
  ],
  "shield-check": [
    ["path", { d: "M12 3.5 19 6v5.4c0 4.2-2.6 7.4-7 9.1-4.4-1.7-7-4.9-7-9.1V6z" }],
    ["path", { d: "m8.7 12.2 2.1 2.1 4.4-5" }],
  ],
  "shield-alert": [
    ["path", { d: "M12 3.5 19 6v5.4c0 4.2-2.6 7.4-7 9.1-4.4-1.7-7-4.9-7-9.1V6z" }],
    ["path", { d: "M12 8v5" }],
    ["path", { d: "M12 16.3h.01" }],
  ],
  "heart-pulse": [
    ["path", { d: "M19.2 5.4a5 5 0 0 0-7.1 0L12 5.5l-.1-.1a5 5 0 0 0-7.1 7.1L12 19.7l7.2-7.2a5 5 0 0 0 0-7.1z" }],
    ["path", { d: "M4 12h3.1l1.5-3.4 2.2 6.8 1.6-3.4H16" }],
  ],
  pulse: [
    ["path", { d: "M3.6 12h3.6l1.7-4.8 3.8 9.6 2.4-4.8h5.3" }],
  ],
  shield: [
    ["path", { d: "M12 3.5 19 6v5.4c0 4.2-2.6 7.4-7 9.1-4.4-1.7-7-4.9-7-9.1V6z" }],
  ],
  arrows: [
    ["path", { d: "M7 8h10" }],
    ["path", { d: "m14 5 3 3-3 3" }],
    ["path", { d: "M17 16H7" }],
    ["path", { d: "m10 13-3 3 3 3" }],
  ],
  sliders: [
    ["path", { d: "M4 7h3" }],
    ["path", { d: "M11 7h9" }],
    ["circle", { cx: 9, cy: 7, r: 2, fill: "currentColor" }],
    ["path", { d: "M4 17h9" }],
    ["path", { d: "M17 17h3" }],
    ["circle", { cx: 15, cy: 17, r: 2, fill: "currentColor" }],
  ],
  "ellipsis-horizontal": [
    ["circle", { cx: 5, cy: 12, r: 2, fill: "currentColor", stroke: "none" }],
    ["circle", { cx: 12, cy: 12, r: 2, fill: "currentColor", stroke: "none" }],
    ["circle", { cx: 19, cy: 12, r: 2, fill: "currentColor", stroke: "none" }],
  ],
  "chevron-right": [
    ["path", { d: "m9 6 6 6-6 6" }],
  ],
  "chevrons-right": [
    ["path", { d: "m6 7 5 5-5 5" }],
    ["path", { d: "m13 7 5 5-5 5" }],
  ],
  "chevron-left": [
    ["path", { d: "m15 6-6 6 6 6" }],
  ],
  "chevron-down": [
    ["path", { d: "m6 9 6 6 6-6" }],
  ],
  "chevron-up": [
    ["path", { d: "m6 15 6-6 6 6" }],
  ],
  "chevrons-down": [
    ["path", { d: "m7 6 5 5 5-5" }],
    ["path", { d: "m7 13 5 5 5-5" }],
  ],
  "chevrons-up": [
    ["path", { d: "m7 11 5-5 5 5" }],
    ["path", { d: "m7 18 5-5 5 5" }],
  ],
  x: [
    ["path", { d: "M18 6 6 18" }],
    ["path", { d: "m6 6 12 12" }],
  ],
  puzzle: [
    ["path", { d: "M8.5 4h4v3h1.2a2 2 0 1 1 0 4H12.5v2.5h-3V11H7a2 2 0 1 1 0-4h1.5z" }],
    ["path", { d: "M12.5 13.5H16v3.5a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2v-2.5h2.5" }],
  ],
  mcp: [
    ["path", {
      "fill-rule": "evenodd",
      "clip-rule": "evenodd",
      fill: "currentColor",
      stroke: "none",
      transform: "translate(2 2) scale(1.25)",
      d: "M14.5565 7.87462C14.5385 7.89312 14.5205 7.91112 14.5025 7.92862L8.69849 13.6201C8.62599 13.6906 8.62449 13.8061 8.69499 13.8786C8.69599 13.8801 8.69749 13.8811 8.69849 13.8821L9.89049 15.0516C10.1075 15.2626 10.1125 15.6101 9.90149 15.8276C9.89799 15.8311 9.89449 15.8351 9.89049 15.8386C9.66699 16.0556 9.31199 16.0556 9.08849 15.8386L7.89649 14.6701C7.38949 14.1776 7.37799 13.3671 7.87049 12.8601C7.87899 12.8511 7.88749 12.8426 7.89649 12.8341L13.7005 7.14212C14.352 6.50762 14.3665 5.46512 13.732 4.81362C13.7215 4.80312 13.711 4.79262 13.7005 4.78212L13.667 4.74962C12.998 4.09862 11.9325 4.09762 11.2625 4.74762L6.48099 9.43712L6.47949 9.43862L6.41399 9.50312C6.19049 9.72062 5.83449 9.72062 5.61149 9.50312C5.39449 9.29162 5.38949 8.94462 5.60049 8.72712C5.60399 8.72362 5.60749 8.71962 5.61149 8.71612L10.46 3.96062C11.1105 3.32512 11.123 2.28262 10.4875 1.63212C10.478 1.62212 10.468 1.61262 10.458 1.60262C9.78799 0.950619 8.72099 0.950619 8.05149 1.60262L1.63499 7.89512C1.41149 8.11212 1.05649 8.11212 0.832987 7.89512C0.615987 7.68412 0.610987 7.33662 0.821987 7.11912C0.825487 7.11562 0.828987 7.11162 0.832987 7.10812L7.24999 0.815119C8.36599 -0.271381 10.1445 -0.271381 11.2605 0.815119C11.8905 1.42762 12.189 2.30512 12.063 3.17512C12.9435 3.05012 13.8325 3.34062 14.469 3.96162L14.5025 3.99512C15.5885 5.05162 15.613 6.78812 14.5565 7.87412V7.87462ZM12.8655 6.32212C13.083 6.11062 13.0875 5.76362 12.8765 5.54612C12.873 5.54262 12.8695 5.53862 12.8655 5.53512C12.642 5.31762 12.286 5.31762 12.063 5.53512L7.31699 10.1896C6.64699 10.8416 5.57999 10.8416 4.91049 10.1896C4.25899 9.55512 4.24449 8.51262 4.87899 7.86112C4.88949 7.85062 4.89999 7.84012 4.91049 7.82962L9.65699 3.17512C9.87399 2.96362 9.87899 2.61662 9.66799 2.39912C9.66449 2.39562 9.66099 2.39162 9.65699 2.38812C9.43349 2.17062 9.07749 2.17062 8.85449 2.38812L4.10849 7.04262C3.02249 8.09912 2.99799 9.83562 4.05449 10.9216C4.07249 10.9401 4.09049 10.9581 4.10849 10.9756C5.22499 12.0616 7.00299 12.0616 8.11899 10.9756L12.8655 6.32112V6.32212Z"
    }],
  ],
  "file-diff": [
    ["path", { d: "M6 4.2h7.2L18 9v10.2H6z" }],
    ["path", { d: "M13.2 4.2v5.4H18" }],
    ["path", { d: "M9.6 13.2h4.8" }],
    ["path", { d: "M9.6 16.2H12" }],
  ],
  plus: [
    ["path", { d: "M12 5v14" }],
    ["path", { d: "M5 12h14" }],
  ],
  minus: [
    ["path", { d: "M5 12h14" }],
  ],
  "git-branch": [
    ["circle", { cx: 6, cy: 5, r: 2 }],
    ["circle", { cx: 18, cy: 5, r: 2 }],
    ["circle", { cx: 6, cy: 19, r: 2 }],
    ["path", { d: "M6 7v10" }],
    ["path", { d: "M8 5h4a4 4 0 0 1 4 4v8" }],
  ],
  "runner-ring": [
    ["circle", { cx: 12, cy: 12, r: 7.5, pathLength: 100, "stroke-dasharray": "7 5.5" }],
  ],
  database: [
    ["ellipse", { cx: 12, cy: 5.5, rx: 6.5, ry: 2.8 }],
    ["path", { d: "M5.5 5.5v10.8c0 1.5 2.9 2.7 6.5 2.7s6.5-1.2 6.5-2.7V5.5" }],
    ["path", { d: "M5.5 11c0 1.5 2.9 2.7 6.5 2.7s6.5-1.2 6.5-2.7" }],
  ],
  clock: [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "M12 7.5V12l3 2" }],
  ],
  list: [
    ["path", { d: "M8 6h11" }],
    ["path", { d: "M8 12h11" }],
    ["path", { d: "M8 18h11" }],
    ["path", { d: "M4 6h.01" }],
    ["path", { d: "M4 12h.01" }],
    ["path", { d: "M4 18h.01" }],
  ],
  checklist: [
    ["path", { d: "m4.8 6.4 1.5 1.5 2.7-3" }],
    ["path", { d: "M11 6.5h8" }],
    ["path", { d: "m4.8 12 1.5 1.5 2.7-3" }],
    ["path", { d: "M11 12.1h8" }],
    ["path", { d: "m4.8 17.6 1.5 1.5 2.7-3" }],
    ["path", { d: "M11 17.7h8" }],
  ],
  wrench: [
    ["path", { d: "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.8-3.8a6 6 0 0 1-7.9 7.9l-6.9 6.9a2.1 2.1 0 0 1-3-3l6.9-6.9a6 6 0 0 1 7.9-7.9z" }],
  ],
  gear: [
    ["circle", { cx: 12, cy: 12, r: 3 }],
    ["path", { d: "M10 3h4l.5 2.5 1.8 1 2.4-.8 2 3.5-1.9 1.7v2.2l1.9 1.7-2 3.5-2.4-.8-1.8 1-.5 2.5h-4l-.5-2.5-1.8-1-2.4.8-2-3.5 1.9-1.7v-2.2L3.3 9.2l2-3.5 2.4.8 1.8-1z" }],
  ],
  monitor: [
    ["rect", { x: 3, y: 4, width: 18, height: 12, rx: 1.5 }],
    ["path", { d: "M12 16v4M8 20h8" }],
  ],
  hook: [
    ["path", { d: "M12 5v14" }],
    ["path", { d: "M12 8 7.5 5" }],
    ["path", { d: "M12 8l4.5-3" }],
    ["path", { d: "M7.5 5 6.2 8.5" }],
    ["path", { d: "M16.5 5l1.3 3.5" }],
    ["path", { d: "M8.7 15.8h6.6" }],
    ["path", { d: "M10.2 19h3.6" }],
  ],
  copy: [
    ["rect", { x: 8, y: 8, width: 10, height: 12, rx: 1.5 }],
    ["path", { d: "M6 16H5.5A1.5 1.5 0 0 1 4 14.5v-9A1.5 1.5 0 0 1 5.5 4h8A1.5 1.5 0 0 1 15 5.5V6" }],
  ],
  "external-link": [
    ["path", { d: "M14 5h5v5" }],
    ["path", { d: "m19 5-8 8" }],
    ["path", { d: "M17 13v5a1.5 1.5 0 0 1-1.5 1.5h-10A1.5 1.5 0 0 1 4 18V8a1.5 1.5 0 0 1 1.5-1.5h5" }],
  ],
  calendar: [
    ["rect", { x: 4, y: 5, width: 16, height: 15, rx: 2 }],
    ["path", { d: "M8 3v4" }],
    ["path", { d: "M16 3v4" }],
    ["path", { d: "M4 10h16" }],
  ],
  terminal: [
    ["path", { d: "M4 5.5h16v13H4z" }],
    ["path", { d: "m7 9 2.5 2.5L7 14" }],
    ["path", { d: "M11.5 14h4.5" }],
  ],
  "terminal-command": [
    ["path", { d: "m7 8.5 3.25 3.25L7 15" }],
    ["path", { d: "M12.5 15h4.5" }],
  ],
  "fast-forward": [
    ["path", { d: "m6.5 7 5 5-5 5z" }],
    ["path", { d: "m12.5 7 5 5-5 5z" }],
  ],
  "play-circle": [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "m10.4 8.4 5.3 3.6-5.3 3.6z" }],
  ],
  "check-circle": [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "m8.5 12.2 2.2 2.2 4.8-5" }],
  ],
  check: [
    ["path", { d: "M5 12.5 9.5 17 19 6" }],
  ],
  "pause-circle": [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "M10 8.5v7" }],
    ["path", { d: "M14 8.5v7" }],
  ],
  "stop-circle": [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["rect", { x: 8.5, y: 8.5, width: 7, height: 7 }],
  ],
  "x-circle": [
    ["circle", { cx: 12, cy: 12, r: 8.5 }],
    ["path", { d: "m9 9 6 6" }],
    ["path", { d: "m15 9-6 6" }],
  ],
  "message-alert": [
    ["path", { d: "M5 5.5h14v10H9l-4 3z" }],
    ["path", { d: "M12 8v3" }],
    ["path", { d: "M12 13.4h.01" }],
  ],
  lock: [
    ["rect", { x: 6, y: 10, width: 12, height: 9, rx: 1.8 }],
    ["path", { d: "M8.5 10V7.8a3.5 3.5 0 0 1 7 0V10" }],
  ],
  pencil: [
    ["path", { d: "M12 20h9" }],
    ["path", { d: "M5.2 18.8 8.4 18l8-8a1.9 1.9 0 0 0-2.7-2.7l-8 8z" }],
    ["path", { d: "m12.9 8.1 2.7 2.7" }],
  ],
  "file-code": [
    ["path", { d: "M6 4.2h7.2L18 9v10.2H6z" }],
    ["path", { d: "M13.2 4.2v5.4H18" }],
    ["path", { d: "m10 12-2 2 2 2" }],
    ["path", { d: "m14 12 2 2-2 2" }],
  ],
  maximize: [
    ["path", { d: "M8 3H3v5" }],
    ["path", { d: "M16 3h5v5" }],
    ["path", { d: "M21 16v5h-5" }],
    ["path", { d: "M8 21H3v-5" }],
  ],
  "maximize-2": [
    ["path", { d: "M15 3h6v6" }],
    ["path", { d: "m21 3-7 7" }],
    ["path", { d: "M9 21H3v-6" }],
    ["path", { d: "m3 21 7-7" }],
  ],
  "minimize-2": [
    ["path", { d: "m14 10 7-7" }],
    ["path", { d: "M20 10h-6V4" }],
    ["path", { d: "m3 21 7-7" }],
    ["path", { d: "M4 14h6v6" }],
  ],
};

/** Renders static icons in the active dashboard view. */
export function renderStaticIcons(): void {
  for (const node of document.querySelectorAll<HTMLElement>("[data-icon]")) {
    node.replaceChildren(icon(node.dataset.icon, node.classList.contains("summary-icon") ? "summary-svg" : ""));
  }
}

/** Returns icon badge for the active Icons view. */
export function iconBadge(iconName: string, className: string): HTMLSpanElement {
  const badge = el("span", className);
  badge.append(icon(iconName, className.includes("summary-icon") ? "summary-svg" : ""));
  return badge;
}

/** Returns icon for the active Icons view. */
export function icon(iconName?: string, className = ""): SVGSVGElement {
  const svg = document.createElementNS(svgNamespace, "svg");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  if (className) svg.setAttribute("class", className);
  svg.setAttribute("fill", "none");
  svg.setAttribute("stroke", "currentColor");
  svg.setAttribute("stroke-linecap", "round");
  svg.setAttribute("stroke-linejoin", "round");
  svg.setAttribute("stroke-width", "1.8");
  for (const [tag, attrs] of iconPaths[iconName ?? ""] ?? iconPaths.shield) {
    const child = document.createElementNS(svgNamespace, tag);
    for (const [key, value] of Object.entries(attrs)) child.setAttribute(key, String(value));
    svg.append(child);
  }
  return svg;
}
