# INSTALL.md — Οδηγός εγκατάστασης ProductionAgent (για AI agents & διαχειριστές)

Αυτό το έγγραφο περιγράφει τα ακριβή, επαληθευμένα βήματα για να εγκαταστήσετε, να ρυθμίσετε και να επαληθεύσετε το **ProductionAgent** σε ένα νέο μηχάνημα από το Git repository.

---

## 1. Αρχιτεκτονική & Αυστηροί Κανόνες Ασφαλείας (Διαβάστε πριν ξεκινήσετε)

Το σύστημα αποτελείται από 3 projects (`ProductionAgent.sln`):
- `src/Contracts` — κοινά μοντέλα, κατάλογος αποθηκών/queries και AST πολιτικές ασφαλείας SQL (`SavedQueryPolicy`, `GeneratedQueryPolicy`).
- `src/Server` — ASP.NET Core web εφαρμογή, REST API, UI και επικοινωνία με OpenAI Responses API.
- `src/Connector` — worker / Windows Service που τρέχει στο εταιρικό δίκτυο και κάνει **μόνο εξερχόμενα** HTTP/HTTPS αιτήματα προς τον Server.

**Κανόνες που ΔΕΝ παραβιάζονται:**
1. **Διαχωρισμός διαπιστευτηρίων:**
   - Το `AI__ApiKey` και `AI__Model` αποθηκεύονται **μόνο στον Server**. Ποτέ στον Connector.
   - Το `Sql__ConnectionString`, το SQL username/password, `CompanyId` και `FiscalYearId` αποθηκεύονται **μόνο στον Connector**. Ποτέ στον Server.
2. **Μην εφευρίσκετε secrets ή IDs:**
   - Το `Security__UserKey` και το `Security__ConnectorKey` πρέπει να είναι **διαφορετικά**, τυχαία strings τουλάχιστον **32 χαρακτήρων**.
   - Τα `CompanyId` και `FiscalYearId` είναι τα εσωτερικά IDs της βάσης (εντοπίζονται από το query `inspect-scopes` στο `CMPTRADES`), **όχι** κατ' ανάγκη το ημερολογιακό έτος.
   - Μην ζητάτε και μην γράφετε πραγματικούς κωδικούς ή API keys σε committed αρχεία (`.gitignore` εξαιρεί `.local/`, `*.dpapi*`, `appsettings.Local.json`, `deploy/`, `bin/`, `obj/`, `App_Data/`).
3. **Read-Only πρόσβαση βάσης:** Ο SQL λογαριασμός του Connector πρέπει να έχει **μόνο `SELECT`** στους απαραίτητους πίνακες/views, συν `VIEW DEFINITION` για συγχρονισμό σχήματος. Το `ApplicationIntent=ReadOnly` δεν αντικαθιστά τα δικαιώματα της βάσης.
4. **Όχι αυτόματο fallback σε demo:** Η ζωντανή εκκίνηση (`START.cmd`) αποτυγχάνει επίτηδες αν δεν υπάρχει έγκυρη SQL σύνδεση. Το `START-DEMO.cmd` είναι μόνο για ρητή δοκιμή με συνθετικά δεδομένα.

---

## 2. Προαπαιτούμενα (Prerequisites)

- **Λειτουργικό σύστημα:**
  - Windows 10/11 ή Windows Server για χρήση των `SETUP-*.cmd`, `START.cmd`, Windows DPAPI (`*.dpapi`) και Windows Service (`ProductionAgentConnector`).
  - *(Ο Server μπορεί να τρέξει και σε Linux αν ρυθμιστεί με environment variables + HTTPS αντί DPAPI· ο Connector με `connector-settings.dpapi` απαιτεί Windows, ενώ με `appsettings.Local.json`/env vars τρέχει σε .NET 10).*
