using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Capture;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

public class DocumentModel(AppDbContext db, MediaStorage storage) : PageModel
{
    public long AnalysisId { get; private set; }
    public long MediaId { get; private set; }
    public string? ImageContentType { get; private set; }
    public bool HasImage { get; private set; }
    public List<DocumentDisplay> Documents { get; private set; } = [];

    public sealed class DocumentDisplay
    {
        public required Document Document { get; init; }
        public required string TypeName { get; init; }
        public required List<(string Name, string Value)> Fields { get; init; }
    }

    public async Task<IActionResult> OnGetAsync(long analysisId, CancellationToken ct)
    {
        AnalysisId = analysisId;
        var analysis = await db.MediaAnalyses.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == analysisId, ct);
        if (analysis is null) return NotFound();

        var media = await db.Media.AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == analysis.MediaId && m.CompanyId == analysis.CompanyId, ct);
        if (media is null) return NotFound();
        MediaId = media.Id;
        HasImage = media.Kind == MediaKind.Photo && IsSafeImage(media.FilePath, media.ContentType);
        ImageContentType = HasImage ? media.ContentType : null;

        var docs = await db.Documents.AsNoTracking().Include(d => d.Lines)
            .Where(d => d.MediaAnalysisId == analysisId && d.MediaId == media.Id && d.CompanyId == analysis.CompanyId)
            .OrderBy(d => d.DocIndex)
            .ToListAsync(ct);
        if (docs.Count == 0) return NotFound();

        foreach (var doc in docs)
        {
            var type = doc.DocumentTypeId is int typeId
                ? await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == typeId, ct)
                : null;

            string? definition = null;
            if (type is not null && type.Version == doc.DefinitionVersion)
                definition = type.Definition;
            else if (doc.DocumentTypeId is int historicalTypeId)
                definition = await db.DocumentTypeHistories.AsNoTracking()
                    .Where(h => h.DocumentTypeId == historicalTypeId && h.Version == doc.DefinitionVersion)
                    .Select(h => h.Definition)
                    .FirstOrDefaultAsync(ct);

            var parsed = definition is null ? null : DocTypeDefinitions.Parse(definition, out _);
            var fields = new List<(string Name, string Value)>();
            foreach (var field in parsed?.Fields ?? [])
            {
                if (DocumentSlots.Show(DocumentSlots.Get(doc, field.Slot)) is string value)
                    fields.Add((field.Name, value));
            }

            Documents.Add(new DocumentDisplay
            {
                Document = doc,
                TypeName = type?.Name ?? parsed?.Name ?? doc.DocType,
                Fields = fields,
            });
        }

        return Page();
    }

    public async Task<IActionResult> OnGetImageAsync(long analysisId, CancellationToken ct)
    {
        var media = await (from a in db.MediaAnalyses.AsNoTracking()
                           join m in db.Media.AsNoTracking() on a.MediaId equals m.Id
                           where a.Id == analysisId && a.CompanyId == m.CompanyId && m.Kind == MediaKind.Photo
                           select m).FirstOrDefaultAsync(ct);
        if (media is null || !IsSafeImage(media.FilePath, media.ContentType)) return NotFound();

        // Only expose an image when this analysis actually has a persisted document row.
        var hasDocument = await db.Documents.AsNoTracking().AnyAsync(d =>
            d.MediaAnalysisId == analysisId && d.MediaId == media.Id && d.CompanyId == media.CompanyId, ct);
        if (!hasDocument) return NotFound();

        var path = storage.FullPath(media.FilePath!);
        if (!System.IO.File.Exists(path)) return NotFound();
        Response.Headers.CacheControl = "private, max-age=300";
        return PhysicalFile(path, media.ContentType);
    }

    private static bool IsSafeImage(string? relativePath, string? contentType)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)) return false;
        if (relativePath.Replace('\\', '/').Split('/').Any(part => part is ".." or ".")) return false;
        return contentType is "image/jpeg" or "image/png" or "image/webp" or "image/gif";
    }
}
