TransLog PWA - display resolved media GPS addresses

This patch updates only the company media details page.

Files:
  TransLogWebApp/Pages/Company/Media/Details.cshtml
  TransLogWebApp/Pages/Company/Media/Details.cshtml.cs

Behaviour:
- Displays the resolved capture-GPS address when the linked GpsFixAddress row has Status=Found.
- Displays the resolved EXIF/photo-original address when the linked GpsFixAddress row has Status=Found.
- Does not show empty placeholders when no address has been resolved.
- Does not change media upload, GPS capture, address resolution, or database schema.

Prerequisite:
The GpsFixAddress entity/table from the previously deployed media GPS address patch must already exist, including GpsAddressStatus.Found.

Apply this ZIP at the repository root on the same feature branch, then run the normal unzip/apply and build workflow. No new EF migration is required for this display-only change.
