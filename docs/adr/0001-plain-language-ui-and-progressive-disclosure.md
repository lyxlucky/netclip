---
status: accepted
---

# Plain-Language UI and Progressive Disclosure

NetClip's implementation uses low-level Windows, networking, cryptography, and storage technologies that previously leaked directly into primary UI labels, badges, error banners, and documentation, creating unnecessary cognitive load for everyday users. We decided to position NetClip primarily for everyday productivity users while still accommodating power users: all primary UI surfaces and user-facing errors must use plain, canonical language (defined in `CONTEXT.md`), technical details and raw error codes belong exclusively in local logs and exported diagnostic bundles, and low-frequency technical knobs are tucked behind per-tab collapsible "Advanced Settings" sections or secondary "Developer Tools" menus.

## Considered Options

- **Copy-only rewrite**: Leaves technical clutter (SHA-256 hashes, 32-bit RGBA, Hex/Formats tabs, TCP ports, log levels) permanently occupying primary screens.
- **Global "Developer Mode" toggle**: Hides capabilities behind a hidden switch users must discover and fragments UI testing across two full layout trees.
- **Feature deletion**: Permanently removes working capabilities that power users rely on.

## Consequences

- Future features and bug fixes must map internal error codes, socket/HTTP errors, and raw exception messages into plain-language cause + next-step guidance at the UI boundary, logging technical details instead of displaying them.
- New technical settings must default to collapsed "Advanced Settings" within their owning settings tab and remain discoverable via settings search (which auto-expands the target section).
- Automated guard tests should enforce terminology boundaries so protocol names, Win32 identifiers, and raw error codes do not silently regress into user-facing strings.
