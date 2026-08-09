# Admin Tokens Page Redesign

Durum: Owner tarafından onaylandı — implementation referansı
Kapsam: Tokens sayfasının görsel ve etkileşim tasarımı için kalıcı referans. Uygulama davranışları bu dokümandaki kararları korumalıdır.

## 1. Karar özeti

Önerilen kompozisyon iki seviyeli bir arayüzdür:

1. `/admin/tokens` sayfasında, Admin Users sayfasıyla aynı genişlik ve yoğunlukta bir token tablosu bulunur.
2. Kullanıcı satırdaki `Details` düğmesine bastığında, seçilen token için geniş bir `MudOverlay` içindeki tabbed details card açılır.
3. Token metadata, PIN durumu ve key-access özeti tabloda hızlıca taranır; ayrıntılı metadata, `KeyAccessState` tablosu ve güvenlik açısından hassas aksiyonlar details card içindeki sekmelere alınır.
4. `Add Token` wizard'ı ayrı bir oluşturma/yeniden tarama akışı olarak korunur; mevcut token'ın detaylarıyla aynı ekranda yarışmaz.
5. V1'de tablo yalnızca bir satır gösterir, ancak markup ve state modeli `IReadOnlyList` tabanlı tasarlanır. Böylece V2'de çoklu token desteği için sayfa düzenini baştan değiştirmek gerekmez.

Ana görsel karar: mevcut full-width `Selected token` formu sayfanın ana yüzeyi olmaktan çıkarılmalı; ana yüzey tablo, ayrıntı ve aksiyonlar ise progressive disclosure ile details card içinde gösterilmelidir.

## 2. Tasarım ilkeleri

- **Önce taranabilirlik:** Admin Users referansındaki `MudPaper` + `MudTable` yapısı kullanılmalı. Satırlar `Dense` yapılmamalı.
- **Tekrarlı metadata yok:** Slot, certificate label, thumbprint ve source library tabloda özetlenir; aynı bilgiler details card'da okunabilir alanlar olarak tam gösterilir.
- **Güvenlik aksiyonları ayrıştırılmış:** `Save selection`, PIN provision/re-provision ve `Remove token` aynı satırda yan yana dizilmez. Aksiyonlar sekmesinde birbirinden ayrılmış bölümlerdir.
- **Soft-lock görünür ama baskın değil:** Key access özeti tabloda bir status chip ile görünür. Re-enable formu yalnızca kilitli bir satır seçildiğinde açılır.
- **Sağlık durumu fail-closed olmalı:** Worker durumu alınamıyorsa token `Healthy` olarak gösterilmemeli; `Unavailable` veya `Unknown` status'u kullanılmalı.
- **PIN hiçbir zaman görüntülenmez:** PIN alanı yalnızca password input olarak kalır; plaintext .NET event sınırına geçmeden WebCrypto ile şifrelenir ve işlem sonunda input temizlenir.
- **Yıkıcı aksiyon en aşağıda:** Remove bölümü görsel divider ve warning metniyle ayrılır; iki adımlı mevcut arm/confirm davranışı korunur.
- **Mevcut admin dili korunur:** Uygulamadaki mevcut İngilizce UI label'ları (`Details`, `General`, `Key access`, `Actions`, `Remove token`) korunabilir. Bu dokümandaki Türkçe açıklamalar uygulama metni değildir.

## 3. Mevcut yapı ve tasarım çapaları

Tasarım, mevcut davranışı kaybetmeden aşağıdaki kaynakları yeniden düzenler:

- `src/SealForge.Web/Components/Pages/Admin/Tokens/Index.razor`
  - Satır 26: `sf-token-page` kabuğu.
  - Satır 27-47: başlık ve V1 single-token `Add Token` düğmesi.
  - Satır 49-63: global operation message ve Health link'i.
  - Satır 65-137: mevcut `Selected token` formu; slot, certificate label, thumbprint, source library, PIN input, Save ve Remove akışları.
  - Satır 139-155: `No token configured` empty state.
  - Satır 157-266: sayfadan ayrık `KeyAccessState` tablosu, re-enable card ve `Locked Tokens` düğme listesi.
  - Satır 268-632: üç adımlı Add Token wizard'ı (`Scan & Select -> PIN -> Verify & Save`; token açıkken otomatik taranır, Detect düğmesi yok).
  - Satır 636-640: ortak `MfaReVerificationModal`.
  - Satır 698-715: persisted selection, runtime configuration, admin authorization ve key-state yükleme.
  - Satır 737-820: fresh MFA + confirmation phrase + audit ile key re-enable.
  - Satır 844-920: remove, fresh MFA, configuration clear ve worker PIN zeroize.
  - Satır 1035-1221: wizard save ve WebCrypto PIN provision.
  - Satır 1364-1468: mevcut selection save ve opsiyonel PIN provision.
