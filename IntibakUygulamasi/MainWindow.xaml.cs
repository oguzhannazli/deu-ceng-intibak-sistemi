using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Intibak.Core.Enums;
using Intibak.Core.Models;
using Intibak.Infrastructure.Firebase;
using Microsoft.Win32;

namespace IntibakUygulamasi;

public partial class MainWindow : Window
{
    private List<DeuCourse> _allDeuCourses = [];
    private List<ExternalCourse> _allExtCourses = [];
    private List<UniversitySummary> _universities = [];
    private List<InstitutionalMemoryEntry> _allMemoryEntries = [];
    private ObservableCollection<TranscriptCourse> _currentTranscriptCourses = [];

    private AdaptationSession? _activeSession;

    // Her transkript dersi için son değerlendirme sonuçları (sol/sağ listeden tek tıkla anında özet açmak için!)
    private readonly Dictionary<Guid, IReadOnlyList<CandidateRecommendation>> _courseAnalysisCache = [];
    private readonly Dictionary<Guid, ReviewFlagState> _courseReviewFlags = [];
    private readonly Dictionary<Guid, double> _courseBestScoreCache = [];
    private bool _isBatchEvaluating;

    public MainWindow()
    {
        InitializeComponent();
        dgParsedTranscript.ItemsSource = _currentTranscriptCourses;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var instructor = AppServices.Auth.CurrentInstructor;
        if (instructor is null)
        {
            MessageBox.Show("Aktif oturum bulunamadı. Giriş ekranına yönlendiriliyorsunuz.", "Oturum Hatası");
            ReturnToLogin();
            return;
        }

        lblOgretmenBilgi.Text = instructor.DisplayLabel;
        lblOnnxDurum.Text = AppServices.OnnxEngine.AreModelsAvailable
            ? "● Analiz Motoru Hazır"
            : "● Analiz Modeli Eksik";
        lblOnnxDurum.Foreground = new SolidColorBrush(AppServices.OnnxEngine.AreModelsAvailable
            ? Color.FromRgb(147, 197, 253)
            : Color.FromRgb(251, 191, 36));

        chkUseGemini.IsChecked = AppServices.Gemini.IsConfigured;
        HighlightNavButton(btnNavDashboard);
        await LoadFirestoreDataAsync();
    }

    private async Task LoadFirestoreDataAsync()
    {
        lblFirebaseDurum.Text = "● Veriler güncelleniyor...";
        lblFirebaseDurum.Foreground = new SolidColorBrush(Color.FromRgb(250, 204, 21));

        try
        {
            var deuTask = AppServices.Catalog.GetDeuCoursesAsync();
            var extTask = AppServices.Catalog.GetExternalCoursesAsync();
            var uniTask = AppServices.Catalog.GetUniversitiesAsync();
            var memTask = AppServices.Catalog.GetInstitutionalMemoryAsync();

            await Task.WhenAll(deuTask, extTask, uniTask, memTask);

            _allDeuCourses = deuTask.Result;
            _allExtCourses = extTask.Result;
            _universities = uniTask.Result;
            _allMemoryEntries = memTask.Result;

            lblStatDeuCount.Text = _allDeuCourses.Count.ToString();
            lblStatUniCount.Text = _universities.Count.ToString();
            lblStatExtCount.Text = _allExtCourses.Count.ToString();
            lblStatMemCount.Text = _allMemoryEntries.Count.ToString();

            lblDeuSubtitle.Text = $"Toplam {_allDeuCourses.Count} DEÜ Bilgisayar Mühendisliği dersi";
            lblExtSubtitle.Text = $"Toplam {_allExtCourses.Count} kayıtlı üniversite dersi";
            lblMemSubtitle.Text = $"Toplam {_allMemoryEntries.Count} kayıtlı komisyon kararı";

            cmbUniFilter.Items.Clear();
            cmbUniFilter.Items.Add("Tüm Üniversiteler");
            foreach (var u in _universities)
                cmbUniFilter.Items.Add(u.Name);
            cmbUniFilter.SelectedIndex = 0;

            ApplyDeuFilter();
            ApplyExtFilter();
            ApplyMemFilter();

            lblFirebaseDurum.Text = "● Çevrimiçi (Senkron)";
            lblFirebaseDurum.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
        }
        catch (Exception ex)
        {
            lblFirebaseDurum.Text = "● Bağlantı Hatası";
            lblFirebaseDurum.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            MessageBox.Show($"Veriler yüklenirken hata oluştu:\n\n{ex.Message}",
                "Bağlantı Hatası", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnYenile_Click(object sender, RoutedEventArgs e)
        => await LoadFirestoreDataAsync();

    private void NavDashboard_Click(object sender, RoutedEventArgs e)
    {
        ShowView(viewDashboard);
        HighlightNavButton(btnNavDashboard);
    }

    private void NavNewApp_Click(object sender, RoutedEventArgs e)
    {
        ShowView(viewNewApplication);
        HighlightNavButton(btnNavNewApp);
    }

    private void NavMatching_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTranscriptCourses.Count == 0 && _activeSession is null)
        {
            MessageBox.Show("Önce 'Yeni Başvuru (PDF)' ekranından bir transkript yükleyiniz.",
                "Transkript Gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
            NavNewApp_Click(sender, e);
            return;
        }

        EnsureActiveSessionFromGrid();
        RefreshMatchingWorkspace();
        ShowView(viewMatching);
        HighlightNavButton(btnNavMatching);
    }

    private void BtnGoToMatching_Click(object sender, RoutedEventArgs e)
        => NavMatching_Click(sender, e);

    private void NavDeu_Click(object sender, RoutedEventArgs e)
    {
        ShowView(viewDeuCatalog);
        HighlightNavButton(btnNavDeu);
    }

    private void NavExternal_Click(object sender, RoutedEventArgs e)
    {
        ShowView(viewExternalCatalog);
        HighlightNavButton(btnNavExternal);
    }

    private void NavMemory_Click(object sender, RoutedEventArgs e)
    {
        ApplyMemFilter();
        ShowView(viewInstitutionalMemory);
        HighlightNavButton(btnNavMemory);
    }

    // ==================== FAZ 3: PDF OKUMA & KVKK MASKELEME ====================

    private void BtnSelectTranscript_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Öğrenci Transkript PDF Seçin", Filter = "PDF Dosyaları (*.pdf)|*.pdf" };
        if (dlg.ShowDialog() == true)
            txtTranscriptPath.Text = dlg.FileName;
    }

    private void BtnSelectSyllabus_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Ders İçerikleri PDF Seçin (Opsiyonel)", Filter = "PDF Dosyaları (*.pdf)|*.pdf" };
        if (dlg.ShowDialog() == true)
            txtSyllabusPath.Text = dlg.FileName;
    }

