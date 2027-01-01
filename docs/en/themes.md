# Themes {#themes}

A theme dresses the whole interface: light and dark colours, corners, page backgrounds, logo and fonts. Everyone chooses their own in My account. An administrator sets the one of the sign-in page and the emails, and can add a theme in the colours of your organisation.

## At a glance {#en-resume}

- **[Choose your theme](#choisir-son-theme)**: change the colours for you only, in light or dark.
- **[Manage the themes](#theme-par-defaut-et-themes-ajoutes)**: set the default one, add, replace or delete some.
- **[Create a theme](#le-zip-d-un-theme)**: prepare a .zip with your colours, your logo and your fonts.

## Steps {#etapes}

The first two steps are for everyone. The next two require an administrator.

1. Open **My account**, **Appearance** block: click a theme to see its preview, light and dark.

   ![Choose your theme](../images/themes-1-en.png)

2. To switch between light and dark, click the sun and moon switch, top right.

   ![Light or dark](../images/themes-2-en.png)

3. Administrator: open *Administration › Settings › Interface*, then choose the **Default theme** of the sign-in page and the emails.

   ![Default theme](../images/themes-3-en.png)

4. For a new theme, click **Browse**, choose its **.zip**: the window shows the preview, then click **Add**.

   ![Add a theme](../images/themes-4-en.png)

## Good to know {#bon-a-savoir}

- Your choice is for you only, on all your devices. An added theme is offered to everyone.
- **wilco** is the base theme: navy sidebar, orange accent, square corners and sober style.
- Deleting a theme sends those who chose it back to the default theme.

## Choosing your theme {#choisir-son-theme}

You choose it in [My account](compte.md) › **Appearance**, and the page changes without reloading. As long as you have chosen nothing, you see the **default theme**.

The switch at the top of the page goes from light to dark and keeps the chosen theme ([Navigation](navigation.md#theme)).

## Default theme and added themes {#theme-par-defaut-et-themes-ajoutes}

Administrators manage the themes of the whole installation in [Settings](parametres.md#interface) › Interface › **Appearance**.

- **Default theme** applies to the sign-in page, to emails (in light colours) and to those who have not chosen their own.
- Each theme has its row, with its preview, its origin and the people who chose it. **Download** gives its .zip.
- **Replace** updates an added theme, and those who chose it keep it.
- **Delete** removes an added theme. The default theme cannot be deleted.
- **Add a theme** checks the .zip before anything is added. The window shows what it contains, or the first error.
- A .zip weighs 5 MB at most by default ([Settings](parametres.md#securite) › Security).
- The .zip files shipped with {app}, in its `themes/` folder, are taken at each start and refreshed when they change.
- Each addition, replacement or deletion is written to the [audit log](taches-audit.md).

## A theme's .zip {#le-zip-d-un-theme}

This section is for the person who creates a theme: what the .zip contains, each field of its `theme.json`, and what gets it refused. Start from `wilco.zip`, or from the .zip of an existing theme (**Download**). The full guide, written for an AI, is `themes/GUIDE-IA.md`.

The .zip contains a `theme.json` at the root, images and fonts. Nothing else is allowed: a script, a page or a CSS sheet gets it refused.

```json
{
  "name": "Acme",
  "radius": 8,
  "light": { "primary": "#2F6FED", "bg-primary": "#F4F6FA", "bg-card": "#FFFFFF", "text-primary": "#1B2330", "sidebar-bg": "#262A33" },
  "dark": { "primary": "#5B8DEF", "bg-primary": "#101318", "bg-card": "#181C23", "text-primary": "#F2F4F8", "sidebar-bg": "#0B0D11" },
  "logo": "logo.svg",
  "backgrounds": { "login": "shapes", "dashboard": "shapes" }
}
```

### The fields {#champs}

Only `name`, `light` and `dark` are required.

| Field | What it sets |
|---|---|
| `name` | Name of the theme, 40 characters at most, without `{ } < >`. It gives a unique identifier (“Acme Corp” → `acme-corp`). `wilco` is reserved. |
| `light`, `dark` | Colours of each mode, through [tokens](#jetons). |
| `radius` | A single corner radius for the whole interface, from 0 to 24 px. |
| `sober` | `true` for the sober style: thin lines, no shadow. |
| `logo` | Small logo of the sidebar and the sign-in page: `.svg`, `.png`, `.jpg` or `.webp`. |
| `logoMail` | Logo of the emails: a **PNG** of 200 KB at most. |
| `spinner` | Loading indicator: an `.svg`, in place of {app}'s artificial horizon. |
| `spinnerMotion` | Motion of the indicator: `roll` (it swings, then settles; default), `spin` (it turns) or `still`. |
| `backgrounds` | Background of the `login`, `dashboard`, `health`, `tools` and `datacenters` pages: `shapes` (round shapes) or an image of the .zip. A missing page keeps a plain banner. The sign-in page keeps its drawing, unless it has an image. |
| `typography`, `fonts` | [Fonts](#polices) of the theme. |

The “Appearance: loading indicator motion” setting overrides `spinnerMotion`, unless it is on “Follow the theme”. A system set to reduced motion always keeps the indicator still.

### The tokens {#jetons}

A token is a colour or a style of the interface. A missing token keeps the interface value, but an unknown token gets the .zip refused.

- **Required in each mode**: `primary` (main colour), `bg-primary`, `bg-card`, `text-primary` and `sidebar-bg`.
- **Colours**: write them as `#hex`, `rgb()`, `rgba()` or `transparent`. The shadows (`shadow-sm`, `shadow-md`, `shadow-lg`, `shadow-card`, `shadow-dialog`) also accept `none`.
- **Style**, in `light`:
  - `btn-weight` sets the weight of the buttons, from 400 to 700;
  - `tab-radius` and `tab-bar-radius` set the corners of the tabs, from 0 to 24px;
  - `field-placeholder-style` is normal or italic.
- **Horizon**: `spinner-sky`, `spinner-ground` and `spinner-marker` colour the sky, the ground and the marker. Without them, {app} takes them from the theme's colours.

`field-bg`, `btn-icon-bg`, `pill-active-bg`, `font-num` and the other tokens are in `themes/GUIDE-IA.md`.

### The fonts {#polices}

Without `typography`, the interface keeps its fonts.

- `typography` chooses the families: `body` for the text, `title` for the headings and `mono` for fixed width. Write a list, such as `'Exemple Sans', system-ui, sans-serif`. Without `title`, the headings follow the text.
- A `font-sans` or `font-mono` token in `light` or `dark` takes precedence.
- `fonts` declares each font of the .zip, one entry per weight and per style: `{ "family": "Exemple Sans", "file": "fonts/exemple-400.woff2", "weight": 400, "style": "normal", "unicodeRange": "U+0000-00FF" }`.
  - `weight` goes from 100 to 900 by hundreds, `style` is `normal` or `italic`, and `unicodeRange` is optional.
  - The files are `.woff2` (advised), `.woff`, `.ttf` or `.otf`. Their name only has letters, digits and `. _ - /`.
- You can include the licence of the fonts in a `.txt`. It stays in the .zip and is never served.
- **Client portal**: it takes the fonts of the default theme, up to 24 fonts, 512 KB each and 2 MB in all. A refused font is replaced by the fallback one.
- **Emails**: they keep the system fonts.

### What gets a .zip refused {#controles}

- The .zip or one of its files is too heavy, or it contains more than 30 files.
- A path goes up the folders.
- An image or a font is not of the announced type: {app} reads its header.
- A family declared in `fonts` contains a quote or CSS punctuation.
- An SVG contains a script, an event, a foreign object or an external link, even a `javascript:` link written as XML entities (`&#106;…`).
