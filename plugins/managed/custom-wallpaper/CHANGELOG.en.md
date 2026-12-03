## 0.5.0

- Apply wallpaper transparency to nested cards and controls on main pages while keeping secondary overlays opaque with their palette when secondary transparency is disabled; hide focus rings while dragging effect sliders.
- Save wallpaper settings immediately, restore confirmed values on failure, and reconcile unknown results read-only without replaying writes.
- Synchronize visible wallpaper and settings through event subscriptions, eliminating polling when hidden or unchanged.
- Add card descriptions and unify category pinning, heading toggles, and collapse animations.
- Adopt shared collapsible cards and switch lists under the Host settings expansion owner.
- Persist wallpaper settings, original images, and references via SDK document transactions with deduplication and capacity limits.
- Connect authenticated image uploads and reads to the Host settings and appearance surfaces.
- Track startup rotation through the Host native desktop session so browser tabs do not count as desktop launches.