- `src/SealForge.Web/Components/Pages/Admin/Users/Index.razor`
  - Satır 174-213: istenen tablo kompozisyonu: `MudPaper Class="mb-8"`, `MudTable Hover="true" Striped="true"`, non-dense varsayılan satırlar ve `MudTablePager PageSizeOptions="new int[] { 10, 25, 50, 100 }"`.
  - Satır 216-351: Details düğmesinden açılan `MudOverlay` + geniş `MudPaper` + `MudTabs` örneği.
- `src/SealForge.Web/wwwroot/app.css`
  - Satır 949-952: User details tab panelleri için mevcut spacing yaklaşımı.
  - Satır 1045-1049: `sf-dialog-card-xl` mevcut modal genişliği. Token details için key-access tablosunu sıkıştırmamak amacıyla ayrı, daha geniş bir sınıf önerilir.
  - Satır 1051-1053: `sf-empty-state` mevcut boş durum yardımcı sınıfı.
- `src/SealForge.Application/Interfaces/ITokenConfigurationService.cs`
  - `TokenSelection` şu anda `SlotId`, `TokenLabel`, `CertificateLabel`, `CertificateThumbprint` ve `SourceLib` taşır.
  - `GetSelectionAsync` V1'de `TokenLabel` değerini persisted configuration'dan doldurmaz; tablo bu alanı varsaymamalı ve eksik değeri `—` göstermelidir.
- `src/SealForge.Application/Dtos/TokenSlotsResponse.cs`
  - Tarama modelinde slot, label, serial, manufacturer, source library, certificate bilgisi ve `TokenSlotStatus` bulunur.
  - Bu alanların tamamı persisted selection'da yoktur. Details view mevcut persisted veriyi göstermeli; henüz taranmamış/kalıcı olmayan alanları uydurmamalıdır.
- `src/SealForge.Domain/Entities/KeyAccessState.cs`
  - State; `KeyInstanceId`, `DisplayName`, `IsLocked`, `CanSign`, sanitized summary, lock/re-enable zamanları ve re-enable actor bilgisini taşır.
  - `RawDetails` hiçbir zaman UI'a açılmamalıdır.
  - `ReEnableConfirmationPhrase` exact-match sözleşmesidir.

## 4. Önerilen sayfa yapısı

İsimler aşağıdaki gibi önerilen render fragment/component isimleridir. İlk implementasyonda bunların ayrı `.razor` dosyalarına çıkarılması zorunlu değildir; davranış riskini düşük tutmak için önce `Tokens/Index.razor` içinde bölümlenmiş markup olarak uygulanabilir.

```text
Tokens/Index.razor
└── div.sf-token-page[data-testid=admin-tokens-page]
    ├── Page header
    │   ├── Admin — Tokens
    │   ├── short explanatory copy
    │   └── Add Token button
    ├── OperationMessage
    ├── if no configured token
    │   └── TokenEmptyState
    │       ├── warning/empty message
    │       └── Add Token CTA
    ├── if token configured
    │   └── ConfiguredTokenTable
    │       ├── MudPaper (mb-8)
    │       ├── MudTable (Hover + Striped, non-dense)
    │       ├── TokenStatusChip cells
    │       ├── Details row action
    │       └── MudTablePager
    ├── if details selected
    │   └── TokenDetailsOverlay
    │       ├── title + selected token identity + close
    │       ├── details-level OperationMessage
    │       └── MudTabs
    │           ├── General tab
    │           ├── Key access tab
    │           └── Actions tab
    ├── if Add Token requested
    │   └── existing five-step Add Token wizard
    └── MfaReVerificationModal
```

### 4.1 Sayfa başlığı ve üst aksiyon

- Başlık ve açıklama mevcut sayfa ile aynı hiyerarşiyi korur.
- Açıklama `Select the single PKCS#11 token...` metnini, tablo ve details akışını anlatacak şekilde güncelleyebilir: token satırından `Details` açıldığı, worker health ayrıntısının Health sayfasında kaldığı belirtilir.
- V1'de token configured ise `Add Token` disabled kalır ve mevcut tooltip korunur: yeni token eklemek için önce mevcut seçim kaldırılmalıdır.
- V2'de bu disabled kuralı kaldırılır veya ürünün izin verdiği token limitine bağlanır; tablo markup'ı değişmez.

### 4.2 Token yokken empty state

Configured selection yoksa ana içerik yalnızca temiz bir empty state göstermelidir:

```text
┌─────────────────────────────────────────────────────────────┐
│ No token configured                                         │
│                                                             │
│ No signing token is configured yet. Use “Add Token” to      │
│ connect, scan, and select a PKCS#11 token.                  │
│                                                             │
│                                  [ + Add Token ]            │
└─────────────────────────────────────────────────────────────┘
```

