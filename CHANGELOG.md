# Changelog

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