- **Για build & τοπική εκτέλεση από source (`START.cmd` / `START-DEMO.cmd`):**
  - [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`net10.0`)
  - [Node.js 18+](https://nodejs.org/) *(απαιτείται μόνο για `tests/integration.mjs`)*
  - Git
- **Για δημοσιευμένα binaries (`deploy/server` και `deploy/connector`):**
  - **.NET 10 ASP.NET Core Runtime** (`Microsoft.AspNetCore.App`) — απαιτείται και στα δύο μηχανήματα (ο Connector το χρησιμοποιεί μέσω `FrameworkReference`).
- **Πρόσβαση δικτύου & SQL:**
  - Εξερχόμενη πρόσβαση από τον Server προς `https://api.openai.com` (αν ενεργοποιηθεί το AI).
  - Πρόσβαση από τον Connector προς τον SQL Server (π.χ. `192.168.0.232:1433`, βάση `OdyKasidis24_db`) και εξερχόμενο HTTPS/HTTP προς το URL του Server.
  - Δικαιώματα SQL Server για το login του Connector:
    ```sql
    -- Στη βάση (π.χ. OdyKasidis24_db):
    GRANT VIEW DEFINITION ON DATABASE::[OdyKasidis24_db] TO [<sql_readonly_user>];
    -- Και SELECT στους πίνακες/views/schemas που θα ερωτώνται.
    ```

---

## 3. Βήμα 1 — Λήψη κώδικα, Build και Επαλήθευση (εκτελείται αυτόνομα από AI)

```powershell
git clone https://github.com/Xatzaras/ProductionAgent.git
cd ProductionAgent

# 1. Build & unit checks (χωρίς σύνδεση σε βάση ή AI)
dotnet build tests/Checks/Checks.csproj -m:1
dotnet tests/Checks/bin/Debug/net10.0/Checks.dll

# 2. Build Connector
dotnet build src/Connector/Connector.csproj -m:1

# 3. End-to-end integration tests (απαιτεί ελεύθερη τη θύρα 5197)
node tests/integration.mjs
```

Αναμενόμενο αποτέλεσμα: **0 warnings / 0 errors** στα builds, και όλα τα checks (`Checks.dll` και `integration.mjs`) να εμφανίσουν `PASS`.

> **Σημείωση:** Τα integration tests χρησιμοποιούν προσωρινό `Knowledge__Directory` στο temp folder και Demo mode, χωρίς να τροποποιούν το `.local/` ή τη βάση.

---

## 4. Σενάριο Α — Τοπική εγκατάσταση σε ένα Windows μηχάνημα (`START.cmd`)

Κατάλληλο για τοπικό σταθμό εργασίας ή δοκιμή απέναντι στην πραγματική SQL βάση.

### Βήμα Α1 — Ρύθμιση AI Key (Server Side)
> **Σημείωση για AI agent:** Το `SETUP-API.cmd` ζητά διαδραστικά (`Read-Host -AsSecureString`) το OpenAI key και Model ID. Ζητήστε από τον χρήστη να το εκτελέσει ο ίδιος (ή να δώσει τα στοιχεία με ασφαλή τρόπο).

```powershell
.\SETUP-API.cmd
```
- Εισάγετε το OpenAI API key και το Model ID (μοντέλο με υποστήριξη Responses API και Structured Outputs).
- Αποθηκεύεται κρυπτογραφημένο με Windows DPAPI στο `.local/server-settings.dpapi`.
- *(Προαιρετικό: αν παραλειφθεί, η εφαρμογή λειτουργεί κανονικά με τα κουμπιά έτοιμων ελέγχων, χωρίς ελεύθερη συνομιλία AI.)*

### Βήμα Α2 — Ρύθμιση SQL Connector (Connector Side)
> **Σημείωση για AI agent:** Το `SETUP-CONNECTOR.cmd` ζητά διαδραστικά SQL username/password, κάνει build τον Connector, τρέχει το `inspect-scopes` (`SELECT` στο `CMPTRADES` για `BZSECTION = 19`) και ζητά από τον χρήστη να διαλέξει τη σωστή γραμμή (`CompanyId` / `FiscalYearId`).

```powershell
.\SETUP-CONNECTOR.cmd
```
- Αν ο SQL Server χρησιμοποιεί self-signed / μη έμπιστο TLS πιστοποιητικό (σφάλμα `-2146893019`) **και** ο διαχειριστής έχει επιβεβαιώσει την ταυτότητα του server:
  ```powershell
  .\SETUP-CONNECTOR.cmd -TrustServerCertificate
  ```
- Τα SQL credentials αποθηκεύονται κρυπτογραφημένα (DPAPI για τον τρέχοντα Windows λογαριασμό) στο `deploy/connector/connector-settings.dpapi`.

### Βήμα Α3 — Εκκίνηση ζωντανής λειτουργίας
```powershell
.\START.cmd
```
- Χτίζει `Server` και `Connector` σε Release, επαληθεύει τη σύνδεση SQL και εκκινεί τοπικά στο `http://127.0.0.1:5188`.
- Εκτυπώνει το **User key** στην κονσόλα PowerShell. Κρατήστε το παράθυρο ανοιχτό (πατήστε `Enter` για τερματισμό).
- Ανοίξτε `http://127.0.0.1:5188` στον browser, συνδεθείτε με το **User key** και ελέγξτε:
  1. Η ένδειξη πάνω δεξιά να γίνει **`Connector συνδεδεμένος`**.
  2. Στο αριστερό μενού **`Εκπαίδευση LLM`** → **`Σχήμα βάσης και views`** να εμφανιστεί η απογραφή (`πίνακες`, `views`, `στήλες`, `σχέσεις`).

*(Για δοκιμή μόνο με συνθετικά δεδομένα χωρίς SQL/AI, εκτελέστε `.\START-DEMO.cmd` — το προσωρινό User key γράφεται στο `.local/demo-user-key.txt`.)*

---

## 5. Σενάριο Β — Παραγωγική εγκατάσταση (Server + Απομακρυσμένος Connector ως Windows Service)

Κατάλληλο όταν ο Server τρέχει σε κεντρικό host και ο Connector τρέχει μέσα στο δίκτυο της εταιρείας.

### Βήμα Β1 — Δημοσίευση (Publish) από το build machine
Βεβαιωθείτε ότι δεν τρέχει ήδη το `START.cmd` / `Server` / `Connector` (αλλιώς κλειδώνουν αρχεία DLL), και τρέξτε:
```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\scripts\publish.ps1
```
Παράγει δύο φακέλους:
- `deploy/server` — μένει στον δικό σας Server.
- `deploy/connector` — μεταφέρεται στο εταιρικό μηχάνημα (περιέχει μόνο τον Connector, **όχι** το `company-knowledge.md` ή το Server).

*(Προαιρετικά, για καθαρά ZIP χωρίς secrets/runtime δεδομένα, τρέξτε `pwsh -NoProfile -ExecutionPolicy Bypass -File .\scripts\package.ps1`.)*

### Βήμα Β2 — Στήσιμο Server Host
1. Εγκαταστήστε το **.NET 10 ASP.NET Core Runtime**.
2. Αντιγράψτε το `deploy/server` στον server (π.χ. `C:\ProductionAgent\server`).
3. Δημιουργήστε έναν μόνιμο εγγράψιμο φάκελο εκτός του `deploy/server` για αποθήκευση γνώσης και σχήματος (π.χ. `C:\ProductionAgentData\knowledge`), ώστε να μην χάνονται σε αναβαθμίσεις.
4. Ρυθμίστε HTTPS (TLS πιστοποιητικό) και τα environment variables (βλ. `config/server.env.example`):
   ```powershell
   $env:ASPNETCORE_URLS = 'https://0.0.0.0:5188'
   $env:AllowLocalHttp = 'false'
   $env:AllowedStoreIds = '1,4,6,7,8'
   $env:Security__UserKey = '<τυχαίο-κλειδί-τουλάχιστον-32-χαρακτήρων>'
   $env:Security__ConnectorKey = '<διαφορετικό-τυχαίο-κλειδί-τουλάχιστον-32-χαρακτήρων>'
   $env:AI__ApiKey = '<openai-api-key>'
   $env:AI__Model = '<model-id>'
   $env:Knowledge__Directory = 'C:\ProductionAgentData\knowledge'
   ```
   *(Για HTTPS στο Kestrel ορίστε επίσης `ASPNETCORE_Kestrel__Certificates__Default__Path` και `Password`, ή ρυθμίστε reverse proxy με ρητά trusted proxies.)*
5. Εκκινήστε τον Server μέσα από τον φάκελό του:
   ```powershell
   dotnet Server.dll
   ```

### Βήμα Β3 — Στήσιμο Connector Host (στην εταιρεία)
1. Εγκαταστήστε το **.NET 10 ASP.NET Core Runtime**.
2. Αντιγράψτε **μόνο** τα περιεχόμενα του `deploy/connector` (π.χ. `C:\ProductionAgent\connector`).
   - **ΠΡΟΣΟΧΗ:** Μην αντιγράψετε `*.dpapi`, `*.dpapi.tmp`, `appsettings.Local.json` ή `.local` από άλλο μηχάνημα (τα `.dpapi` είναι δεμένα με τον Windows χρήστη & υπολογιστή που τα έφτιαξε).
3. Ρυθμίστε τις παραμέτρους του Connector δίπλα στο `Connector.exe`:
   - Είτε αντιγράφοντας το `config/connector.example.json` ως `appsettings.Local.json`:
     ```json
     {
       "Connector": {
         "ServerUrl": "https://<server-domain-or-host>:5188",
         "Key": "<ίδιο-με-Security__ConnectorKey>",
         "Mode": "Sql",
         "StoreIds": "1,4,6,7,8",
         "AllowLocalHttp": false
       },
       "Sql": {
         "ConnectionString": "Server=192.168.0.232;Database=OdyKasidis24_db;User Id=<sql_user>;Password=<sql_pass>;Encrypt=true;TrustServerCertificate=false;Persist Security Info=false;Connect Timeout=8;",
         "CompanyId": 1,
         "FiscalYearId": 1
       }
     }
     ```
   - Είτε μέσω DPAPI (`connector-settings.dpapi`) τρέχοντας τη ρύθμιση κάτω από τον **ίδιο Windows λογαριασμό** που θα τρέχει το Windows Service.
4. Προστατέψτε τον φάκελο του connector με NTFS ACLs (δικαίωμα ανάγνωσης μόνο σε `Administrators` και τον service account).
5. Ελέγξτε τη σύνδεση SQL πριν την εγκατάσταση service:
   ```powershell
   .\Connector.exe --inspect-sql
   ```
   Πρέπει να επιστρέψει JSON με `"ok": true` και τα διαθέσιμα `CompanyId` / `FiscalYearId`.
6. Δοκιμάστε διαδραστικά `.\Connector.exe` και επιβεβαιώστε ότι στον Server εμφανίζεται **`Connector συνδεδεμένος`**. Σταματήστε με `Ctrl+C`.
7. Εγκαταστήστε ως Windows Service (από PowerShell **ως Administrator**):
   ```powershell
   .\scripts\install-connector-service.ps1 -ConnectorExe 'C:\ProductionAgent\connector\Connector.exe'
   Start-Service ProductionAgentConnector
   Get-Service ProductionAgentConnector
   ```

---

## 6. Αναβάθμιση / Επανεκκίνηση μετά από αλλαγές κώδικα

- **Τοπικά (`START.cmd`):**
  1. Σταματήστε το ανοιχτό παράθυρο του `START.cmd` (πατήστε `Enter`).
  2. Εκτελέστε ξανά `.\START.cmd`.
  3. Κάντε `Ctrl+F5` στον browser.
- **Απομακρυσμένα:** Ενημερώστε **και** το `deploy/server` **και** το `deploy/connector` (σταματώντας πρώτα το service `Stop-Service ProductionAgentConnector`, αντιγράφοντας τα νέα αρχεία χωρίς να διαγράψετε `connector-settings.dpapi` / `appsettings.Local.json`, και ξανά `Start-Service ProductionAgentConnector`), ώστε Server και Connector να έχουν την ίδια έκδοση του `Contracts` (`QueryCatalog`, `SavedQueryPolicy`, `GeneratedQueryPolicy`).

---

## 7. Συνηθισμένα Σφάλματα & Αντιμετώπιση

| Σύμπτωμα / Σφάλμα | Αιτία & Λύση |
|---|---|
| `MSB3027` / file lock στο `Contracts.dll` κατά το `publish.ps1` | Τρέχει ήδη το `START.cmd`, `Server.dll` ή `Connector.exe`. Σταματήστε τα και επαναλάβετε. |
| SQL σφάλμα `-2146893019` | Μη έμπιστο TLS πιστοποιητικό SQL Server. Προτιμήστε σωστό όνομα server + έμπιστο πιστοποιητικό, ή (με ρητή έγκριση διαχειριστή) `-TrustServerCertificate`. |
| Ο συγχρονισμός σχήματος αποτυγχάνει | Λείπει το δικαίωμα `VIEW DEFINITION` από τον SQL χρήστη (`GRANT VIEW DEFINITION ON DATABASE::[...] TO [...]`). |
| `Συμπληρώστε ακριβώς τις παραμέτρους...` ή `SQL #207/#208/#229` | Ελέγξτε στον Connector δικαιώματα `SELECT` και τρέχουσα έκδοση `Contracts` σε Server & Connector. |
| Αλλαγή ονόματος βάσης δεδομένων | Η προεπιλεγμένη βάση είναι `OdyKasidis24_db` (`SavedQueryPolicy.DatabaseName` στο `src/Contracts/SavedQueryPolicy.cs`). Αν αλλάξει βάση, ενημερώστε το και ξαναχτίστε Server & Connector. |