- Mevcut `tokens-empty` test id korunur.
- `KeyAccessState` tablosu bu durumda sayfanın altında detached section olarak gösterilmez. Böylece owner'ın istediği "key access details tab içinde" kuralı delinmez.
- `_keyStates` içinde orphan kayıtlar varsa bunları sayfaya ikinci bir yönetim yüzeyi olarak eklemek yerine, implementasyon kararı olarak detay/diagnostic mesajı ayrıca ele alınmalıdır. V1 empty state'ini kalabalıklaştırmamak önceliklidir.
- Add wizard açıldığında mevcut beş adım ve mevcut wizard test id'leri değişmeden kalır.

## 5. Configured token tablosu

### 5.1 Kabuk ve yoğunluk

Tablo Users sayfasının görsel referansını doğrudan izlemelidir:

```razor
<MudPaper Class="mb-8" data-testid="tokens-table">
    <MudTable Items="@_tokenRows" Hover="true" Striped="true">
        ...
        <PagerContent>
            <MudTablePager PageSizeOptions="new int[] { 10, 25, 50, 100 }" />
        </PagerContent>
    </MudTable>
</MudPaper>
```

- `Dense` parametresi verilmez.
- `pa-4` ile tabloyu daraltmak yerine Users sayfasındaki geniş `MudPaper` yüzeyi kullanılır.
- Satırların hover ve striped davranışı korunur.
- Bir satırda aksiyon düğmesi dışında tüm alanlar read-only özetlerdir.
- Küçük viewport'ta her `MudTd` için `DataLabel` kullanılmalıdır; yatay taşma için thumbprint ve source library kod blokları `overflow-wrap: anywhere` ile güvenli şekilde kırılmalıdır.

### 5.2 V1 tablo satır modeli

Tablo doğrudan `_persistedSelection` gibi tekil bir nullable nesneye bind edilmemelidir. Önerilen presenter/view-model şekli aşağıdaki alanları listede taşır:

- `RowKey`: V1 için selection alanlarından türetilen geçici anahtar; V2'de kalıcı token configuration ID ile değiştirilir.
- `SlotId`.
- `TokenLabel` veya fallback olarak `CertificateLabel`.
- `CertificateLabel`.
- `CertificateThumbprint`.
- `SourceLib`.
- `PinState`: `Provisioned`, `Not provisioned`, `Zeroized/needs reprovision` veya `Unavailable`.
- `KeyAccessState`: `Healthy`, `Soft-locked` veya `Unknown`.
- `LockedCount`: V1'de key-state listesinden türetilir.
- `Details` action için row referansı.

V1 persisted modelinde `Serial` ve `Manufacturer` bulunmadığı için bu alanlar tabloya eklenmemelidir. Yeni bir worker scan sonucu gerçekten elde edilirse Details içinde gösterilebilir; persisted selection'dan değer uydurulmaz.

### 5.3 Önerilen kolonlar

Tablonun genişliğini koruyan altı kolon önerilir:

1. **Token / certificate**
   - Birinci satır: certificate label, yoksa token label.
   - İkinci satır: varsa token label veya kısa certificate thumbprint özeti.
   - Hem label hem thumbprint'i ayrı kolonlara bölmek yerine kimlik bilgileri tek hücrede gruplanır.
2. **Slot**
   - `SlotId` invariant format ile gösterilir.
3. **Source library**
   - `SourceLib` code style ile gösterilir; uzun path responsive görünümde kırılabilir.
4. **PIN**
   - Renkli `MudChip T="string"` veya eşdeğer kısa status: `Provisioned`, `Not provisioned`, `Needs attention`, `Unavailable`.
   - PIN'in kendisi veya secret path'i gösterilmez.
5. **Key access**
   - `Healthy` / `Soft-locked` / `Unknown`.
   - Soft-lock varsa `1 locked` gibi sayısal özet eklenebilir; ayrıntı tab içine bırakılır.
6. **Actions**
   - Users sayfasındaki biçimde, `Visibility` icon'lu `Details` düğmesi.
   - `Remove` ve `Save` burada bulunmaz; bunlar details card içindeki Actions tabına aittir.

Bu kolon seti bir satırı bugün rahatça taşır ve V2'de yeni satırlar eklendiğinde aynı tarama mantığıyla çalışır. Certificate thumbprint birincil tablo kolonu olmadığı için uzun SHA-1 değerleri tabloyu daraltmaz; tam değer General tab'da gösterilir.

### 5.4 Status precedence önerisi

Worker health verisi asenkron geldiği için tablo status'ları aşağıdaki sırayla değerlendirilmelidir:

