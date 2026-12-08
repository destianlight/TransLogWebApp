TransLog PWA – consolidated media GPS address administration patch

Apply this ZIP on your existing feature branch at the repository root. Paths are relative to the repository root. It intentionally contains no .github workflow files.

Included:
- Database-backed Address Resolution settings on SysAdmin > System > Settings.
- Editable TransLog Geo base URL, TransLog Geo API key, Geoapify API key, and Nominatim switch.
- API keys encrypted with ASP.NET Core Data Protection before being stored in SystemSettings. Keys are masked; blank fields retain existing keys; explicit checkboxes remove keys.
- Settings take effect immediately and are reloaded from the database at application startup.
- SysAdmin > System > Addresses page with service status, known-address / waiting / failed counts, coordinate testing against each reverse-geocoding provider, nearby POI testing, and retry of failed records.
- SysAdmin > System > Addresses > Last 100 lookups audit page. Background attempts are logged; the database retains a rolling maximum of approximately 1,000 entries.
- Address lookup remains asynchronous and applies only to media Capture and EXIF GPS fixes. Poll tracking fixes are not reverse-geocoded.
- Company > Media > Details displays resolved Capture and EXIF addresses (the supplied source already includes this display; the files are included to keep the feature set together).

After applying:
1. Run Apply ZIP.
2. Run Build.
3. Run Add migration with name: AddAddressLookupLogs
4. Confirm the migration creates AddressLookupLogs.
5. Run Build again, then deploy.

The existing AddMediaGpsAddresses migration must already be present and applied. This patch does not recreate that migration.

Security/deployment:
- No geocoding API keys are required in GitHub Actions secrets.
- ASP.NET Core Data Protection keys must remain persisted across deployments (the existing App_Data/keys setup is relied upon). If those keys are lost, previously encrypted address API keys cannot be decrypted and must be re-entered in System Settings.
- TransLog Geo URL is a base URL, e.g. https://trans-log-geo.duckdns.org; the application appends /reverse and /nearby.

Build note: the working environment used to prepare this patch does not have the .NET SDK installed, so a local dotnet build could not be run. Use the repository's GitHub Build workflow before generating the migration or deploying.