    private async void BtnParsePdf_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(txtTranscriptPath.Text))
        {
            MessageBox.Show("Lütfen önce bir transkript PDF dosyası seçiniz.", "Eksik Dosya",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        btnParsePdf.IsEnabled = false;
        btnParsePdf.Content = "Okunuyor...";

        try
        {
            var pdfResult = await AppServices.PdfReader.ReadAsync(txtTranscriptPath.Text);
            var parsed = AppServices.TranscriptParser.Parse(pdfResult);

            if (parsed.RequiresOcr)
            {
                MessageBox.Show(
                    "Bu PDF taranmış görüntü olarak algılandı; dersleri tabloya elle ekleyebilirsiniz.",
                    "Taranmış PDF Algılandı", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            txtAppStudentName.Text = parsed.StudentDisplayNameLocalOnly;
            if (!string.IsNullOrWhiteSpace(parsed.DetectedUniversityName))
                txtAppUniversity.Text = parsed.DetectedUniversityName;
            txtAppCgpa.Text = parsed.DetectedCgpa.ToString("0.00", CultureInfo.InvariantCulture);

            int attachedFromPdf = 0;
            if (!string.IsNullOrWhiteSpace(txtSyllabusPath.Text))
            {
                var sylPdf = await AppServices.PdfReader.ReadAsync(txtSyllabusPath.Text);
                attachedFromPdf = AppServices.TranscriptParser.AttachSyllabusFromPdf(parsed.DeduplicatedCourses, sylPdf);
            }

            int enrichedFromDb = EnrichCoursesFromLocalFirestoreCache(parsed.DeduplicatedCourses);

            _currentTranscriptCourses.Clear();
            foreach (var c in parsed.DeduplicatedCourses)
                _currentTranscriptCourses.Add(c);

            // Yeni başvuru yüklendiğinde eski oturumu ve analiz önbelleğini sıfırla
            _activeSession = null;
            _courseAnalysisCache.Clear();
            _courseReviewFlags.Clear();
            _courseBestScoreCache.Clear();

            int eligibleCount = parsed.EligibilityMap.Values.Count(s =>
                s is CourseEligibilityStatus.Eligible or CourseEligibilityStatus.ConditionalEligible);
            int excludedCount = parsed.DeduplicatedCourses.Count - eligibleCount;

            lblKvkkSummary.Text = parsed.KvkkReport.StatusSummary;
            lblParsedStats.Text =
                $"Toplam {parsed.DeduplicatedCourses.Count} ders  |  " +
                $"Başarılı: {eligibleCount}  |  Elenen: {excludedCount}  |  " +
                $"PDF İçerik: {attachedFromPdf}  |  Katalogdan Tamamlanan: {enrichedFromDb}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"PDF okuma sırasında hata oluştu:\n\n{ex.Message}",
                "PDF Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            btnParsePdf.IsEnabled = true;
            btnParsePdf.Content = "Belgeyi Oku";
        }
    }

    private void BtnEnrichFromDb_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTranscriptCourses.Count == 0)
        {
            MessageBox.Show("Önce bir transkript yükleyiniz.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int count = EnrichCoursesFromLocalFirestoreCache(_currentTranscriptCourses);
        dgParsedTranscript.Items.Refresh();
        MessageBox.Show($"{count} dersin eksik içeriği üniversite müfredat havuzundan otomatik tamamlandı.",
            "İçerik Tamamlama", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private int EnrichCoursesFromLocalFirestoreCache(IList<TranscriptCourse> courses)
    {
        if (_allExtCourses.Count == 0)
            return 0;

        int matched = 0;
        foreach (var tc in courses)
        {
            if (tc.SyllabusSource != SyllabusSource.Missing && tc.SyllabusText.Length >= 40)
                continue;

            string normCode = tc.CourseCode.Replace(" ", "").ToUpperInvariant();

            var dbMatch = _allExtCourses.FirstOrDefault(e =>
                e.Code.Replace(" ", "").Equals(normCode, StringComparison.OrdinalIgnoreCase))
                ?? _allExtCourses.FirstOrDefault(e =>
                    !string.IsNullOrWhiteSpace(tc.CourseTitle) &&
                    tc.CourseTitle.Length >= 6 &&
                    e.Title.Equals(tc.CourseTitle.Trim(), StringComparison.OrdinalIgnoreCase));

            if (dbMatch is not null && (!string.IsNullOrWhiteSpace(dbMatch.SyllabusText) || dbMatch.WeeklyTopics.Count > 0))
            {
                string combined = dbMatch.SyllabusText;
                if (dbMatch.WeeklyTopics.Count > 0)
                    combined += "\n" + string.Join("\n", dbMatch.WeeklyTopics);

                tc.SyllabusText = combined.Trim();
                tc.SyllabusSource = SyllabusSource.FirestoreCatalog;
                tc.MatchedCatalogCourseId = dbMatch.CourseId;
                matched++;
            }
        }

        return matched;
    }

    // ==================== FAZ 4: AKILLI EŞLEŞTİRME ÇALIŞMA EKRANI ====================

    private void EnsureActiveSessionFromGrid()
    {
        double.TryParse(txtAppCgpa.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double cgpa);
        int.TryParse(txtAppYear.Text, out int year);
        Enum.TryParse<TransferType>((cmbAppTransferType.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var tType);

        if (_activeSession is null)
        {
            _activeSession = new AdaptationSession
            {
                StudentDisplayName = string.IsNullOrWhiteSpace(txtAppStudentName.Text) ? "Öğrenci" : txtAppStudentName.Text.Trim(),
                SourceUniversityName = string.IsNullOrWhiteSpace(txtAppUniversity.Text) ? "Karşı Üniversite" : txtAppUniversity.Text.Trim(),
                CurriculumYear = year > 2000 ? year : 2023,
                TransferType = tType,
                StudentCgpa = cgpa,
                TranscriptCourses = _currentTranscriptCourses.ToList()
            };
        }
        else
        {
            _activeSession.StudentDisplayName = string.IsNullOrWhiteSpace(txtAppStudentName.Text) ? _activeSession.StudentDisplayName : txtAppStudentName.Text.Trim();
            _activeSession.SourceUniversityName = string.IsNullOrWhiteSpace(txtAppUniversity.Text) ? _activeSession.SourceUniversityName : txtAppUniversity.Text.Trim();
            _activeSession.StudentCgpa = cgpa;
        }
    }

    private void RefreshMatchingWorkspace()
    {
        if (_activeSession is null) return;

        lblMatchSessionHeader.Text = $"{_activeSession.StudentDisplayName}  •  {_activeSession.SourceUniversityName} (GNO: {_activeSession.StudentCgpa:0.00})";

        var eligibility = AppServices.RuleEngine.EvaluateTranscriptEligibility(_activeSession.TranscriptCourses, _activeSession.StudentCgpa);
        var items = new List<EligibleCourseRow>();

        foreach (var c in _activeSession.TranscriptCourses)
        {
            var status = eligibility[c.RowId];
            if (status is not (CourseEligibilityStatus.Eligible or CourseEligibilityStatus.ConditionalEligible))
                continue; // FF/FD/DZ/BZ/K otomatik filtrelendi -> sıfır gürültü!

            _courseReviewFlags.TryGetValue(c.RowId, out var flag);
            _courseBestScoreCache.TryGetValue(c.RowId, out var bestScore);
            items.Add(new EligibleCourseRow(c, status, flag, bestScore));
        }

        // İncelenmeli (!) dersler ve henüz onaylanmamış adaylar üstte, onaylılar altta düzenli görünsün
        lstEligibleCourses.ItemsSource = items
            .OrderBy(i => i.Course.IsConsumed ? 2 : (i.ReviewFlag == ReviewFlagState.NeedsReview ? 0 : 1))
            .ToList();
        RenderApprovedMatchesPanel();
    }

    /// <summary>
    /// Sol listede daha önce analiz edilmiş (özellikle '! İncelenmeli' işaretli) bir derse tek tıklandığında
    /// yeniden beklemeden değerlendirme özetini ve aday kartlarını anında orta panele açar.
    /// </summary>
    private void LstEligibleCourses_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isBatchEvaluating || _activeSession is null) return;
        if (lstEligibleCourses.SelectedItems.Count != 1) return;
        if (lstEligibleCourses.SelectedItem is not EligibleCourseRow row) return;

        if (_courseAnalysisCache.TryGetValue(row.Course.RowId, out var cached) && cached.Count > 0)
        {
            bool isMem = cached[0].FromInstitutionalMemory;
            lblCandidatesHeader.Text = isMem
                ? $"2. Emsal Karar Eşleşmesi - {row.Course.CourseCode}"
                : $"2. DEÜ Eşdeğerlik Adayları - {row.Course.CourseCode}";
            lblCandidatesSub.Text = row.ReviewFlag == ReviewFlagState.NeedsReview
                ? "Bu ders sınırda (%50-74) olduğu için incelemeniz bekleniyor. Değerlendirme özetini okuyup karar verebilirsiniz."
                : "Önceki analiz sonucu gösteriliyor (yeni analiz için 'Eşdeğer Adayları Bul' butonuna basabilirsiniz).";

            RenderCandidateCards([row.Course], cached, showForceAiButton: isMem);
        }
    }

    /// <summary>
    /// Öğrencinin tüm başarılı derslerini tek tıkla değerlendirir:
    /// - Uyum >= %75 (veya geçmiş emsal MUAF) olanları otomatik sağ panele 'Onaylanan Muafiyetler' olarak ekler.
    /// - Uyum %50-%74.9 arasında kalanları (veya çakışanları) sol listede '! İncelenmeli' işaretiyle vurgular.
    /// </summary>
    private async void BtnBatchEvaluate_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null || _isBatchEvaluating) return;

        var eligibility = AppServices.RuleEngine.EvaluateTranscriptEligibility(_activeSession.TranscriptCourses, _activeSession.StudentCgpa);
        var pendingCourses = _activeSession.TranscriptCourses
            .Where(c => !c.IsConsumed &&
                        eligibility[c.RowId] is CourseEligibilityStatus.Eligible or CourseEligibilityStatus.ConditionalEligible)
            .ToList();

        if (pendingCourses.Count == 0)
        {
            MessageBox.Show("Değerlendirilecek bekleyen başarılı ders bulunamadı.", "Bilgi",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool useDetailed = chkUseGemini.IsChecked == true && AppServices.Gemini.IsConfigured;
        string instructor = AppServices.Auth.CurrentInstructor?.DisplayLabel ?? "Komisyon Üyesi";

        _isBatchEvaluating = true;
        btnBatchEvaluate.IsEnabled = false;
        btnAnalyzeSelected.IsEnabled = false;
        btnDetectN1.IsEnabled = false;
        pnlBatchProgress.Visibility = Visibility.Visible;
        pbBatchProgress.Minimum = 0;
        pbBatchProgress.Maximum = pendingCourses.Count;
        pbBatchProgress.Value = 0;

        int autoApprovedCount = 0;
        int needsReviewCount = 0;
        int lowMatchCount = 0;

        // Zaten onaylı olan DEÜ ders kodlarını takip et (iki ayrı ders aynı DEÜ dersine otomatik çakışmasın)
        var claimedDeuCodes = new HashSet<string>(
            _activeSession.Matches
                .Where(m => m.Decision == EquivalencyDecision.Approved)
                .Select(m => InstitutionalMemoryEntry.NormalizeCode(m.DeuCourse.Code)),
            StringComparer.OrdinalIgnoreCase);

        try
        {
            for (int i = 0; i < pendingCourses.Count; i++)
            {
                var course = pendingCourses[i];
                lblBatchProgress.Text = $"Değerlendiriliyor ({i + 1}/{pendingCourses.Count}): {course.CourseCode} - {course.CourseTitle}";
                pbBatchProgress.Value = i;

                // 1) Önce geçmiş komisyon kararlarında (emsal) kontrol et
                IReadOnlyList<CandidateRecommendation> candidates = AppServices.SmartMatching.LookupInstitutionalMemory(
                    [course],
                    _activeSession.SourceUniversityName,
                    _activeSession.CurriculumYear,
                    _allMemoryEntries,
                    _allDeuCourses,
                    _activeSession.StudentCgpa);

                // 2) Emsal yoksa ONNX + (açıksa) Gemini 14 Hafta analizi çalıştır
                if (candidates.Count == 0)
                {
                    candidates = await AppServices.SmartMatching.FindTopCandidatesAsync(
                        [course],
                        _allDeuCourses,
                        _activeSession.StudentCgpa,
                        runGeminiDeepAnalysis: useDetailed,
                        topK: 3);
                }

                _courseAnalysisCache[course.RowId] = candidates;

                if (candidates.Count == 0)
                {
                    _courseReviewFlags[course.RowId] = ReviewFlagState.LowMatch;
                    _courseBestScoreCache[course.RowId] = 0;
                    lowMatchCount++;
                    continue;
                }

                var best = candidates[0];
                double effectiveScore = best.FromInstitutionalMemory
                    ? (best.Tier == TriageTier.PrimaryCandidate ? (best.LlmCoveragePercent ?? 100.0) : 0.0)
                    : best.EffectiveScorePercent;
                _courseBestScoreCache[course.RowId] = effectiveScore;

                string normDeuCode = InstitutionalMemoryEntry.NormalizeCode(best.DeuCourse.Code);

                // UYUM >= %75 (PrimaryCandidate) -> OTOMATİK MUAF OLARAK SAĞ TARAFA EKLE!
                bool isAutoQualifying = (best.FromInstitutionalMemory && best.Tier == TriageTier.PrimaryCandidate) ||
                                        (best.LlmCoveragePercent.HasValue
                                            ? best.LlmCoveragePercent.Value >= 75.0
                                            : best.Tier == TriageTier.PrimaryCandidate);

                if (isAutoQualifying && !best.RuleCheck.HasHardBlock && !claimedDeuCodes.Contains(normDeuCode))
                {
                    string? autoOverrideReason = best.RuleCheck.RequiresCommissionOverride
                        ? "İçerik uyumu >= %75 (Otomatik muafiyet - kredi/saat komisyon kontrolü önerilir)."
                        : null;

                    var match = AppServices.RuleEngine.ApproveMatch(
                        _activeSession,
                        [course],
                        best.DeuCourse,
                        instructor,
                        isCommissionOverride: best.RuleCheck.RequiresCommissionOverride,
                        overrideJustification: autoOverrideReason,
                        commissionNotes: best.LlmReasoningSummary);

                    match.EmbeddingSimilarity = best.EmbeddingSimilarity;
                    match.LlmCoveragePercent = best.LlmCoveragePercent;
                    match.MatchedTopics = best.MatchedTopics;
                    match.MissingTopics = best.MissingTopics;
                    match.FromInstitutionalMemory = best.FromInstitutionalMemory;

                    claimedDeuCodes.Add(normDeuCode);
                    _courseReviewFlags[course.RowId] = ReviewFlagState.AutoApproved;
                    autoApprovedCount++;
                }
                else if (effectiveScore >= 50.0 || (isAutoQualifying && claimedDeuCodes.Contains(normDeuCode)))
                {
                    // SINIRDA (%50-%74.9) veya hedef DEÜ dersi dolu -> SOLDA '! İncelenmeli' İŞARETİ KOY!
                    _courseReviewFlags[course.RowId] = ReviewFlagState.NeedsReview;
                    needsReviewCount++;
                }
                else
                {
                    _courseReviewFlags[course.RowId] = ReviewFlagState.LowMatch;
                    lowMatchCount++;
                }

                pbBatchProgress.Value = i + 1;
                RefreshMatchingWorkspace();
            }

            lblCandidatesHeader.Text = "2. Otomatik Değerlendirme Tamamlandı";
            lblCandidatesSub.Text = $"Otomatik Muaf (>=%75): {autoApprovedCount}  |  İncelenmeli (%50-74): {needsReviewCount}  |  Düşük Uyum (<%50): {lowMatchCount}. İncelemek için sol veya sağ listeden bir derse tıklayın.";

            MessageBox.Show(
                $"Tüm derslerin değerlendirmesi tamamlandı.\n\n" +
                $"• Otomatik Muaf Eklenen (>= %75): {autoApprovedCount} ders (sağ panele eklendi)\n" +
                $"• İncelenmesi Gereken (%50 - %74): {needsReviewCount} ders (sol listede '!' işaretiyle üstte)\n" +
                $"• Düşük Uyum (< %50): {lowMatchCount} ders\n\n" +
                $"Sol listedeki '!' işaretli derslere tıklayarak özetlerini anında okuyup onaylayabilirsiniz.",
                "Otomatik Değerlendirme Tamamlandı",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Toplu değerlendirme sırasında hata oluştu:\n\n{ex.Message}",
                "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBatchEvaluating = false;
            btnBatchEvaluate.IsEnabled = true;
            btnAnalyzeSelected.IsEnabled = true;
            btnDetectN1.IsEnabled = true;
            pnlBatchProgress.Visibility = Visibility.Collapsed;
            RefreshMatchingWorkspace();
        }
    }

    private async void BtnAnalyzeSelected_Click(object sender, RoutedEventArgs e)
        => await AnalyzeSelectedAsync(forceAiBypassMemory: false);

    private async Task AnalyzeSelectedAsync(bool forceAiBypassMemory)
    {
        if (_activeSession is null) return;

        var selectedRows = lstEligibleCourses.SelectedItems.Cast<EligibleCourseRow>().ToList();
        if (selectedRows.Count == 0)
        {
            MessageBox.Show("Lütfen sol listeden analiz etmek istediğiniz 1 ders (1:1) veya Ctrl ile 2+ ders (N:1) seçiniz.",
                "Seçim Gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedCourses = selectedRows.Select(r => r.Course).ToList();
        string modeLabel = selectedCourses.Count > 1
            ? $"Çoklu Ders Birleştirme ({string.Join(" + ", selectedCourses.Select(c => c.CourseCode))})"
            : selectedCourses[0].CourseCode;

        // Önce geçmiş komisyon kararlarında emsal kontrolü yap
        if (!forceAiBypassMemory)
        {
            var memoryHits = AppServices.SmartMatching.LookupInstitutionalMemory(
                selectedCourses,
                _activeSession.SourceUniversityName,
                _activeSession.CurriculumYear,
                _allMemoryEntries,
                _allDeuCourses,
                _activeSession.StudentCgpa);

            if (memoryHits.Count > 0)
            {
                lblCandidatesHeader.Text = $"2. Emsal Karar Eşleşmesi - {modeLabel}";
                lblCandidatesSub.Text = "Aynı üniversite ve ders için geçmiş komisyon kararı bulundu. İsterseniz aşağıdan yeni arama yapabilirsiniz.";
                RenderCandidateCards(selectedCourses, memoryHits, showForceAiButton: true);
                return;
            }
        }

        bool useDetailed = chkUseGemini.IsChecked == true && AppServices.Gemini.IsConfigured;

        btnAnalyzeSelected.IsEnabled = false;
        btnAnalyzeSelected.Content = "Analiz Ediliyor...";
        lblCandidatesSub.Text = "DEÜ müfredatı ile içerikler karşılaştırılıyor...";

        try
        {
            var candidates = await AppServices.SmartMatching.FindTopCandidatesAsync(
                selectedCourses,
                _allDeuCourses,
                _activeSession.StudentCgpa,
                runGeminiDeepAnalysis: useDetailed,
                topK: 3);

            if (selectedCourses.Count == 1)
            {
                _courseAnalysisCache[selectedCourses[0].RowId] = candidates;
                if (candidates.Count > 0)
                {
                    var top = candidates[0];
                    _courseBestScoreCache[selectedCourses[0].RowId] = top.EffectiveScorePercent;
                    if (!selectedCourses[0].IsConsumed)
                    {
                        _courseReviewFlags[selectedCourses[0].RowId] = top.Tier == TriageTier.BorderlineReview
                            ? ReviewFlagState.NeedsReview
                            : (top.Tier == TriageTier.Irrelevant ? ReviewFlagState.LowMatch : ReviewFlagState.None);
                    }
                }
            }

            lblCandidatesHeader.Text = $"2. DEÜ Eşdeğerlik Adayları - {modeLabel}";
            lblCandidatesSub.Text = useDetailed
                ? "Haftalık konu kapsam analizi ve DEÜ mevzuat kontrolü sonuçları"
                : "İçerik benzerliği ve DEÜ mevzuat kontrolü sonuçları";

            RenderCandidateCards(selectedCourses, candidates, showForceAiButton: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Karşılaştırma sırasında hata oluştu:\n\n{ex.Message}",
                "Analiz Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            btnAnalyzeSelected.IsEnabled = true;
            btnAnalyzeSelected.Content = "Eşdeğer Adayları Bul";
        }
    }

    private async void BtnDetectN1_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null) return;

        btnDetectN1.IsEnabled = false;
        btnDetectN1.Content = "Taranıyor...";

        try
        {
            var eligibility = AppServices.RuleEngine.EvaluateTranscriptEligibility(_activeSession.TranscriptCourses, _activeSession.StudentCgpa);
            var eligible = _activeSession.TranscriptCourses
                .Where(c => !c.IsConsumed &&
                            eligibility[c.RowId] is CourseEligibilityStatus.Eligible or CourseEligibilityStatus.ConditionalEligible)
                .ToList();

            var hints = await AppServices.SmartMatching.DetectManyToOneHintsAsync(eligible, _allDeuCourses);

            if (hints.Count == 0)
            {
                MessageBox.Show("Belirgin bir N:1 çoklu ders birleştirme önerisi bulunmadı.", "Birleştirme Önerileri",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                string msg = string.Join("\n\n", hints.Select(h => $"• {h.Reason}"));
                MessageBox.Show($"Tespit Edilen N:1 Birleştirme Önerileri:\n\n{msg}\n\n(Sol listeden Ctrl ile bu dersleri birlikte seçip 'Eşdeğer Adayları Bul' diyebilirsiniz.)",
                    "Birleştirme (N:1) Önerileri", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Tarama hatası:\n{ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            btnDetectN1.IsEnabled = true;
            btnDetectN1.Content = "Birleştirme (N:1) Önerileri";
        }
    }

    private void RenderCandidateCards(List<TranscriptCourse> sources, IReadOnlyList<CandidateRecommendation> candidates, bool showForceAiButton = false)
    {
        pnlCandidateCards.Children.Clear();

        foreach (var cand in candidates)
        {
            var (borderHex, bgHex, tierText, tierFgHex) = cand.FromInstitutionalMemory
                ? ("#C4B5FD", "#F5F3FF", "GEÇMİŞ KOMİSYON KARARI (EMSAL)", "#5B21B6")
                : cand.Tier switch
                {
                    TriageTier.PrimaryCandidate => ("#86EFAC", "#F0FDF4", "YÜKSEK UYUM (ÖNERİLEN)", "#166534"),
                    TriageTier.BorderlineReview => ("#FDE047", "#FEFCE8", "SINIRDA - KOMİSYON İNCELEMESİ", "#854D0E"),
                    _ => ("#CBD5E1", "#F8FAFC", "DÜŞÜK UYUM", "#475569")
                };

            var card = new Border
            {
                Background = (SolidColorBrush)new BrushConverter().ConvertFrom(bgHex)!,
                BorderBrush = (SolidColorBrush)new BrushConverter().ConvertFrom(borderHex)!,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12)
            };

            var stack = new StackPanel();

            // Üst Satır: Triyaj + Yüksek Kredi Rozeti + Skor
            var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var leftBadges = new StackPanel { Orientation = Orientation.Horizontal };
            leftBadges.Children.Add(new TextBlock
            {
                Text = tierText,
                FontWeight = FontWeights.Bold,
                FontSize = 11.5,
                Foreground = (SolidColorBrush)new BrushConverter().ConvertFrom(tierFgHex)!
            });

            if (cand.IsHighCreditAdvantageRecommended)
            {
                leftBadges.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(219, 234, 254)),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "Yüksek Kredi Önceliği",
                        FontSize = 11,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(Color.FromRgb(30, 58, 138))
                    }
                });
            }

            topDock.Children.Add(leftBadges);

            string scoreLabel = cand.FromInstitutionalMemory
                ? (cand.LlmCoveragePercent.HasValue ? $"Kayıtlı Konu Uyumu: %{cand.LlmCoveragePercent.Value:0.0}" : "Komisyon Onaylı")
                : (cand.LlmCoveragePercent.HasValue
                    ? $"Konu Uyumu: %{cand.LlmCoveragePercent.Value:0.0}  |  Benzerlik: %{cand.EmbeddingSimilarity * 100:0.0}"
                    : $"İçerik Benzerliği: %{cand.EmbeddingSimilarity * 100:0.0}");

            var scoreTb = new TextBlock
            {
                Text = scoreLabel,
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(scoreTb, Dock.Right);
            topDock.Children.Add(scoreTb);
            stack.Children.Add(topDock);

            // DEÜ Ders Başlığı
            stack.Children.Add(new TextBlock
            {
                Text = $"{cand.DeuCourse.Code} — {cand.DeuCourse.Title}",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 58, 138))
            });

            stack.Children.Add(new TextBlock
            {
                Text = $"DEÜ: {cand.DeuCourse.FormattedHours} saat  |  {cand.DeuCourse.LocalCredit} Kredi  |  {cand.DeuCourse.Ects} AKTS   •   Hesaplanan Not: MUAF / {cand.RuleCheck.CalculatedDeuGrade ?? "-"}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Margin = new Thickness(0, 3, 0, 8)
            });

            // Ayrı şık kutu: Kurumsal Hafıza Bilgisi VEYA Gemini Komisyon Özeti!
            if (cand.FromInstitutionalMemory && !string.IsNullOrWhiteSpace(cand.InstitutionalMemoryInfo))
            {
                stack.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(237, 233, 254)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(196, 181, 253)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = new TextBlock
                    {
                        Text = cand.InstitutionalMemoryInfo,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Color.FromRgb(91, 33, 182)),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            else if (!string.IsNullOrWhiteSpace(cand.LlmReasoningSummary))
            {
                var summaryPanel = new StackPanel();
                summaryPanel.Children.Add(new TextBlock
                {
                    Text = "Değerlendirme Özeti",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(30, 64, 175)),
                    Margin = new Thickness(0, 0, 0, 2)
                });
                summaryPanel.Children.Add(new TextBlock
                {
                    Text = cand.LlmReasoningSummary,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                    TextWrapping = TextWrapping.Wrap
                });

                stack.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(239, 246, 255)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(191, 219, 254)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = summaryPanel
                });
            }

            // Kural Motoru Durumu
            if (cand.RuleCheck.IsFullyCompliant)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "✅ DEÜ Mevzuat Kural Motoru: Kredi, saat, AKTS ve not şartları %100 uygun.",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(21, 128, 61)),
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }
            else
            {
                foreach (var v in cand.RuleCheck.Violations)
                {
                    bool isHard = v.Severity == RuleViolationSeverity.HardBlock;
                    stack.Children.Add(new TextBlock
                    {
                        Text = (isHard ? "⛔ KESİN ENGEL: " : "⚠ UYARI: ") + v.Message,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(isHard ? Color.FromRgb(185, 28, 28) : Color.FromRgb(180, 83, 9)),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 3)
                    });
                }
            }

            // Ortak & Eksik Konular (Özetten tamamen ayrılmış tertemiz liste!)
            if (cand.MatchedTopics.Count > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "✔ Ortak Konular: " + string.Join(", ", cand.MatchedTopics.Take(8)),
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 2)
                });
            }
            if (cand.MissingTopics.Count > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "✖ Eksik / Dikkat: " + string.Join(", ", cand.MissingTopics.Take(8)),
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(153, 27, 27)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 6)
                });
            }

            // Gerekçeli İstisna (Override) Kutusu + Onayla Butonu
            TextBox? overrideBox = null;
            if (cand.RuleCheck.RequiresCommissionOverride)
            {
                overrideBox = new TextBox
                {
                    Height = 30,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 4, 0, 8),
                    ToolTip = "Kredi/saat uyarısını aşmak için komisyon gerekçe notu yazınız",
                    Text = cand.FromInstitutionalMemory ? "Kurumsal hafıza emsal kararı." : "İçerik uyumlu, komisyon takdiri."
                };
                stack.Children.Add(new TextBlock
                {
                    Text = "Komisyon İstisna Gerekçesi (Override için zorunlu):",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14))
                });
                stack.Children.Add(overrideBox);
            }

            var btnApprove = new Button
            {
                Content = cand.RuleCheck.HasHardBlock
                    ? "Onay Kilitli (Yönetmelik İhlali)"
                    : (cand.RuleCheck.RequiresCommissionOverride ? "Gerekçeli İstisna ile Onayla" : "Onayla (MUAF)"),
                IsEnabled = !cand.RuleCheck.HasHardBlock,
                Background = new SolidColorBrush(cand.RuleCheck.HasHardBlock
                    ? Color.FromRgb(148, 163, 184)
                    : (cand.RuleCheck.RequiresCommissionOverride ? Color.FromRgb(217, 119, 6) : Color.FromRgb(21, 128, 61))),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(14, 7, 14, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 4, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var capturedCand = cand;
            var capturedOverrideBox = overrideBox;
            btnApprove.Click += (_, _) => ApproveCandidateMatch(sources, capturedCand, capturedOverrideBox?.Text);

            stack.Children.Add(btnApprove);
            card.Child = stack;
            pnlCandidateCards.Children.Add(card);
        }

        if (showForceAiButton)
        {
            var btnForceAi = new Button
            {
                Content = "Alternatif DEÜ Derslerini Yeniden Ara",
                Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
                Foreground = new SolidColorBrush(Color.FromRgb(30, 58, 138)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                BorderThickness = new Thickness(1),
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(14, 8, 14, 8),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnForceAi.Click += async (_, _) => await AnalyzeSelectedAsync(forceAiBypassMemory: true);
            pnlCandidateCards.Children.Add(btnForceAi);
        }
    }

    private void ApproveCandidateMatch(List<TranscriptCourse> sources, CandidateRecommendation cand, string? overrideNote)
    {
        if (_activeSession is null) return;

        try
        {
            string instructor = AppServices.Auth.CurrentInstructor?.DisplayLabel ?? "Komisyon Üyesi";
            var match = AppServices.RuleEngine.ApproveMatch(
                _activeSession,
                sources,
                cand.DeuCourse,
                instructor,
                isCommissionOverride: cand.RuleCheck.RequiresCommissionOverride,
                overrideJustification: overrideNote);

            match.EmbeddingSimilarity = cand.EmbeddingSimilarity;
            match.LlmCoveragePercent = cand.LlmCoveragePercent;
            match.MatchedTopics = cand.MatchedTopics;
            match.MissingTopics = cand.MissingTopics;
            match.CommissionNotes = cand.LlmReasoningSummary;
            match.FromInstitutionalMemory = cand.FromInstitutionalMemory;

            RefreshMatchingWorkspace();
            pnlCandidateCards.Children.Clear();
            lblCandidatesSub.Text = $"✅ {string.Join("+", sources.Select(s => s.CourseCode))} → {cand.DeuCourse.Code} (MUAF / {match.CalculatedDeuGrade}) onaylandı ve 1:N kilidi devreye girdi!";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Onay Engellendi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RenderApprovedMatchesPanel()
    {
        pnlApprovedMatches.Children.Clear();
        if (_activeSession is null) return;

        var approved = _activeSession.Matches.Where(m => m.Decision == EquivalencyDecision.Approved).ToList();
        lblApprovedCount.Text = $"{approved.Count} ders onaylandı";

        var placement = AppServices.RuleEngine.CalculatePlacement(approved);
        lblLivePlacement.Text = $"Onaylı DEÜ: {placement.TotalApprovedDeuEcts:0.#} AKTS  |  İntibak Sınıfı: {placement.AdaptedClassYear}. Sınıf / {placement.AdaptedSemester}. Yarıyıl";

        foreach (var m in approved)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(m.IsCommissionOverride ? Color.FromRgb(255, 251, 235) : Color.FromRgb(240, 253, 244)),
                BorderBrush = new SolidColorBrush(m.IsCommissionOverride ? Color.FromRgb(252, 211, 77) : Color.FromRgb(187, 247, 208)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Değerlendirme özetini ve konu detaylarını görmek için tıklayın"
            };

            var capturedMatch = m;
            card.MouseLeftButtonUp += (_, _) => ShowApprovedMatchDetails(capturedMatch);

            var stack = new StackPanel();
            var top = new DockPanel();
            string headerText = m.LlmCoveragePercent.HasValue
                ? $"{m.DeuCourse.Code} ({m.DeuCourse.Ects} AKTS • %{m.LlmCoveragePercent.Value:0})"
                : $"{m.DeuCourse.Code} ({m.DeuCourse.Ects} AKTS)";

            top.Children.Add(new TextBlock
            {
                Text = headerText,
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                Foreground = new SolidColorBrush(m.IsCommissionOverride ? Color.FromRgb(146, 64, 14) : Color.FromRgb(21, 128, 61))
            });

            var btnRevoke = new Button
            {
                Content = "Geri Al",
                FontSize = 10.5,
                Padding = new Thickness(7, 2, 7, 2),
                Background = new SolidColorBrush(Color.FromRgb(254, 226, 226)),
                Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28)),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            DockPanel.SetDock(btnRevoke, Dock.Right);
            Guid matchId = m.MatchId;
            btnRevoke.Click += (_, args) =>
            {
                args.Handled = true;
                foreach (var src in capturedMatch.SourceCourses)
                {
                    if (_courseReviewFlags.TryGetValue(src.RowId, out var fl) && fl == ReviewFlagState.AutoApproved)
                        _courseReviewFlags[src.RowId] = ReviewFlagState.NeedsReview;
                }
                AppServices.RuleEngine.RevokeMatch(_activeSession, matchId);
                RefreshMatchingWorkspace();
            };
            top.Children.Add(btnRevoke);
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = $"{string.Join(" + ", m.SourceCourses.Select(s => s.CourseCode))}  →  MUAF / {m.CalculatedDeuGrade}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Margin = new Thickness(0, 3, 0, 0)
            });

            if (m.IsCommissionOverride)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "! Kredi/saat farkı mevcut - kontrol için tıklayın",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9)),
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            card.Child = stack;
            pnlApprovedMatches.Children.Add(card);
        }
    }

    private void ShowApprovedMatchDetails(EquivalencyMatch match)
    {
        string extCodes = string.Join(" + ", match.SourceCourses.Select(s => s.CourseCode));
        lblCandidatesHeader.Text = $"Onaylı Muafiyet Özeti - {extCodes} → {match.DeuCourse.Code}";
        lblCandidatesSub.Text = "Sağ panelden seçilen onaylı muafiyetin ayrıntıları (iptal etmek için sağdaki 'Geri Al' butonunu kullanabilirsiniz).";

        pnlCandidateCards.Children.Clear();

        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(240, 253, 244)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(134, 239, 172)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16)
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = $"{match.DeuCourse.Code} - {match.DeuCourse.Title}",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(21, 128, 61))
        });

        string scoreTxt = match.LlmCoveragePercent.HasValue
            ? $"Konu Uyumu: %{match.LlmCoveragePercent.Value:0.0}  |  Benzerlik: %{match.EmbeddingSimilarity * 100:0.0}"
            : $"İçerik Benzerliği: %{match.EmbeddingSimilarity * 100:0.0}";

        stack.Children.Add(new TextBlock
        {
            Text = $"Karar: MUAF / {match.CalculatedDeuGrade}  •  DEÜ: {match.DeuCourse.FormattedHours} saat, {match.DeuCourse.LocalCredit} Kr, {match.DeuCourse.Ects} AKTS  •  {scoreTxt}",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 4, 0, 10)
        });

        if (!string.IsNullOrWhiteSpace(match.CommissionNotes))
        {
            stack.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(239, 246, 255)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(191, 219, 254)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new TextBlock
                {
                    Text = "Değerlendirme Özeti: " + match.CommissionNotes,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        if (match.IsCommissionOverride && !string.IsNullOrWhiteSpace(match.OverrideJustification))
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Uyarı / İstisna Notu: " + match.OverrideJustification,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        if (match.MatchedTopics.Count > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Ortak Konular: " + string.Join(", ", match.MatchedTopics.Take(10)),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 4)
            });
        }

        if (match.MissingTopics.Count > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Eksik / Dikkat: " + string.Join(", ", match.MissingTopics.Take(10)),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(153, 27, 27)),
                TextWrapping = TextWrapping.Wrap
            });
        }

        card.Child = stack;
        pnlCandidateCards.Children.Add(card);
    }

    private async void BtnSaveToMemory_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null || !_activeSession.Matches.Any(m => m.Decision == EquivalencyDecision.Approved))
        {
            MessageBox.Show("Kurumsal hafızaya kaydetmek için önce en az bir ders eşleştirmesini onaylayınız.",
                "Onaylı Ders Yok", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        btnSaveMemory.IsEnabled = false;
        btnSaveMemory.Content = "⏳ Kaydediliyor...";

        try
        {
            var approved = _activeSession.Matches.Where(m => m.Decision == EquivalencyDecision.Approved).ToList();
            int savedCount = 0;

            foreach (var m in approved)
            {
                string note = !string.IsNullOrWhiteSpace(m.OverrideJustification)
                    ? $"{m.OverrideJustification} {(string.IsNullOrWhiteSpace(m.CommissionNotes) ? "" : "| " + m.CommissionNotes)}".Trim()
                    : (m.CommissionNotes ?? string.Empty);

                await AppServices.Catalog.SaveInstitutionalMemoryAsync(
                    universityNameOrSlug: _activeSession.SourceUniversityName,
                    curriculumYear: _activeSession.CurriculumYear,
                    externalCourseCodes: m.SourceCourses.Select(s => s.CourseCode),
                    deuCourseCode: m.DeuCourse.Code,
                    decision: "MUAF",
                    llmCoveragePercent: m.LlmCoveragePercent,
                    notes: note);

                savedCount++;
            }

            // Canlı hafıza önbelleğini ve Dashboard sayacını tazele
            _allMemoryEntries = await AppServices.Catalog.GetInstitutionalMemoryAsync();
            lblStatMemCount.Text = _allMemoryEntries.Count.ToString();
            lblMemSubtitle.Text = $"Toplam {_allMemoryEntries.Count} kayıtlı komisyon kararı";
            ApplyMemFilter();

            MessageBox.Show(
                $"{savedCount} eşleşme kararı geçmiş kararlar arşivine kaydedildi.\n\n" +
                "(Öğrenci kişisel bilgileri kaydedilmemiştir; aynı üniversiteden yeni başvuru geldiğinde bu kararlar emsal olarak önerilecektir.)",
                "Kararlar Kaydedildi",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Kayıt sırasında hata oluştu:\n\n{ex.Message}",
                "Kayıt Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            btnSaveMemory.IsEnabled = true;
            btnSaveMemory.Content = "Kararları Kaydet";
        }
    }

    private async void BtnDeleteMemory_Click(object sender, RoutedEventArgs e)
    {
        if (dgMemory.SelectedItem is not InstitutionalMemoryEntry entry)
        {
            MessageBox.Show("Lütfen silmek istediğiniz kurumsal hafıza kaydını tablodan seçiniz.",
                "Seçim Gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"'{entry.UniversitySlug} ({entry.CurriculumYear}) {entry.ExternalCodesDisplay} → {entry.DeuCourseCode}' kaydı kalıcı olarak silinsin mi?",
            "Kaydı Sil (Admin)", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            await AppServices.Catalog.DeleteInstitutionalMemoryAsync(entry.MatchId);
            _allMemoryEntries.Remove(entry);
            lblStatMemCount.Text = _allMemoryEntries.Count.ToString();
            ApplyMemFilter();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Silme Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TxtMemSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyMemFilter();

    private void ApplyMemFilter()
    {
        string q = (txtMemSearch.Text ?? string.Empty).Trim();
        dgMemory.ItemsSource = string.IsNullOrEmpty(q)
            ? _allMemoryEntries
            : _allMemoryEntries.Where(m =>
                m.UniversitySlug.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.ExternalCodesDisplay.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.DeuCourseCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.ApprovedByName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Notes.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void BtnExportRealExcel_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null || !_activeSession.Matches.Any(m => m.Decision == EquivalencyDecision.Approved))
        {
            MessageBox.Show("Excel üretmek için önce en az bir ders eşleştirmesini onaylayınız.",
                "Onaylı Ders Yok", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Resmi DEÜ İntibak Excel (.xlsx) Kaydet",
            Filter = "Excel Dosyası (*.xlsx)|*.xlsx",
            FileName = $"Muafiyet_{_activeSession.StudentDisplayName.Replace(' ', '_')}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            AppServices.ExcelExporter.Export(_activeSession, dlg.FileName, AppServices.Auth.CurrentInstructor?.DisplayLabel);
            MessageBox.Show($"Resmi DEÜ Excel çizelgesi başarıyla kaydedildi:\n{dlg.FileName}",
                "Excel Hazır", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Excel hatası:\n{ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportRealPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null || !_activeSession.Matches.Any(m => m.Decision == EquivalencyDecision.Approved))
        {
            MessageBox.Show("PDF üretmek için önce en az bir ders eşleştirmesini onaylayınız.",
                "Onaylı Ders Yok", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Resmi DEÜ İntibak PDF (.pdf) Kaydet",
            Filter = "PDF Dosyası (*.pdf)|*.pdf",
            FileName = $"Muafiyet_{_activeSession.StudentDisplayName.Replace(' ', '_')}.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            AppServices.PdfExporter.Export(_activeSession, dlg.FileName, AppServices.Auth.CurrentInstructor?.DisplayLabel);
            MessageBox.Show($"İmzaya hazır DEÜ PDF raporu başarıyla kaydedildi:\n{dlg.FileName}",
                "PDF Hazır", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"PDF hatası:\n{ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ==================== YARDIMCI METOTLAR & KATALOG FİLTRELERİ ====================

    private void BtnCikis_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Auth.SignOut();
        ReturnToLogin();
    }

    private void ReturnToLogin()
    {
        var login = new LoginWindow();
        login.Show();
        Close();
    }

    private void ShowView(UIElement activeView)
    {
        viewDashboard.Visibility = Visibility.Collapsed;
        viewNewApplication.Visibility = Visibility.Collapsed;
        viewMatching.Visibility = Visibility.Collapsed;
        viewDeuCatalog.Visibility = Visibility.Collapsed;
        viewExternalCatalog.Visibility = Visibility.Collapsed;
        viewInstitutionalMemory.Visibility = Visibility.Collapsed;
        activeView.Visibility = Visibility.Visible;
    }

    private void HighlightNavButton(Button activeBtn)
    {
        var buttons = new[] { btnNavDashboard, btnNavNewApp, btnNavMatching, btnNavDeu, btnNavExternal, btnNavMemory };
        foreach (var btn in buttons)
        {
            bool isActive = btn == activeBtn;
            btn.Background = isActive ? new SolidColorBrush(Color.FromRgb(30, 58, 138)) : Brushes.Transparent;
            btn.Foreground = isActive ? Brushes.White : new SolidColorBrush(Color.FromRgb(203, 213, 225));
        }
    }

    private void TxtDeuSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyDeuFilter();
    private void TxtExtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyExtFilter();
    private void CmbUniFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyExtFilter();

    private void ApplyDeuFilter()
    {
        string q = (txtDeuSearch.Text ?? string.Empty).Trim();
        dgDeuCourses.ItemsSource = string.IsNullOrEmpty(q)
            ? _allDeuCourses
            : _allDeuCourses.Where(c =>
                c.Code.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void ApplyExtFilter()
    {
        string q = (txtExtSearch.Text ?? string.Empty).Trim();
        string? selectedUni = cmbUniFilter.SelectedItem as string;

        IEnumerable<ExternalCourse> query = _allExtCourses;
        if (!string.IsNullOrEmpty(selectedUni) && selectedUni != "Tüm Üniversiteler")
            query = query.Where(c => c.UniversityName.Equals(selectedUni, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(q))
            query = query.Where(c =>
                c.Code.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.Title.Contains(q, StringComparison.OrdinalIgnoreCase));

        dgExtCourses.ItemsSource = query.ToList();
    }

    private void DgDeuCourses_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dgDeuCourses.SelectedItem is DeuCourse course)
        {
            lblDeuDetailHeader.Text = $"{course.Code} — {course.Title} ({course.FormattedHours} | {course.LocalCredit} Kr | {course.Ects} AKTS)";
            lblDeuDetailText.Text = FormatCoursePreview(course.SyllabusText, course.WeeklyTopics, course.Objectives);
        }
    }

    private void DgExtCourses_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dgExtCourses.SelectedItem is ExternalCourse course)
        {
            lblExtDetailHeader.Text = $"[{course.UniversityName} {course.CurriculumYear}] {course.Code} — {course.Title} ({course.LocalCredit} Kr | {course.Ects} AKTS)";
            lblExtDetailText.Text = FormatCoursePreview(course.SyllabusText, course.WeeklyTopics, course.Objectives);
        }
    }

    private static string FormatCoursePreview(string content, List<string> weeklyTopics, string objectives)
    {
        var sections = new List<string>();
        if (!string.IsNullOrWhiteSpace(content))
            sections.Add($"DERS İÇERİĞİ:\n{content}");

        if (weeklyTopics.Count > 0)
            sections.Add($"HAFTALIK KONULAR ({weeklyTopics.Count} Hafta):\n" + string.Join("\n", weeklyTopics));

        if (!string.IsNullOrWhiteSpace(objectives))
            sections.Add($"DERSİN AMACI:\n{objectives}");

        return sections.Count > 0
            ? string.Join("\n\n", sections)
            : "(Bu dersin içeriği henüz eklenmedi.)";
    }
}

public enum ReviewFlagState
{
    None,
    AutoApproved,
    NeedsReview,
    LowMatch
}

/// <summary>Sol paneldeki başarılı transkript ders satırı görünüm modeli.</summary>
public sealed class EligibleCourseRow
{
    public TranscriptCourse Course { get; }
    public CourseEligibilityStatus Eligibility { get; }
    public ReviewFlagState ReviewFlag { get; }
    public double BestScorePercent { get; }

    public EligibleCourseRow(
        TranscriptCourse course,
        CourseEligibilityStatus eligibility,
        ReviewFlagState reviewFlag = ReviewFlagState.None,
        double bestScorePercent = 0)
    {
        Course = course;
        Eligibility = eligibility;
        ReviewFlag = reviewFlag;
        BestScorePercent = bestScorePercent;
    }

    public string CodeAndGrade => $"{Course.CourseCode}  ({Course.RawGrade})";
    public string CreditsSummary => $"{Course.FormattedHours} saat  |  {Course.LocalCredit} Kr  |  {Course.Ects} AKTS";

    public string StatusBadge
    {
        get
        {
            if (Course.IsConsumed)
                return $"MUAF → {Course.ConsumedByDeuCourseCode}";
            if (ReviewFlag == ReviewFlagState.NeedsReview)
                return BestScorePercent > 0 ? $"! İncelenmeli (%{BestScorePercent:0})" : "! İncelenmeli";
            if (ReviewFlag == ReviewFlagState.LowMatch)
                return "Eşleşme Yok";
            return Eligibility == CourseEligibilityStatus.ConditionalEligible ? "Şartlı (DC/DD)" : "Bekliyor";
        }
    }

    public Brush StatusColor => Course.IsConsumed
        ? new SolidColorBrush(Color.FromRgb(21, 128, 61))
        : ReviewFlag == ReviewFlagState.NeedsReview
            ? new SolidColorBrush(Color.FromRgb(180, 83, 9))
            : ReviewFlag == ReviewFlagState.LowMatch
                ? new SolidColorBrush(Color.FromRgb(100, 116, 139))
                : new SolidColorBrush(Color.FromRgb(30, 58, 138));

    public Brush BadgeBackground => Course.IsConsumed
        ? new SolidColorBrush(Color.FromRgb(220, 252, 231))
        : ReviewFlag == ReviewFlagState.NeedsReview
            ? new SolidColorBrush(Color.FromRgb(254, 243, 199))
            : ReviewFlag == ReviewFlagState.LowMatch
                ? new SolidColorBrush(Color.FromRgb(241, 245, 249))
                : new SolidColorBrush(Color.FromRgb(239, 246, 255));

    public Brush RowBackground => ReviewFlag == ReviewFlagState.NeedsReview && !Course.IsConsumed
        ? new SolidColorBrush(Color.FromRgb(255, 251, 235))
        : Brushes.Transparent;
}