- Worker response transport olarak ulaşılamıyorsa `Unavailable`.
- PIN zeroize edilmiş veya lifecycle reason yeniden provision gerektirdiğini belirtiyorsa `Needs attention`.
- Encrypted PIN blob mevcut ve worker `PinConfigured` bildiriyorsa `Provisioned`.
- Selection var fakat encrypted blob/PIN configured değilse `Not provisioned`.
- Key state listesinde ilgili kilitli kayıt varsa `Soft-locked`; kilitli kayıt yok ve erişim bilgisi mevcutsa `Healthy`.
- Veri henüz yüklenmediyse `Loading`; veri yokluğu hiçbir zaman otomatik olarak `Healthy` sayılmamalıdır.

Bu mapping, mevcut `HardwareTokenStatusResponse` alanları (`PinConfigured`, `EncryptedPinBlobPresent`, `PinZeroized`, `PinPersistenceEnabled`, `PinLifecycleReason`) ve `_keyStates` üzerinden oluşturulabilir. İlk render'da worker status yüklenirken skeleton/progress gösterilmesi, yanlış bir sağlıklı durum chip'inden daha güvenlidir.

## 6. Token details card ve MudTabs

### 6.1 Açılış davranışı

- `Details` düğmesi satırın tamamını tıklanabilir yapmaz; açık bir action düğmesi kullanılır.
- Açılışta seçilen row state'e alınır ve mevcut global operation message, Users details modalındaki gibi card içinde raporlanır.
- Soft-locked state varsa varsayılan aktif sekme `Key access` olabilir; sağlıklı tokenlarda `General` sekmesi açılır. Bu, kilitli token için admin'in kritik recovery UI'ını aramasını önler.
- Modal kapanınca seçili row, re-enable confirmation phrase ve PIN input state'i temizlenir. Page table arka planda aynı selection ile kalır.
- Önerilen genişlik `min(96vw, 980px)` civarıdır; `sf-dialog-card-xl` mevcut 600-700px aralığında key-state kolonlarını sıkıştırabileceği için token details için ayrı `sf-token-details-dialog` sınıfı önerilir.
- Mobilde card tam genişliğe yaklaşmalı; sekme başlıkları taşmamalı, tab içindeki tablolar `DataLabel` ile okunabilir kalmalıdır.

Önerilen yapı:

```razor
<MudOverlay Visible="true" DarkBackground="true">
    <MudPaper Class="pa-6 sf-token-details-dialog">
        <div class="d-flex align-center justify-space-between mb-4">
            <div>
                <MudText Typo="Typo.h5">Token Details</MudText>
                <MudText Typo="Typo.body2" Class="mud-text-secondary">
                    @SelectedTokenDisplayName
                </MudText>
            </div>
            <MudIconButton Icon="@Icons.Material.Filled.Close"
                           aria-label="Close token details" />
        </div>

        <MudTabs Rounded="true" Elevation="0" Class="sf-token-details-tabs">
            <MudTabPanel Text="General">...</MudTabPanel>
            <MudTabPanel Text="Key access">...</MudTabPanel>
            <MudTabPanel Text="Actions">...</MudTabPanel>
        </MudTabs>
    </MudPaper>
</MudOverlay>
```

`MudTabs` kullanımı Users page'deki mevcut details pattern'iyle aynı tutulur. Tab panelleri arasında yeterli üst spacing olmalı; mevcut `.sf-user-details-tabs .mud-tabs-panels` yaklaşımı token-specific class'a genellenebilir.

### 6.2 General tab

General tab yalnızca metadata ve durum özeti içermelidir; yazılabilir form gibi görünmemelidir.

```text
General
─────────────────────────────────────────────────────────────
[Healthy / Needs attention / Unavailable status alert]

Slot                         0
Certificate label            Code Signing Certificate
Certificate thumbprint      ABCD…1234  (full value selectable)
Source library               /usr/lib/pkcs11/libeToken.so
Token label                  Hardware token label, if reported
Serial                       — when not present in persisted selection

PIN state                    [Provisioned]
PIN storage                  Encrypted worker flow
PIN persistence              Enabled / Disabled
Last status                  worker checked-at value, if available
```

Kurallar:

- Mevcut `TokenSelection` alanları read-only `MudTextField` veya label/value grid ile gösterilir.
- Full thumbprint `code` biçiminde, görsel olarak kırılabilir ama kopyalanabilir olmalıdır.
- `SourceLib` path'i gösterilebilir; PIN secret path'i gösterilmez.
- PIN durumu metadata özeti olarak gösterilir. PIN provision/re-provision input'u bu sekmeye konmaz; Actions tabında tutulur.
- Worker status unavailable ise warning alert gösterilir ve değerler `Unknown`/`—` olarak kalır.
- Health sayfasındaki ayrıntılı module/tool/certificate teşhisi burada kopyalanmaz; kısa `View Token Health` link'i mevcut davranış gibi korunabilir.

### 6.3 Key access tab

Key-access içeriğinin tamamı bu sekmede kalmalıdır. Sayfanın altında ikinci bir `Token key access` card'ı veya ayrı `Locked Tokens` listesi render edilmemelidir.

