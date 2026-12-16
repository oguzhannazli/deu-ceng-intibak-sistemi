# DEÜ Bilgisayar Mühendisliği — Akıllı İntibak Karar Destek Sistemi

Dokuz Eylül Üniversitesi Bilgisayar Mühendisliği Bölümü yatay geçiş, DGS, af ve ÇAP başvurularında ders muafiyeti, kredi/not dönüşümü ve intibak sınıfı belirleme süreçlerini hızlandırmak için geliştirilmiş **.NET 9 WPF** masaüstü karar destek sistemidir.

## Mimari Genel Bakış

* **`Intibak.Core`**: Sıfır dış bağımlılıklı saf C# domain modelleri, deterministik DEÜ Mevzuat Kural Motoru (`AdaptationRuleEngine`), not dönüşüm motoru (`GradeCalculator`) ve içerik temizleyici (`SyllabusTextCleaner`).
* **`Intibak.Infrastructure`**: PdfPig tabanlı transkript/içerik okuyucu, yerel KVKK kişisel veri maskeleme (`KvkkPiiRedactor`), Firebase Auth & Firestore REST istemcisi, yerel C# ONNX gömme motoru (`BGE-Small` & `Multilingual MiniLM-L12`), Gemini yapılandırılmış konu kapsam analizi (`GeminiLlmService`), ClosedXML resmi DEÜ Excel (`.xlsx`) ve QuestPDF resmi PDF (`.pdf`) ihracı.
* **`IntibakUygulamasi`**: Windows WPF masaüstü arayüzü.
* **`Intibak.Tests`**: 54 adet xUnit otomatik birim ve entegrasyon testi.
* **`firebase/`**: Sunucu taraflı KVKK Zero-PII ve RBAC güvenlik kuralları (`firestore.rules`) ve Firestore indeksleri.

## Gereksinimler

* **Windows 10 / 11 (x64)**
* **.NET 9.0 SDK** veya **Visual Studio 2022** (`.NET desktop development` iş yükü ile)

## Kurulum ve Çalıştırma

### 1. Repoyu Klonlayın
```powershell
git clone https://github.com/oguzhannazli/deu-ceng-intibak-sistemi.git
cd deu-ceng-intibak-sistemi
```

### 2. Yerel ONNX Modellerini Ekleyin (`models/` klasörü)
GitHub'ın 100 MB tek dosya sınırı nedeniyle yerel dil modelleri (`bge-small-en-v1.5` ve `multilingual-minilm-l12`) ayrı paketlenmiştir:
1. GitHub **Releases** bölümünden **`DEU_Intibak_Models.zip`** dosyasını indirin.
2. Arşivi doğrudan repo kök dizinine çıkarın — klasör yapısı şu şekilde olmalıdır:
   ```text
   IntibakUygulamasi/
   ├── IntibakUygulamasi.sln
   ├── models/
   │   ├── bge-small-en-v1.5/
   │   └── multilingual-minilm-l12/
   ```
*(Uygulama `models/` klasörünü çalıştığı dizinden üst dizinlere doğru otomatik bulur.)*

### 3. (İsteğe Bağlı) Detaylı Konu Kapsam Analizi için Gemini API Anahtarı
Uygulama anahtar olmadan da yerel ONNX modelleriyle tam çalışır. 14 haftalık detaylı konu kapsam analizi ve özetler için [Google AI Studio](https://aistudio.google.com/apikey) üzerinden ücretsiz API anahtarı alıp Windows ortam değişkenine ekleyin:
```powershell
setx GEMINI_API_KEY "SENIN_API_ANAHTARIN"
```
*(Alternatif olarak anahtarı `IntibakUygulamasi\bin\Debug\net9.0-windows\gemini-key.txt` dosyasına tek satır halinde kaydedebilirsiniz; `.gitignore` bu dosyayı korur.)*

### 4. Testleri Çalıştırın ve Uygulamayı Başlatın
```powershell
dotnet test
```
Ardından **`IntibakUygulamasi.sln`** dosyasını Visual Studio 2022 ile açıp **`F5`** ile başlatın (veya terminalden `dotnet run --project IntibakUygulamasi` komutunu çalıştırın).

### 5. Test Giriş Bilgileri (Demo Komisyon Hesabı)
Uygulamayı hızlıca denemek için aşağıdaki kısıtlı yetkili (`commission_member`) test profiliyle giriş yapabilirsiniz:

| Alan | Değer |
| :--- | :--- |
| **E-posta** | `test@deu.edu.tr` |
| **Şifre** | `test1234` |
| **Rol** | `commission_member` (katalog silme / kullanıcı yönetimi yetkisi yoktur) |

## Gizlilik ve KVKK İlkeleri

* Öğrenci adı, T.C. kimlik numarası, öğrenci numarası, transkript PDF'i ve ders notları **yalnızca yerel bilgisayarın RAM belleğinde** işlenir; bulut veritabanına gönderilmez.
* Firestore'da yalnızca anonim müfredat verileri ve geçmiş komisyon kararları saklanır; sunucu tarafında `firestore.rules` ile alan bazlı (`hasOnly`) doğrulama uygulanır.
