# Tasks

## 1. Build

- [x] 1.1 Menu model: category choice groups, the dish opt-out, the merged view for calls; validator, cleaning,
  publish changes; the two call reads. Verify: unit tests (merge, override, opt-out, old menus, validation);
  integration tests (biryani asks, dessert does not, kitchen email); break proofs.
  Done: 8 unit tests (merge order, opt-out, override, old menus, JSON, validation x3); 3 integration tests (asks for
  biryani not dessert or opted-out korma; choice on the order and kitchen email; the prompt listing). Break proofs
  5/5 (calls ignore category, prompt ignores it, opt-out ignored, own group does not win, category groups unchecked).
- [x] 1.2 Menu editor: category choices and the dish opt-out. Verify: web tests, accessibility test; break proof.
  Done: the category section with "Add spice level", the dish opt-out, the live view line; 2 web tests. Break
  proof: opt-out not saved (1 failed).
- [x] 1.3 Prompt: ask once, offer the earlier answer, use what was said. Verify: prompt test; the full gates.
  Done: the ask-once rule with a prompt test; break proof (1 failed). Gates: 1,852 .NET tests, 0 warnings; web lint,
  272 tests (2 workers), build and secret scan. Docs: restaurant-menu.

## 2. Deploy and set up

- [ ] 2.1 **AWS (owner-approved):** deploy. **Owner:** set Spice level on Hyderabad House's categories. Verify: a test
  call asks the spice level for a biryani, offers it again for a second dish, and not for a dessert.
  Progress 2026-11-30: deployed (owner-approved, with pickup-change; the dashboard bundle has "Add spice level").
  Remaining: the owner sets the categories; the test call.
