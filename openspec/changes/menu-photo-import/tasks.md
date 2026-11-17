# Tasks

Each task leaves `dotnet build` (0 warnings), `dotnet test` and the web gate green. Each behaviour's test is shown to
fail with the code broken on purpose, then restored. Real AI calls only in 4.x, with the owner's approval (they cost
money). Nothing in AWS before 4.2.

## 1. The panel

- [x] 1.1 Replace the import panel (R8) for spreadsheets first: the drop-or-choose area, the camera button on touch
  devices, the file list with Remove, "Paste a spreadsheet instead", and the existing check and accept. Photo and PDF
  entries are shown only when the API says reading is on. Verify: Vitest tests (choosing, dropping, removing, a CSV
  checked and accepted as before, photo entries hidden when off); the accessibility test; break proofs.

  - *2026-11-17, done:* the drop-or-choose area (an upload icon, "Choose your menu file / or drag and drop it here",
    a focus ring), the chosen file shown with its size and **Remove**, "Paste a spreadsheet instead" as a fold-out,
    and plain words for files that cannot be read yet: photos and PDFs ("send them to the person who set up your
    account"), Excel ("Save as, CSV") and anything else. No camera button and no photo entries: there is no reader
    yet (2.x). Vitest: the existing import test on the new labels, a dropped CSV checked and removed, and jpg / pdf /
    xlsx / txt each explained with nothing sent (34 menu and accessibility tests pass). Break proofs, each caught:
    the drop ignored, Remove doing nothing, every file read as CSV, Excel called "other", the file name not shown.
    Web gate: tsc, lint and build clean. The full suite failed 2 tests once (not captured) and passed 263 of 263 on
    the 6 runs after it.

**Paused 2026-11-17 (owner):** a menu is uploaded once per restaurant and edited by hand after, so photo menus are
converted for the owner during onboarding for now (Hyderabad House: from its menu PDF, 161 items). Tasks 2.1–4.2 wait
until many restaurants are onboarded or owners should do it themselves; the AI-route question for the manager is
then the first step.

## 2. Reading

- [ ] 2.1 Add the reader (R5): `IMenuReader` with the prompt, the output schema, and the rows-to-CSV conversion with
  `unsure` as row problems; the Anthropic implementation (C# SDK, pinned ≥ 2 weeks old) for both the Anthropic API
  and Bedrock (Mantle); a fake. Verify: unit tests on recorded responses (no network): rows and choices to CSV, unsure
  rows blocked in the preview, `notMenu`, a refusal, `max_tokens`, oversized fields cut; break proofs.
- [ ] 2.2 Add read jobs (R1, R2, R3, R6, R7): the read store, the daily limit, the file store (S3 / local folder), the
  endpoints (create, upload, start, status), owners only, tenant isolation, files deleted after reading, the local
  dispatcher, `photoReading` in `GET /api/menu`. Verify: integration tests: a read end to end with the fake reader,
  another tenant's read not found, staff refused, the 31st page refused before any AI call, files gone after done and
  after failed, a file over 4.5 MB refused, `none` hides reading; logs without content; break proofs.
- [ ] 2.3 Add the AWS parts (R2, R3, R7): the uploads bucket (private, encrypted, 1-day lifecycle), the reader
  function (5 min, reserved 2), the async invoke permission, least-privilege access (S3 prefix; SSM key path or the
  one Bedrock model), the settings. Verify: template tests for each; `cdk synth` offline.

## 3. The photo flow in the browser

- [ ] 3.1 Photos and PDFs in the panel (R4, R8): shrink photos, upload with progress, start, poll, then the result in
  the paste box and the preview. Errors (too big, too many, limit reached, not a menu, failed page) are shown plainly.
  Verify: Vitest tests with a fake API and fake timers; the accessibility test; break proofs.

## 4. Real runs

- [ ] 4.1 **Owner:** choose the AI route (Anthropic API key, or the AWS upgrade plus Anthropic's form for Bedrock).
  Locally, read two real menus (photos and a PDF) for real. Verify, recorded here: rows right / wrong / unsure per
  page, seconds per page, tokens and cost per page, and whether effort `low` holds the same accuracy.
- [ ] 4.2 **AWS (owner-approved):** deploy, set the provider and secret, and read a real menu on the pilot. Verify,
  recorded here: the same figures, files gone from the bucket after the read, and the draft unchanged until accepted.