```text
Key access                                      [1 locked]
Review sanitized key-access state. Re-enable requires fresh MFA
and the exact confirmation phrase.

┌──────────────────────────────────────────────────────────────┐
│ Display Name │ Key Instance │ State │ Can sign │ Summary     │
│ Default key  │ worker-…     │ LOCKED│ No       │ PKCS#11 …   │
│                                              [Review]         │
└──────────────────────────────────────────────────────────────┘

[Re-enable selected key]  ← yalnızca kilitli row Review seçilince
┌──────────────────────────────────────────────────────────────┐
│ Re-enable Token: Default key                                 │
│ ⚠ Fresh MFA verification is required / session is stale      │
│ Confirmation phrase [____________________________________]    │
│ Required phrase: I verified this and approve resuming signing│
│                                      [Re-enable Token]        │
└──────────────────────────────────────────────────────────────┘
```

Önerilen key-state kolonları:

- `Key Instance`.
- `Display Name`.
- `State`: `Locked` veya `Available` chip/text.
- `Can sign`.
- `Sanitized Summary`.
- `Locked At`.
- `Re-enabled By`.
- Son kolon olarak yalnızca kilitli satırda `Review` action.

Mevcut `_keyStates` tablosu modal genişliği sayesinde bu bilgileri koruyabilir; mobilde her hücre `DataLabel` ile stack olur.

Re-enable davranışı:

- `_selectedKeyState` yalnızca bu tab içindeki `Review` action ile seçilir.
- `ReEnableConfirmationPhrase` exact-match kuralı korunur.
- Admin session MFA-authenticated değilse button disabled ve warning alert görünür.
- MFA authenticated fakat fresh değilse card fresh MFA gereksinimini açıklar; `MfaReVerificationModal` açılır.
- İşlem öncesi ve core execution sırasında mevcut authorization re-check'leri korunur.
- Başarılı re-enable sonrasında audit kaydı oluşturulur, state tablosu refresh edilir, selected state ve phrase temizlenir.
- `RawDetails` hiçbir zaman tabloya, card'a veya audit payload'ına taşınmaz; yalnızca sanitized summary gösterilir.
- Sağlıklı state'te tablo mevcutsa gösterilir; hiç key state yoksa ortalanmış `No key access incidents recorded.` empty state kullanılır. Re-enable card hiç render edilmez.

### 6.4 Actions tab

Actions tab üç ayrı görsel bölüme ayrılır. Böylece metadata, secret işlemi ve destructive action birbirine karışmaz.

```text
Actions

Selection
─────────────────────────────────────────────────────────────
Selection is persisted to runtime_config for the worker.
Environment values continue to override database values.
                                            [Save selection]

Worker PIN
─────────────────────────────────────────────────────────────
Current state: [Provisioned / Not provisioned / Needs attention]
PIN input (optional secret; never written to runtime_config)
[______________________________________________]
The browser encrypts the PIN before the worker receives it.
                                  [Provision / re-provision PIN]

Danger zone
─────────────────────────────────────────────────────────────
Removing clears the persisted selection and zeroizes the worker PIN.
This action requires a fresh MFA-authenticated admin session.
                  [Remove token] [Cancel] / [Confirm remove]
```

Aksiyon sözleşmeleri:

- **Save selection:** Mevcut metadata'yı `ITokenConfigurationService.SaveSelectionAsync` üzerinden kaydetme davranışını korur ve fresh MFA enforcement'ını kaybetmez. Başarı/başarısızlık mesajı details card içinde gösterilir.
- **Provision / re-provision PIN:** PIN input'u için mevcut WebCrypto sözleşmesi (`tokenPinHasInput`, `encryptPinFromInput`, `WorkerPinSecretService`) yeniden kullanılır. Input, component kapanınca, cancel olunca ve işlem tamamlanınca temizlenir.
- **Save + PIN davranışının ayrıştırılması:** Mevcut `SaveSelectionAsync` isteğe bağlı PIN input'u da işliyor. Yeni görselde kullanıcıya iki ayrı düğme sunulacaksa implementation sırasında ortak encrypted-PIN helper çıkarılmalı veya mevcut akış açıkça `Save selection and provision PIN when entered` şeklinde etiketlenmelidir. İki düğmenin aynı PIN operation'ını iki kere tetiklemesine izin verilmemelidir.
- **Remove token:** Mevcut iki tıklamalı arm/confirm akışı korunur. Confirm sonrası fresh MFA yoksa modal açılır; configuration clear ve worker PIN zeroize sonuçları tek bir card message ile raporlanır. Başarıda details card kapanır, table empty state'e döner.
- `Remove token` hiçbir zaman table row action kolonuna taşınmaz; yanlışlıkla tetiklenme riskini azaltmak için Details > Actions > Danger zone içinde kalır.

