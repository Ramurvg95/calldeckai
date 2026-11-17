# Proposal: menu-photo-import

## Why

Setting up the hosted pilot (2026-11-17), the owner found the menu import hard to use: a bare browser "Choose File"
control and a box to paste CSV. Most restaurants have a printed menu or photos of it, not a spreadsheet, and do not
know what CSV is. Today someone has to type the menu into a spreadsheet first.

## What Changes

- **A clearer import panel** on the Menu page: a large area to drop or choose files ("Drop photos of your menu, a PDF,
  or a spreadsheet here"), a **Take a photo** button on phones and tablets, the chosen files shown with thumbnails
  and names, and one **Read my menu** button. Pasting CSV moves under "Paste a spreadsheet instead".
- **Reading photos and PDFs with Claude:** the owner uploads up to 10 photos or one PDF of up to 10 pages. The app
  asks Claude to read them into the same rows a spreadsheet has (category, item, description, price, tags, choices),
  with a note for anything it was unsure of. The result goes through **the existing import preview** (problems by
  row, then accept into the draft). Nothing reaches callers until the owner publishes, as today.
- **The AI service is a setting:** `MenuReader:Provider` = `anthropic` (Anthropic's API, key in SSM) or `bedrock`
  (Amazon Bedrock in the account), or `none` (photo reading hidden; the spreadsheet import still works). Model
  `claude-opus-5-5` by default, configurable.
- **Limits:** per business, 30 pages a day; photos and PDFs are deleted after reading; nothing from the files is
  logged.

## Not in this change

- Excel files (`.xlsx`): still "save as CSV". Reading from a website or a delivery app's menu. Menu photos per item.
- Re-reading only part of a menu, or merging two reads automatically (the existing **Add to the draft** covers it).

## Capabilities

- **New:** `menu-photo-import`.
- **Uses:** the spreadsheet import of `restaurant-menu` (its preview and accept), unchanged.

## Impact

- Web: the Menu page's import panel. API: a menu-read job (start, upload, status). A reader that runs longer than an
  API request may (see design). AWS: a private bucket for uploads (deleted after a day at most), the reader's
  permissions, and either an Anthropic API key in SSM or Bedrock access.
- **Owner decisions outside the code:** Bedrock is not usable on the pilot account today (2026-11-17: Claude "not
  available for this account"; Haiku needs Anthropic's first-use form; Nova has a near-zero daily quota). Either the
  manager upgrades the AWS plan and submits the form, or an Anthropic API account and key are used.
- **Cost:** about $0.05–0.10 a menu page with Opus 5.5 (an image is a few thousand input tokens, a dense page a few
  thousand output tokens at $4 / $20 per million). The daily limit bounds it.
