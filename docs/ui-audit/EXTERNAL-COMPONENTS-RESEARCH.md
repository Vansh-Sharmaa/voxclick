# VoxClick — External Component & Library Research

All libraries below were evaluated against VoxClick's actual web stack (`react: ^19.1.0`, `tailwindcss: ^4.1.8`, `vite: ^6.3.5`, `motion: ^15.0.3`, TypeScript `5.8.3`). **None have been installed in Phase 1.**

---

## 1. Headless Primitives & Component Registries

| Library | License | React 19 & Tailwind v4 | Accessibility (WAI-ARIA) | Maintenance (2026) | Fit for VoxClick |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **shadcn/ui** | MIT (copy-paste CLI) | Full support (Tailwind v4 + React 19). Supports Base UI (default since Jul 2026), Radix, or React Aria bases. | Inherits from chosen base (Base UI / Radix / React Aria). | Very active (`npx shadcn@latest`). | **Recommended**: Use selectively for accessible Dialog, Popover, Tooltip, DropdownMenu, and Command (`cmdk`) rather than hand-rolling modals/menus. |
| **Base UI** (`@base-ui-components/react`) | MIT | Full React 19 & Tailwind v4 support; default base for `shadcn/ui` in 2026. | Built-in WAI-ARIA, focus management, keyboard nav. | Active (MUI / Radix creators). | **Recommended** as the underlying primitive if adopting `shadcn/ui` components. |
| **Radix UI** (`radix-ui`) | MIT | Full React 19 support via unified `radix-ui` package. Smallest bundle size. | Strong WAI-ARIA & screen reader support. | Active, fully supported in `shadcn/ui -b radix`. | **Strong Alternative** if minimal bundle size is prioritized. |
| **React Aria** (`react-aria-components`) | Apache-2.0 | Full React 19 support; first-class `shadcn/ui --base aria` option. | Gold-standard accessibility (screen readers, RTL, keyboard, touch). | Very active (Adobe). | **Recommended** if strict enterprise WCAG 2.2 AA / screen-reader parity is required. |

---

## 2. Animated / Visual Component Collections

| Library | License | Stack | Accessibility | Fit for VoxClick |
| :--- | :--- | :--- | :--- | :--- |
| **Magic UI** | MIT (150+ free components; Pro tier paid) | React 19, Tailwind v4, `motion`, shadcn CLI (`@magicui`). | Varies by effect; decorative effects need `aria-hidden` & reduced-motion guards. | **Selective Use**: Good for subtle polish (e.g., border beam on active AI thinking/listening state, shimmer text). Avoid landing-page bloat. |
| **Aceternity UI** | Proprietary free/paid license (no public repo; commercial end-product use allowed, no resale) | React, Tailwind, `motion`, shadcn CLI (`@aceternity`). | Lower focus on ARIA; mostly marketing/hero effects. | **Not Recommended** for core desktop app UI due to proprietary license and marketing-oriented heavy effects. |

---

## 3. Animation & Icon Libraries

| Library | License | Notes | Recommendation |
| :--- | :--- | :--- | :--- |
| **Motion** (`motion` v15.0.3) | MIT | **Already installed** and powering `DynamicIsland`, `DirectionAwareTabs`, `SidePanel`, `GooeyInput`. | **Keep as primary animation engine**. Add `<MotionConfig reducedMotion=...>` at root. |
| **GSAP** (`gsap`) | Standard "No Charge" Webflow license (plugins became free in 2025; verify terms for commercial redistribution) | Imperative timeline engine; conflicts with `motion` if both mutate transforms on the same element. | **Not needed** for Notch/Studio UI (`motion` already handles layout/spring animations declaratively). |
| **Lucide** (`lucide-react` v0.511.0) | ISC | **Already installed** in `package.json`, though `App.tsx`/`NotchApp.tsx` currently import `@remixicon/react`. | Either standardize on `@remixicon/react` (and remove unused `lucide-react`) or migrate consistently—pick one. |
| **Phosphor Icons** (`@phosphor-icons/react`) | MIT | 6 weights (thin, light, regular, bold, fill, duotone); great for active vs inactive tab/status states. | **Optional upgrade** if duotone/fill states are desired; otherwise keep `@remixicon/react` to avoid churn. |
