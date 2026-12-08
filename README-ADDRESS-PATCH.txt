TransLog PWA – media GPS address resolution patch

Apply this ZIP to a NEW Git branch, at the repository root. The ZIP paths are relative to the repository root; extract/overwrite while preserving folders.

What it changes:
- Adds TransLogWebApp/Data/AddressEntities.cs
- Adds TransLogWebApp/Places/* address resolver, provider lookups, cache and background worker
- Updates AppDbContext, Program.cs and appsettings.json
- Resolves only GpsSource.Capture and GpsSource.Exif fixes linked to Media. Poll fixes are deliberately excluded.
- Upload remains synchronous only for saving media/GPS; reverse geocoding happens in the background.
- Address lookup order: KnownPlaces within 50m and 183 days, TransLog Geo, Nominatim, Geoapify.
- Failed lookups retry after 5m, 30m, 2h, 12h, up to 5 attempts. NothingHere is a terminal result.

After applying:
1. Build the branch.
2. Run the existing GitHub Actions “Add migration” workflow on THIS branch, migration name: AddMediaGpsAddresses.
3. Confirm the generated migration adds GpsFixAddresses and KnownPlaces.
4. Build again, then deploy using your normal workflow.

Configuration:
- Address:GeoKey should be supplied as a production secret/config value (same credential used by TransLog Geo).
- Address:GeoapifyKey is optional.
- Nominatim is enabled by default and is rate-limited to one request per ~1.1 seconds.

Important design note:
GpsFix remains an immutable record of the coordinates. GpsFixAddress stores derived address state separately. KnownPlaces is global cache data and contains no company/driver identity.

This patch does not add UI display yet; it establishes storage and background resolution. Media detail/listing pages can read Media.CaptureGpsFixId / ExifGpsFixId -> GpsFixAddress in a later UI change.
