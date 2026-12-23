# Making a wilco theme (guide for an AI)

A theme = a `.zip` with **`theme.json` at the root** (+ optional images). Import it in Settings › Interface › Add a theme.
Ready-to-copy model: `wilco.zip` (base theme: navy sidebar, orange accent, radius 0, sober style, no logo). A name already taken is refused.

## Minimal example (importable as is)

```json
{
  "name": "Acme",
  "radius": 8,
  "light": { "primary": "#2F6FED", "bg-primary": "#F4F6FA", "bg-card": "#FFFFFF", "text-primary": "#1B2330", "sidebar-bg": "#262A33" },
  "dark":  { "primary": "#5B8DEF", "bg-primary": "#101318", "bg-card": "#181C23", "text-primary": "#F2F4F8", "sidebar-bg": "#0B0D11" }
}
```

The 5 tokens above are **required in `light` and `dark`**. A missing token keeps the interface value: add one only if needed.

## File rules

- `name`: 40 characters at most, without `{ } < >`. The identifier is derived from it (“Acme Corp” → `acme-corp`); `wilco` is reserved.
- `radius`: **a single radius, 0 to 24 px**, for the whole interface (cards, menus, windows, tabs, filters). Never write a radius elsewhere.
  From 14 px, pills stay fully round; below that they take this radius (“square” theme). Absent: 18 px.
- Colours: `#rgb`, `#rrggbb`, `#rrggbbaa`, `rgb()`, `rgba()` or `transparent`. Nothing else (no `url()`, no `var()`, no colour name).
- `sober`: `true` for wilco's sober style (thin lines without shadow, active entry as a solid block, figures and headers in `font-mono`). Optional, absent: interface style.
- `logo`: path of an image in the zip (`.svg`, `.png`, `.jpg`, `.webp`). SVG without script, event or external link.
- `logoMail`: email logo, path of a **PNG** in the zip, 200 KB at most, transparent background, about 2 times the displayed height (56 px high for 28 px): Gmail and Outlook do not display SVG. Absent: the email shows only the application name.
- `spinner`: indicator, path of a `.svg` in the zip (still image). Absent: the interface horizon, with the `spinner-*` tokens.
- `spinnerMotion`: `roll` (default), `spin` or `still`.
- `backgrounds`: page → `"shapes"` (round shapes of the wilco design, including the datacenter card bubble) or path of an image in the zip.
  Pages: `login`, `dashboard`, `health`, `tools`, `datacenters`. **Absent = no shapes** (sober theme).
- Zip: 30 files at most, only `theme.json` and images, no parent folder, 5 MB by default.

## Colour tokens, by role (light and dark separately)

| Role | Tokens |
|---|---|
| Main colour | `primary` (required), `primary-hover`, `primary-light` (soft background), `primary-dark`, `primary-text` (text on light background), `primary-fill`, `primary-fill-hover`, `on-primary` (text on `primary`) |
| Pages and cards | `bg-primary` (required), `page-bg`, `bg-secondary`, `bg-card` (required), `bg-elevated`, `bg-input`, `bg-hover` |
| Texts | `text-primary` (required), `text-secondary`, `text-muted`, `text-disabled`, `tile-number` |
| Borders | `border-color`, `border-light`, `border-subtle`, `border-focus`, `input-border`, `input-focus-ring` |
| Left menu | `sidebar-bg` (required), `sidebar-text`, `sidebar-text-active`, `sidebar-section`, `sidebar-border`, `sidebar-hover`, `sidebar-active-bg`, `sidebar-active-icon`, `sidebar-accent` |
| Tables, tabs | `table-header-bg`, `table-row-hover`, `table-border`, `tab-bar-bg`, `tab-hover-bg`, `tab-active-bg`, `tab-active-text`, `selected-bg`, `selected-text`, `tab-text`, `pill-active-bg`, `pill-active-text` (selected view) |
| Buttons | `btn-secondary-bg`, `btn-secondary-hover-bg`, `btn-secondary-border`, `btn-secondary-text`, `btn-secondary-hover-text`, `btn-secondary-on-page`, `btn-soft-primary-bg`, `btn-soft-primary-hover-bg`, `btn-press-bg`, `btn-on-page-hover-bg`, `btn-icon-bg`, `btn-icon-border` |
| Search fields, filters | `field-bg` (absent: default fields), `field-hover-bg`, `field-border`, `field-icon` |
| States | `success`, `success-bg`, `success-text`, `warning`…, `danger`…, `info`… (same background / text trio); `badge-neutral-bg`, `badge-neutral-text` |
| Sign-in and banners | `login-hero-bg`, `login-shape`, `login-shape-deep`, `login-shape-blue`, `login-hero-text`, `login-hero-muted`, `login-button-bg`, `login-button-hover-bg`, `hero-bg`, `hero-shape`, `hero-shape-deep`, `hero-text`, `hero-muted` |
| Misc | `brand-navy`, `brand-navy-2`, `brand-accent`, `brand-accent-hover`, `brand-accent-light` (brand shades), `admin-disc-bg`, `code-bg`, `code-text`, `backdrop-color` |
| Data series | `data` (usage bars, rings of the datacenter map), `dcmap-site-bg`, `dcmap-site-border`, `dcmap-ceph-bg`, `dcmap-ceph-border`, `dcmap-ceph-icon-bg`, `dcmap-ceph-icon` (Ceph banner) |
| Loading indicator | `spinner-sky`, `spinner-ground`, `spinner-marker` (sky, ground, marker) |
| Fonts | `font-sans` (text), `font-mono` (code), `font-num` (figures; absent: `font-mono`): names of font families on the computer in single quotes (`'Segoe UI', system-ui, sans-serif`), never a file: the interface hosts no font |
| Style (in light, applies to both modes) | `btn-weight` (400 to 700), `tab-radius`, `tab-bar-radius` (0 to 24px), `field-placeholder-style` (normal, italic); absent: default look |
| Shadows | `shadow-sm`, `shadow-md`, `shadow-lg`, `shadow-card`, `shadow-dialog`: `none` or a simple shadow (`0 1px 2px rgba(0,0,0,.1)`) |

## Leave alone

- Action colours (green start, red shut down, blue reboot, yellow reset): they come from `success`, `danger`, `info`, `warning`; keep them readable on `bg-card` (4.5:1 contrast for text).
- No CSS, script or font in the zip: refused. No hard-coded radius, no `border-radius`: only `radius`, `tab-radius`, `tab-bar-radius` count.
- `sidebar-text` and `sidebar-text-active` must be readable on `sidebar-bg`, in light as in dark.
- Do not rename or invent a token: an unknown token gets the whole zip refused.

## Quick way

1. Start from `wilco.zip`, change `name`, `radius`, then the 5 required tokens and `sidebar-*`.
2. Check the zip: “Browse” shows one line per check (colours, radius, logo, backgrounds) with a light and dark preview, before adding.
