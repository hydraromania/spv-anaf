# Changelog

## [v1.0.4] - 2026-12-28

### Adăugat
- **Transmitere automată declarații ANAF** (Trimite Documente): butonul „Trimite documentul" trimite PDF-ul direct către `decl.anaf.mfinante.gov.ro` (autentificare F5 APM cu certificat digital, fără a mai deschide e-guvernare), cu parsare REC_ID și descărcare recipisă din `stare.anaf.ro`.
- **Upload XML e-Transport direct în ANAF**: buton „Upload XML notificare" + selector de versiune (Auto / Versiunea 1 / Versiunea 2) → `POST /ETRANSPORT/ws/v1/upload/ETRANSPORT/{cif}[/{versiune}]`, afișare `index_incarcare` + răspuns brut.
- **Upload XML e-Factura direct în ANAF**: buton „Trimite factură XML" → `POST /FCTEL/rest/upload?standard=UBL&cif={CUI}`, cu refresh automat de token și refresh local.
- **Parser tolerant `index_incarcare`** (`AnafUploadParsing`): extrage ID-ul de încărcare din răspunsuri JSON/XML/plain text ANAF.
- **POST mTLS** (`SpvMtlsClient.PostBytesAsync`): canal curl cu certificat + cookie-jar pentru login F5 APM și multipart upload.
- **Scanare subfoldere** la Trimite Documente + câmp `ReceiptId` pe documente.
- Teste noi: `UploadParsingTests` (6), `AnafDeclsClientTests` (4).

### Corectări
- Trimiterea documentelor nu mai necesită deschiderea manuală a portalului e-guvernare.

## [v1.0.3] - 2026-12-25