## 7. Durum kompozisyonları

### 7.1 Healthy + PIN provisioned

Table row:

```text
Token / certificate       Code Signing Certificate
Slot                      0
Source library            /usr/lib/pkcs11/libeToken.so
PIN                       [Provisioned]
Key access                [Healthy]
Actions                   [Details]
```

Details açılışı `General` tabında olur. General'da success status alert, `PIN state: Provisioned` ve `PIN persistence: Enabled/Disabled` kısa özetleri görünür. Key access tabı temiz/healthy tablo veya incident empty state gösterir. Actions tabı açık olsa bile danger zone collapsed/alt bölüm olarak kalır.

### 7.2 Healthy + PIN yok

Table row'da PIN chip `Not provisioned` ve warning rengi kullanılır; key access `Healthy` kalabilir, çünkü PIN yokluğu key soft-lock ile aynı durum değildir.

General tab:

```text
[Warning] PIN is not provisioned. Signing cannot continue until the
worker receives an encrypted PIN, if the token requires one.
```

Actions tabındaki Worker PIN bölümü input'u ve `Provision / re-provision PIN` düğmesini öne çıkarır. PIN plaintext, mevcut runtime configuration veya table markup'ında görünmez.

### 7.3 Soft-locked

Table row'da Key access chip `Soft-locked` ve mümkünse `1 locked` özeti görünür. Details varsayılan olarak `Key access` tabını açar. Tab üstünde warning alert, sanitized summary ve kilitli satır bulunur.

- Re-enable card, yalnızca `Review` seçilince gösterilir.
- MFA freshness ve exact confirmation phrase zorunlulukları card içinde açıkça anlatılır.
- `General` tabı token metadata'sını göstermeye devam eder; soft-lock bilgisi burada yalnızca kısa status alert olarak tekrarlanabilir, ayrıntı kopyalanmaz.
- Actions tabında Remove/Save durur; soft-lock recovery ile destructive action aynı panelde birleştirilmez.

### 7.4 PIN provisioned but zeroized / needs attention

PIN chip `Needs attention` olur; `PinZeroized` veya `PinLifecycleReason` ile açıklanan güvenli, sanitized kısa metin General ve Actions bölümlerinde gösterilir. Actions > Worker PIN bölümü re-provision düğmesini primary/warning emphasis ile sunar.

Bu state `Healthy` olarak maskelenmez. PIN storage mode veya lifecycle reason secret path/raw detail içeriyorsa UI'a taşınmadan sanitize edilmelidir.

### 7.5 Worker unavailable / status loading

- İlk render'da status query bitene kadar `PIN: Loading` ve `Key access: Loading` gösterilebilir.
- Transport failure'da `Unavailable` chip ve kısa warning kullanılır.
- Status unavailable iken mevcut persisted metadata table'da kalabilir; sadece operasyonel status unknown olur.
- Kullanıcı yine Details açıp metadata'yı ve Remove gibi local configuration aksiyonlarını görebilir, ancak health-dependent provision/re-enable aksiyonları authorization/worker kontrolü ile fail-safe disabled/error state'e düşmelidir.

## 8. Mevcut layout'tan geçiş planı

### Adım 1 — View state ve row presenter

- `_persistedSelection` korunur ancak table'a doğrudan bind edilmez.
- `_tokenRows` veya eşdeğer `IReadOnlyList` presenter state'i eklenir; V1'de selection varsa tek row, yoksa boş list olur.
- Worker status ilk page load sırasında alınır. Mevcut `WorkerTokenStatusService` zaten page'e inject edilmiştir; wizard'a özel `_wizardHealth` ile table status state'i ayrıştırılmalıdır.
- `_keyStates` yükleme korunur; V1'de selected token için tek worker/key context kullanılır.
- Loading, unavailable ve stale status için ayrı view state tutulur; eksik veri healthy varsayılmaz.

### Adım 2 — Ana selection formunu tabloyla değiştirme

- `Index.razor` satır 65-137 arasındaki full-width `tokens-selection-form` çıkarılır.
- Yerine Users referansını izleyen `tokens-table` `MudPaper` + `MudTable` eklenir.
- `tokens-empty` ve `tokens-empty-add` no-selection akışında korunur.
- Table `Details` action'ı selected row state'ini set eder ve details overlay'i açar.
- Save, PIN ve Remove button'ları table'dan çıkarılır; böylece ana liste yalnızca tarama/gezinti yüzeyi olur.

### Adım 3 — Details overlay ve sekmeler

