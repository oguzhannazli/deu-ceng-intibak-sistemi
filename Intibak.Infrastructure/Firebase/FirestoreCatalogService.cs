using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Intibak.Core.Enums;
using Intibak.Core.Models;

namespace Intibak.Infrastructure.Firebase;

/// <summary>
/// Firebase Firestore REST istemcisi (Zero-PII: Yalnızca DEÜ müfredatı, üniversiteler, dış ders havuzu ve anonim kurumsal hafıza).
/// Her istek aktif komisyon hocasının JWT ID Token'ı ile yetkilendirilir ve firestore.rules tarafından doğrulanır.
/// </summary>
public sealed class FirestoreCatalogService
{
    private readonly FirebaseOptions _options;
    private readonly FirebaseAuthService _auth;
    private readonly HttpClient _http;

    public FirestoreCatalogService(
        FirebaseOptions options,
        FirebaseAuthService auth,
        HttpClient? httpClient = null)
    {
        _options = options;
        _auth = auth;
        _http = httpClient ?? new HttpClient();
    }

    public async Task<List<DeuCourse>> GetDeuCoursesAsync(CancellationToken ct = default)
    {
        var docs = await ListAllDocumentsAsync("deu_courses", ct);
        var list = new List<DeuCourse>(docs.Count);

        foreach (var fields in docs)
        {
            list.Add(new DeuCourse
            {
                Code = ReadString(fields, "code"),
                Title = ReadString(fields, "title"),
                Semester = ReadInt(fields, "semester"),
                IsCompulsory = ReadBool(fields, "isCompulsory", defaultValue: true),
                TheoryHours = ReadInt(fields, "theoryHours"),
                PracticeHours = ReadInt(fields, "practiceHours"),
                LocalCredit = ReadDouble(fields, "localCredit"),
                Ects = ReadDouble(fields, "ects"),
                IsPassFailOnly = ReadBool(fields, "isPassFailOnly"),
                Language = ReadString(fields, "language", "EN"),
                Objectives = ReadString(fields, "objectives"),
                SyllabusText = ReadString(fields, "syllabusText"),
                WeeklyTopics = ReadStringList(fields, "weeklyTopics")
            });
        }

        return list
            .OrderBy(c => c.Semester == 0 ? 99 : c.Semester)
            .ThenBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<List<ExternalCourse>> GetExternalCoursesAsync(
        string? universitySlugFilter = null,
        CancellationToken ct = default)
    {
        var docs = await ListAllDocumentsAsync("external_courses", ct);
        var list = new List<ExternalCourse>(docs.Count);

        foreach (var fields in docs)
        {
            var slug = ReadString(fields, "universitySlug");
            if (!string.IsNullOrWhiteSpace(universitySlugFilter) &&
                !slug.Equals(universitySlugFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Enum.TryParse<SyllabusSource>(ReadString(fields, "syllabusSource", "FirestoreCatalog"), true, out var src);

            list.Add(new ExternalCourse
            {
                CourseId = ReadString(fields, "courseId"),
                UniversitySlug = slug,
                UniversityName = ReadString(fields, "universityName"),
                CurriculumYear = ReadInt(fields, "curriculumYear"),
                Code = ReadString(fields, "code"),
                Title = ReadString(fields, "title"),
                TheoryHours = ReadInt(fields, "theoryHours"),
                PracticeHours = ReadInt(fields, "practiceHours"),
                LocalCredit = ReadDouble(fields, "localCredit"),
                Ects = ReadDouble(fields, "ects"),
                Language = ReadString(fields, "language", "EN"),
                Objectives = ReadString(fields, "objectives"),
                SyllabusText = ReadString(fields, "syllabusText"),
                WeeklyTopics = ReadStringList(fields, "weeklyTopics"),
                ContentHash = ReadString(fields, "contentHash"),
                SourceUrl = ReadString(fields, "sourceUrl"),
                SyllabusSource = src,
                Version = Math.Max(1, ReadInt(fields, "version", 1))
            });
        }

        return list
            .OrderBy(c => c.UniversityName, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(c => c.CurriculumYear)
            .ThenBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<List<UniversitySummary>> GetUniversitiesAsync(CancellationToken ct = default)
    {
        var docs = await ListAllDocumentsAsync("universities", ct);
        return docs.Select(f => new UniversitySummary(
            Slug: ReadString(f, "slug"),
            Name: ReadString(f, "name"),
            BolognaBaseUrl: ReadString(f, "bolognaBaseUrl"),
            AdapterType: ReadString(f, "adapterType")))
            .OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<int> CountCollectionAsync(string collectionName, CancellationToken ct = default)
    {
        var docs = await ListAllDocumentsAsync(collectionName, ct);
        return docs.Count;
    }

    public async Task<List<InstitutionalMemoryEntry>> GetInstitutionalMemoryAsync(CancellationToken ct = default)
    {
        var docs = await ListAllDocumentsAsync("institutional_memory", ct);
        var list = new List<InstitutionalMemoryEntry>(docs.Count);

        foreach (var fields in docs)
        {
            double? cov = null;
            if (fields.TryGetProperty("llmCoveragePercent", out var covEl))
            {
                if (covEl.TryGetProperty("doubleValue", out var dv)) cov = dv.GetDouble();
                else if (covEl.TryGetProperty("integerValue", out var iv) && double.TryParse(iv.GetString(), CultureInfo.InvariantCulture, out var d)) cov = d;
            }

            DateTime updatedUtc = DateTime.UtcNow;
            if (fields.TryGetProperty("updatedAt", out var tsEl) &&
                tsEl.TryGetProperty("timestampValue", out var tsVal) &&
                DateTime.TryParse(tsVal.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedTs))
            {
                updatedUtc = parsedTs;
            }

            list.Add(new InstitutionalMemoryEntry
            {
                MatchId = ReadString(fields, "matchId"),
                UniversitySlug = ReadString(fields, "universitySlug"),
                CurriculumYear = ReadInt(fields, "curriculumYear"),
                ExternalCourseCodes = ReadStringList(fields, "externalCourseCodes"),
                DeuCourseCode = ReadString(fields, "deuCourseCode"),
                Decision = ReadString(fields, "decision", "MUAF"),
                LlmCoveragePercent = cov,
                ApprovedByUid = ReadString(fields, "approvedByUid"),
                ApprovedByName = ReadString(fields, "approvedByName"),
                Notes = ReadString(fields, "notes"),
                Version = Math.Max(1, ReadInt(fields, "version", 1)),
                UpdatedAtUtc = updatedUtc
            });
        }

        return list
            .OrderByDescending(m => m.UpdatedAtUtc)
            .ThenBy(m => m.UniversitySlug, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Onaylanan ANONİM eşleşme kararını Firestore 'institutional_memory' koleksiyonuna kaydeder.
    /// Optimistic Concurrency (version == 1 create, version + 1 update) ve Zero-PII hasOnly kurallarına %100 uyar.
    /// </summary>
    public async Task<InstitutionalMemoryEntry> SaveInstitutionalMemoryAsync(
        string universityNameOrSlug,
        int curriculumYear,
        IEnumerable<string> externalCourseCodes,
        string deuCourseCode,
        string decision,
        double? llmCoveragePercent,
        string? notes,
        CancellationToken ct = default)
    {
        var instructor = _auth.CurrentInstructor
            ?? throw new InvalidOperationException("Kurumsal hafızaya yazmak için giriş yapılmalıdır.");
        var token = await _auth.GetValidIdTokenAsync(ct);

        string slug = InstitutionalMemoryEntry.CreateUniversitySlug(universityNameOrSlug);
        int safeYear = Math.Clamp(curriculumYear, 2000, 2100);
        var sortedCodes = externalCourseCodes
            .Select(InstitutionalMemoryEntry.NormalizeCode)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();

        if (sortedCodes.Count == 0)
            throw new InvalidOperationException("En az bir dış ders kodu gereklidir.");

        string matchId = InstitutionalMemoryEntry.BuildDeterministicMatchId(slug, safeYear, sortedCodes, deuCourseCode);
        string url = $"{_options.FirestoreDocumentsBaseUrl}/institutional_memory/{Uri.EscapeDataString(matchId)}";

        // Mevcut kaydı kontrol et -> varsa Optimistic Concurrency gereği version = existing + 1!
        int nextVersion = 1;
        using (var getReq = new HttpRequestMessage(HttpMethod.Get, url))
        {
            getReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var getResp = await _http.SendAsync(getReq, ct);
            if (getResp.IsSuccessStatusCode)
            {
                var existingJson = await getResp.Content.ReadAsStringAsync(ct);
                using var existingDoc = JsonDocument.Parse(existingJson);
                if (existingDoc.RootElement.TryGetProperty("fields", out var existingFields))
                {
                    int curVer = ReadInt(existingFields, "version", 1);
                    nextVersion = curVer + 1;
                }
            }
        }

        string normalizedDecision = decision.Equals("RED", StringComparison.OrdinalIgnoreCase) ? "RED" : "MUAF";
        string safeNotes = (notes ?? string.Empty).Trim();
        if (safeNotes.Length > 2000) safeNotes = safeNotes[..2000];

        string approvedByName = instructor.DisplayLabel;
        if (approvedByName.Length > 120) approvedByName = approvedByName[..120];

        DateTime nowUtc = DateTime.UtcNow;
        var fields = new Dictionary<string, object>
        {
            ["matchId"] = StrVal(matchId),
            ["universitySlug"] = StrVal(slug),
            ["curriculumYear"] = IntVal(safeYear),
            ["externalCourseCodes"] = StrArrayVal(sortedCodes),
            ["deuCourseCode"] = StrVal(deuCourseCode.Trim()),
            ["decision"] = StrVal(normalizedDecision),
            ["approvedByUid"] = StrVal(instructor.Uid),
            ["approvedByName"] = StrVal(approvedByName),
            ["notes"] = StrVal(safeNotes),
            ["version"] = IntVal(nextVersion),
            ["updatedAt"] = TimestampVal(nowUtc)
        };

        if (llmCoveragePercent.HasValue)
            fields["llmCoveragePercent"] = DoubleVal(Math.Clamp(Math.Round(llmCoveragePercent.Value, 1), 0.0, 100.0));

        await PatchDocumentAsync(url, fields, token, ct);

        return new InstitutionalMemoryEntry
        {
            MatchId = matchId,
            UniversitySlug = slug,
            CurriculumYear = safeYear,
            ExternalCourseCodes = sortedCodes,
            DeuCourseCode = deuCourseCode.Trim(),
            Decision = normalizedDecision,
            LlmCoveragePercent = llmCoveragePercent,
            ApprovedByUid = instructor.Uid,
            ApprovedByName = approvedByName,
            Notes = safeNotes,
            Version = nextVersion,
            UpdatedAtUtc = nowUtc
        };
    }

    public async Task DeleteInstitutionalMemoryAsync(string matchId, CancellationToken ct = default)
    {
        var token = await _auth.GetValidIdTokenAsync(ct);
        string url = $"{_options.FirestoreDocumentsBaseUrl}/institutional_memory/{Uri.EscapeDataString(matchId)}";
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Kurumsal hafıza silme hatası (yalnızca admin silebilir) ({(int)resp.StatusCode}): {body}");
        }
    }

    public async Task UpsertDeuCourseAsync(DeuCourse course, CancellationToken ct = default)
    {
        var instructor = _auth.CurrentInstructor
            ?? throw new InvalidOperationException("Yazma işlemi için giriş yapılmalıdır.");
        var token = await _auth.GetValidIdTokenAsync(ct);

        string docId = NormalizeDocId(course.Code);
        var url = $"{_options.FirestoreDocumentsBaseUrl}/deu_courses/{Uri.EscapeDataString(docId)}";

        var fields = new Dictionary<string, object>
        {
            ["code"] = StrVal(course.Code),
            ["title"] = StrVal(course.Title),
            ["semester"] = IntVal(course.Semester),
            ["isCompulsory"] = BoolVal(course.IsCompulsory),
            ["theoryHours"] = IntVal(course.TheoryHours),
            ["practiceHours"] = IntVal(course.PracticeHours),
            ["localCredit"] = DoubleVal(course.LocalCredit),
            ["ects"] = DoubleVal(course.Ects),
            ["isPassFailOnly"] = BoolVal(course.IsPassFailOnly),
            ["language"] = StrVal(course.Language),
            ["objectives"] = StrVal(course.Objectives),
            ["syllabusText"] = StrVal(course.SyllabusText),
            ["weeklyTopics"] = StrArrayVal(course.WeeklyTopics),
            ["updatedAt"] = TimestampVal(DateTime.UtcNow),
            ["updatedByUid"] = StrVal(instructor.Uid)
        };

        await PatchDocumentAsync(url, fields, token, ct);
    }

    private async Task<List<JsonElement>> ListAllDocumentsAsync(string collectionName, CancellationToken ct)
    {
        var token = await _auth.GetValidIdTokenAsync(ct);
        var results = new List<JsonElement>();
        string? pageToken = null;

        do
        {
            var url = $"{_options.FirestoreDocumentsBaseUrl}/{collectionName}?pageSize=300";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Firestore '{collectionName}' okuma hatası ({(int)resp.StatusCode}): {body}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("documents", out var docsEl))
            {
                foreach (var item in docsEl.EnumerateArray())
                {
                    if (item.TryGetProperty("fields", out var fieldsEl))
                        results.Add(fieldsEl.Clone());
                }
            }

            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var nextEl)
                ? nextEl.GetString()
                : null;
        }
        while (!string.IsNullOrEmpty(pageToken));

        return results;
    }

    private async Task PatchDocumentAsync(string url, Dictionary<string, object> fields, string token, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new { fields });
        using var req = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Firestore yazma hatası ({(int)resp.StatusCode}): {body}");
        }
    }

    private static string NormalizeDocId(string raw)
        => string.Concat(raw.Where(c => !char.IsWhiteSpace(c))).ToUpper(CultureInfo.InvariantCulture);

    private static string ReadString(JsonElement fields, string key, string fallback = "")
        => fields.TryGetProperty(key, out var el) && el.TryGetProperty("stringValue", out var v)
            ? v.GetString() ?? fallback
            : fallback;

    private static int ReadInt(JsonElement fields, string key, int fallback = 0)
    {
        if (!fields.TryGetProperty(key, out var el)) return fallback;
        if (el.TryGetProperty("integerValue", out var iv) && int.TryParse(iv.GetString(), out var i)) return i;
        if (el.TryGetProperty("doubleValue", out var dv)) return (int)Math.Round(dv.GetDouble());
        return fallback;
    }

    private static double ReadDouble(JsonElement fields, string key, double fallback = 0.0)
    {
        if (!fields.TryGetProperty(key, out var el)) return fallback;
        if (el.TryGetProperty("doubleValue", out var dv)) return dv.GetDouble();
        if (el.TryGetProperty("integerValue", out var iv) && double.TryParse(iv.GetString(), CultureInfo.InvariantCulture, out var d)) return d;
        return fallback;
    }

    private static bool ReadBool(JsonElement fields, string key, bool defaultValue = false)
        => fields.TryGetProperty(key, out var el) && el.TryGetProperty("booleanValue", out var bv)
            ? bv.GetBoolean()
            : defaultValue;

    private static List<string> ReadStringList(JsonElement fields, string key)
    {
        var list = new List<string>();
        if (!fields.TryGetProperty(key, out var el) ||
            !el.TryGetProperty("arrayValue", out var arr) ||
            !arr.TryGetProperty("values", out var vals))
            return list;

        foreach (var item in vals.EnumerateArray())
        {
            if (item.TryGetProperty("stringValue", out var sv) && sv.GetString() is { } s)
                list.Add(s);
        }
        return list;
    }

    private static object StrVal(string value) => new { stringValue = value ?? string.Empty };
    private static object IntVal(int value) => new { integerValue = value.ToString(CultureInfo.InvariantCulture) };
    private static object DoubleVal(double value) => new { doubleValue = value };
    private static object BoolVal(bool value) => new { booleanValue = value };
    private static object TimestampVal(DateTime utc) => new { timestampValue = utc.ToString("O", CultureInfo.InvariantCulture) };
    private static object StrArrayVal(IEnumerable<string> items) => new
    {
        arrayValue = new { values = items.Select(s => new { stringValue = s }).ToArray() }
    };
}

public sealed record UniversitySummary(string Slug, string Name, string BolognaBaseUrl, string AdapterType);