### Adăugat / Îmbunătățit
- **Trimite Documente (Pct. 5)**: Noua secțiune pentru scanarea folderelor locale cu fișiere PDF (declarații ANAF, D112, D300, D394 etc.), validare structurală, detecție semnătură digitală (PKCS#7/CAdES), marcare trimis și urmărire automată a recipiselor sau erorilor din SPV.
- **Istoric Solicitări Complet (Pct. 6)**: Reconciliere avansată a cererilor trimise cu mesajele SPV (`UploadId` / `DownloadId`), afișare completă pe 13 coloane (Data trimitere, Tip, CUI, CUI PUI, Perioadă, Nr. înreg., Motiv, ID solicitare, ID mesaj SPV, Data răspuns, Status, Fișier local, Eroare), detalii expandate la selecție și posibilitate de reîmprospătare.
- **Buton „Generează token” la editare firmă (Pct. 2)**: Integrat în fereastra de editare/adăugare companie, cu salvarea corectă a tuturor câmpurilor (`CNP`, `RedirectUri`, `SubmitDocumentsFolder`, `CertificateThumbprint`, `CertificateSubject`) și ancorare WebView2 sigură pe fereastra activă.
- **Dashboard Modernizat (Pct. 3)**: Carduri KPI extinse (Solicitări SPV, Token OAuth2, Spațiu descărcări, Certificat digital în antet), butoane de acces rapid pe 2 rânduri, bare grafice scalate relativ (`GridLength.Star`).
- **Buton FIȘA ROL (Pct. 4)**: Redenumire în litere mari în sidebar, dashboard și titluri.
- **Animații Tabele (Pct. 1)**: Fade-in la încărcare (`DataGrid.Modern`), săgeți de sortare animate și efecte pe rânduri, cu corectarea structurii XAML (`MC3088`).

### Corectări și Compatibilitate
- Compatibilitate totală Windows 10 & 11 (inclusiv pachetul `Microsoft.Web.WebView2` și `Windows DPAPI` pentru criptarea secretelor).
- Sincronizare mTLS (`SpvCertificateClient`) și OAuth2 cu reluare automată pe ferestrele active.
- Toate testele unitare și smoke (`SpvAnaf.Tests`) trec cu succes pentru noile fluxuri.

## [v1.0.2] - 2026-12-23

### Adăugat
- **Fișa Rol / Fișa Sintetică Simplificată**: recunoaștere completă și a **Fișei Sintetice Simplificate** ANAF (ex. `964660675.pdf`), nu doar a Fișei Rol standard.
- Solicitare **Fișa Rol** direct din aplicație (SPV), sincronizare automată a mesajelor și descărcare automată a ultimului PDF primit din secțiunea **Fișa Rol**.
- Selector de documente Fișa Rol (toate PDF-urile recepționate, sortate corect `dd.MM.yyyy HH:mm:ss`), cu buton **Reîncarcă local**.
- Parser PDF local (fără dependențe externe) pentru layout-ul oficial ANAF: extrage **toate conturile (inclusiv coduri scurte cu 1–4 cifre, ex. `1 Taxa pe valoarea adaugata`)**, totaluri per cont și pe întregul CUI, **35+ mișcări** (plăți, declarații, compensații).
- 4 carduri KPI: **Restanțe** (col. 7), **Plăți în plus / surplus** (col. 12–13), **Accesorii neinstituite** (col. 8–9), **Total încasări** (col. 11).
- Două tab-uri: **Situație pe conturi** și **Istoric mișcări** (filtrabil pe cont), cu badge-uri colorate pe rânduri.
- Generare automată a **solicitării de compensare** (text umanizat, fără watermark, sumele oficiale reale), copiabilă în clipboard cu un click.

### Reparări
- Conturile ANAF cu cod scurt (`1`, TVA) nu mai sunt ignorate de parser — totalurile oficiale (`Total impozit`, `Total cod fiscal`) și mișcările sunt acum afișate corect.
- Linii negre din header-ele tabelelor (`DataGrid`): stil implicit global `DataGridColumnHeader` cu separatoare eliminate.
- Documentele Fișa Rol nu mai dispar din lista de selecție (sortare corectă după data ANAF + buton de reîncărcare).

## [v1.0.1] - 2026-12-23

### Adăugat
- Pagina **Fișa Rol / Fișa Fiscală**: solicitare Fișa Rol către ANAF SPV + analiză automată a **ultimei Fișe Rol recepționate** în Documente SPV.
- Parser PDF propriu (`FisaRolPdfParser`, fără dependențe externe): extrage conturile din Fișa Rol (FlateDecode → text), cu plăți/datorii/sold per cont, **total datorii** și **disponibil pentru compensare**.
- Buton **Generează mesaj**: solicitare de compensare între conturi (umanizată, format e-mail, fără watermark), copiată în clipboard.

### Modificat
- Tabele modernizate: eliminate liniile verticale/orizontale negre/albe din header și rânduri (`DataGrid.Modern`, eliminat `RowStyle` inline din Facturi).
- Inputuri moderne: `Input.TextBox`, `Input.DatePicker` cu iconiță calendar vectorială, `Input.ComboBox`; iconiță lupă în căutare.
- Versiunea afișată în **Setări aplicație** se citește din assembly (se sincronizează automat cu build-ul).

### Reparări
- Eroare `Cannot find resource named 'Icon.Calendar'` la pornire: `Icons.xaml` se încarcă acum înainte de `Themes.xaml`, referință `DynamicResource`.
- Suprapunere valori în sumarul Fișei Rol: fiecare total pe rând propriu (card dedicat).

## [v0.1.0] - 2026-12-17

### Adăugat
- Aplicație desktop .NET 10 WPF, `SPV_ANAF.exe`, multi-companie (picklist CUI la pornire).
- Stocare locală în `%APPDATA%\SPV_ANAF\` (app.json, companii\<CUI>_\*, downloads, log) cu scriere atomică (`*.tmp` + `File.Move`).
- `TokenProtector` DPAPI `DataProtectionScope.CurrentUser`, prefix `dpapi:` (migrare compatibilă pentru text necriptat).
- Client ANAF SPV e-Factura (lista mesaje, paginare, fallback XML, descărcare ZIP/PDF, transformare PDF FACT1/FCN, retry 401/403 cu refresh token).
- Client ANAF e-Transport (`lista`, `stareMesaj`, `info`; serviciul de descărcare eliminat de ANAF, notificări salvate local).
- Parser UBL 2.1 (`XDocument`, `LocalName`, prefix-agnostic): Invoice/CreditNote, parti, totaluri, linii.
- Interfață: `CompanyPickerWindow`, `MainWindow` (header companie/mediu/status token, sidebar 9 secțiuni, Dashboard, Facturi primite/trimise, Mesaje SPV, e-Transport, Descărzări, Setări companie/aplicație, Despre), temă Light/Dark.
- Teste xUnit: `ProfileStoreTests`, `SyncServiceTests`, `ViewSmokeTests` (fixtures incluse).
- Publish single-file self-contained win-x64 în `artifacts\SPV_ANAF.exe`.
- Branding: `Powered by HydraROMANIA - 0724 693.768`, versiune 0.1.0.