- `selectedTokenRow` / `showDetails` state'i eklenir.
- Users sayfasındaki `MudOverlay` + `MudPaper` + close header pattern'i kopyalanır.
- General tab ile mevcut read-only metadata alanları taşınır.
- Key access tabına mevcut satır 157-200 tablosu taşınır.
- Mevcut satır 203-251 re-enable card'ı aynı tab içinde, selected locked row sonrasında gösterilir.
- Satır 253-265 `Locked Tokens` button listesi silinir; işlevi key-state row içindeki `Review` action'ı üstlenir.
- Page-level `_keyMessage` yerine details-level message öncelikli gösterilir; page global message yalnızca details kapalıyken wizard veya page operation mesajları için kullanılır.

### Adım 4 — Actions tab ve secret işlemleri

- Mevcut save selection handler'ı Actions tabına taşınır.
- Mevcut `token-pin-input` alanı Actions > Worker PIN bölümüne taşınır; data-testid yeni bağlama göre yeniden adlandırılabilir fakat WebCrypto input id'si ile JS contract aynı anda güncellenmelidir.
- PIN provision/re-provision için mevcut wizard PIN akışıyla ortak helper kullanılır.
- Remove button, confirm/cancel state ve zeroize sonucu Danger zone'a taşınır.
- Details kapanışında PIN input ve confirmation phrase temizlenir.

### Adım 5 — Wizard davranışını sabit tutma

- Satır 268-632 wizard'ın beş adımı korunur.
- `tokens-add`, `tokens-empty-add`, `tokens-add-wizard`, `tokens-wizard-connect-guide`, `tokens-wizard-detect`, `tokens-wizard-detected-list`, `tokens-wizard-select-list`, `tokens-wizard-pin`, `tokens-wizard-save` gibi mevcut wizard test id'leri korunmalıdır.
- Wizard save başarılı olduğunda table refresh edilir; mevcut selection tek row olarak görünür ve details otomatik açılmaz.
- V1 `Add Token` disabled kuralı değişmez.

### Adım 6 — Test kontratlarının güncellenmesi

Gerçek mevcut baseline gözlemi:

- `tests/SealForge.Tests/HardwareTokenStatusUiContractTests.cs` satır 129-159 içindeki `TokensPage_AlwaysRendersSingleTokenAddButtonAndFiveStepWizard` şu anda Add button ve beş adımlı wizard'ı doğruluyor.
- Bu dosyada mevcut çalışma ağacında `tokens-selection-form`, `tokens-empty`, `tokens-key-access-states`, `tokens-remove` veya `tokens-reenable-card` için doğrudan assertion bulunmuyor. Kaynakta bu test id'leri var, fakat test değişikliği planı mevcut dosyada olmayan assertion'lara dayandırılmamalıdır.
- `tests/SealForge.Tests/UiLayoutSeparationTests.cs` satır 228-255 Tokens page'in default `MainLayout` kullandığını doğrular; page type/path korunursa değişmemelidir.
- `tests/SealForge.Tests/SecurityAuthTests.cs` satır 832-840 Tokens page üzerinde `[Authorize]` bulunduğunu doğrular; değişmemelidir.

Önerilen yeni/uyarlanmış bUnit kapsamı:

- no selection: `tokens-empty` ve tek Add CTA görünür; configured table/details/key-access detached section görünmez.
- configured selection: `tokens-table`, bir row, doğru slot/source/certificate özeti ve `Details` action görünür.
- Details açılışı: `MudTabs`, `General`, `Key access`, `Actions` panelleri ve close action görünür.
- General: thumbprint/source/PIN status metadata'sı; PIN plaintext veya secret path bulunmaz.
- healthy key access: key-state tabında clean state/empty state; re-enable card görünmez.
- soft-locked key access: row state `Locked`, `Review` action ve seçildikten sonra `tokens-reenable-card` details tabı içinde görünür; detached `tokens-locked-tokens` listesi görünmez.
- stale MFA: re-enable, save veya remove aksiyonu doğru MFA re-verification modal akışını açar.
- remove: ilk tıklama confirm state'i, ikinci tıklama clear + zeroize ve empty state'e dönüş.
- PIN: no-PIN ve provisioned status mapping; input hiçbir zaman markup'a plaintext değer olarak yazılmaz.
- wizard regression: mevcut beş adım ve mevcut wizard assertions aynen korunur.

Yeni test id önerileri:

- `tokens-table` — configured table wrapper.
- `tokens-table-row` — row veya row key ile ayrıştırılabilir.
- `tokens-details-overlay` — details card overlay.
- `tokens-details-tabs` — MudTabs.
- `tokens-details-general` — General panel.
- `tokens-details-key-access` — Key access panel.
- `tokens-details-actions` — Actions panel.
- `tokens-pin-state` — table veya General status chip.
- `tokens-pin-provision` — provision/re-provision button.
- `tokens-details-close` — close button.

Mevcut `tokens-remove`, `tokens-remove-cancel`, `tokens-save` ve `tokens-reenable-card` id'leri davranış testlerinde yararlıysa korunabilir; yalnızca DOM konumları değişir. Testler kaynak string scan yerine bUnit render/interaction davranışını doğrulamalıdır.

