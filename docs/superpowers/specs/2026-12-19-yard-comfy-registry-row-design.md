# Yard tile: Comfy registry row (accepted version + the last four results)

Short design, 2026-12-19. Issue #481. Approved by the user on 2026-12-19.

## Intent

A version of a ComfyUI pack is not live when its upload succeeds: the Comfy registry reviews it first, and users get an older one
until then. For a .NET app the tile shows the installed stable build (#452). For a pack it shows the same kind of thing: the version
users get now, without asking the registry by hand.

## What the user decided

- The tile shows the **latest version the registry accepted**, as the .NET apps' tiles show the latest stable build.
- On hover: the **last four results**, newest first, in the words pending, rejected, accepted.

## Approaches

- **A row in the stable build's place, the accepted version in front** (picked): answers "what do users get now?" at a glance.
- A pill beside the issue and pull request pills with the newest version in front (how #481 was first written): it cannot show both
  the accepted and the newest version clearly. The issue is rewritten to match this design.
- Reusing the stable row's types: they are tied to git comparisons and to Run and Build. The look is shared, the types are not.

## Behaviour (Claude's proposals, approved with this doc)

- **Which tiles**: a line whose checkout has a `pyproject.toml` at its top with a `[tool.comfy]` section and a plain `name` under
  `[project]`. Nothing to set up. A pack the registry does not know (`200` with `[]`) gets no row. Several checkouts of one pack on a
  tile give one row.
- **Row**: `Registry 1.14.0`, with the folder's name before it where a tile has several packs; `Registry: no accepted version` when
  none was accepted yet. The separator above is shared with the stable rows.
- **Pill at the right**: where the newest version stands. `accepted` (green) when the newest is the accepted one, else
  `1.17.0 pending` (grey) or `1.17.0 rejected` (red). A click opens `https://registry.comfy.org/nodes/<name>`.
- **Hover**: one line per result, at most four; a rejected one with the registry's reason in brackets. One more line,
  `1.18.0 is not on the registry yet`, when the checkout's own version is higher than every version on the registry.
- **Words**: `NodeVersionStatusActive` accepted, `...Pending` pending, `...Flagged` rejected; `...Deleted` is left out; any other
  is grey and named as the registry names it, without the prefix and in lower case.
- **Newest** is by upload time (`createdAt`). The registry's own `latest_version` is not used: it named a rejected version on the day
  of this design.
- **Reads**: `GET https://api.comfy.org/nodes/<name>/versions?include_status_reason=true`, public, no sign-in. Every ten minutes, when
  the Yard's refresh button is pressed, and once as soon as a pack is first seen. Each pack once per round. A failed read keeps the
  last result; a result that did not change keeps its instance, so an open tooltip stays.
- Only the standard library: `HttpClient`, and a small line reader for the few TOML lines. No new package.

## Out of scope

Notifications, sounds, Raven; publishing or changing anything on the registry; packs outside a Yard folder.