## 9. Multi-token readiness (V2)

### 9.1 Şimdiden doğru yapılması gerekenler

- Table `Items` kaynağı list olmalı; `if (_persistedSelection is not null)` yalnızca V1 adapter/presenter seviyesinde kalmalı.
- Details state selected row/model üzerinden tutulmalı; `_persistedSelection` global singleton gibi component UI'sına dağılmamalı.
- `Details`, `Save`, `Remove` action'ları seçilen row key'i almalı. Handler'lar implicit "current token" yerine explicit selection kullanmaya hazırlanmalı.
- PIN state, key access summary ve health status row'a ait alanlar olarak hesaplanmalı.
- Modal kapandığında yalnızca selected row temizlenmeli; table listesi korunmalı.
- Table pager şimdiden `10/25/50/100` seçenekleriyle bırakılmalı.

### 9.2 V2 backend/data ön koşulları

- Mevcut runtime configuration anahtarları (`token.selected_slot`, `token.selected_label`, `token.selected_thumbprint`, `token.source_lib`) global singleton seçim içindir. Çoklu token için collection/identity tabanlı configuration modeli gerekir.
- `KeyAccessState` mevcut haliyle doğrudan token configuration ID taşımıyor. V2'de token başına key state ayrımı eklenmeden aynı key-state satırını her token details modalında göstermek yanlış olur.
- `RowKey` olarak source path + slot + thumbprint yalnızca V1 geçiş anahtarı olabilir; kalıcı V2 ID ile değiştirilmelidir.
- `ITokenHealthProvider` şimdiden `IReadOnlyList<TokenHealthSnapshot>` döndürüyor ve V1'de en fazla bir snapshot içeriyor. Ancak `TokenHealthSnapshot` içine token identity/row key eklenmeden snapshot'lar güvenilir şekilde tablo satırlarına eşlenemez.
- Worker token inventory zaten `IReadOnlyList<TokenSlotInfo>` döndürür. V2 persisted configuration ile inventory eşleştirme kuralları ayrıca tanımlanmalıdır; yalnızca array index kullanılmamalıdır.

### 9.3 V2 UI'da değişecekler

- `Add Token` disabled olmak yerine yeni token eklemeye açılır; mevcut token satırları korunur.
- Table aynı kolonları kullanır; satır sayısı arttığında pager ve gerekirse search/filter eklenir.
- Details overlay selected row'a göre açılır; aynı anda tek details card açık kalır.
- Remove yalnızca seçilen token row'unu etkiler.
- PIN provision/re-provision ve key re-enable yalnızca seçilen token context'iyle çalışır.
- Key access tabındaki table per-token state'i gösterir; cross-token locked summary ayrıca global health ekranına ait kalır.
- V2, her token için bağımsız PIN state ve worker status göstermelidir; tek bir global `PinConfigured` değeri tüm satırlara kopyalanmamalıdır.

## 10. Kapsam dışında bırakılanlar

- Bu görevde `src/` veya `tests/` dosyası değiştirilmez.
- Bu görevde yeni domain entity, EF migration veya API endpoint tasarlanmaz; V2 veri gereksinimleri yalnızca ön koşul olarak listelenmiştir.
- Health page'in ayrıntılı module/tool/certificate kartları Tokens page'e kopyalanmaz.
- Add Token wizard'ın Scan & Select/PIN/Verify & Save adımlarının ürün davranışı yeniden tasarlanmaz; yalnızca yeni details/table yüzeyiyle entegrasyonu tanımlanır.
- CSS theme token'ları, color palette veya global MudBlazor theme değişmez. Gerekirse yalnızca token details genişliği ve tab spacing için semantik sınıflar eklenir.

## 11. Owner inceleme kararları

İmplementasyona geçmeden önce aşağıdaki önerilerin onaylanması beklenir:

1. Details akışının Users sayfasındaki gibi `MudOverlay` içinde geniş card olarak uygulanması.
2. Soft-locked token açıldığında default tab'ın `Key access` olması.
3. PIN re-provision'ın Actions tabında Save selection'dan ayrı görsel bölüm ve ayrı kullanıcı aksiyonu olması; aynı WebCrypto/worker güvenlik sözleşmesinin yeniden kullanılması.
4. KeyAccessState tablosunun ve re-enable card'ın page-level detached section olmaktan çıkarılıp yalnızca Key access tabında yaşaması.
5. V1 table row'unun yalnızca persisted selection'da gerçekten bulunan alanları göstermesi; serial/manufacturer gibi scan-only alanların uydurulmaması.
6. `tokens-empty` empty state'inin no-token ekranında tek ana içerik olarak kalması ve mevcut Add Token CTA'sının korunması.

Bu kararlar onaylandıktan sonra ayrı bir development task açılarak markup/state refactor ve bUnit kontratları uygulanabilir.
