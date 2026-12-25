# SPV ANAF v1.0.3

Aplicație desktop modernă (WPF, .NET 10) pentru managementul relației cu ANAF SPV, RO e-Factura, RO e-Transport și Fișa Rol fiscală.

## Caracteristici principale
- **Multi-CUI:** Gestionează mai multe companii simultan.
- **Hybrid Sync:** Sincronizare dual-channel prin Certificat Digital (mTLS) și OAuth2 (Token).
- **RO e-Factura:** Descărcare automată facturi primite/trimise, conversie XML -> PDF locală.
- **RO e-Transport:** Preluare notificări UIT și verificare status mesaje.
- **Fișa Rol / Fișa Sintetică Simplificată:** solicitare, descărcare automată, analiză locală completă (vezi mai jos).
- **Previzualizare Offline:** Vizualizare facturi (PDF/HTML) direct din baza de date locală, fără internet sau token activ.
- **Backup Complet:** Arhivare automată a bazei de date și a documentelor descărcate.
- **Securitate:** Tokenurile și secretele sunt criptate local folosind Windows DPAPI.

## Fișa Rol / Fișa Sintetică Simplificată

Ce poate face aplicația în secțiunea **Fișa Rol**:
- **Solicită Fișa Rol** direct din aplicație (cerere transmisă către ANAF SPV).
- **Sincronizare SPV** automată: aduce mesajele, detectează PDF-urile de tip Fișă Rol / Fișa Sintetică și descarcă automat ultimul PDF.
- **Recognize & Parse PDF-uri oficiale ANAF** (`FISA SINTETICA SIMPLIFICATA`) 100% local, fără upload și fără dependențe externe:
  - toate conturile, inclusiv codurile scurte (ex. `1 Taxa pe valoarea adaugata`, `628`, `634`, `9908`);
  - totaluri per cont și pe întregul CUI direct din rândurile oficiale `Total impozit` / `Total cod fiscal`;
  - mișcări complete (declarații, plăți, compensații), nu doar solduri.
- **Carduri KPI instant:** Restanțe (col. 7), Plăți în plus (col. 12–13), Accesorii neinstituite (col. 8–9), Total încasări (col. 11).
- **Două tab-uri:** **Situație pe conturi** (totaluri + status per cont) și **Istoric mișcări** (filtrabil pe cont, toate tranzacțiile).
- **Solicitare de compensare:** generează un text umanizat, fără watermark, cu sumele oficiale reale (ex. „653 RON plăți în plus din 634 ... pot compensa 85 RON din 1 TVA ...”) și îl copiază în clipboard cu un click.
- Folosește **"Data calculului accesorii"** și **"Editat la"** direct din PDF-ul ANAF pentru acuratețe fiscală.

## Utilizare
1. **Configurare:** Adaugă o companie nouă și setează CUI-ul.
2. **Autentificare:** 
   - Pentru e-Factura/e-Transport: Mergi la `Setări SPV / OAuth` și apasă `Conectează cont ANAF`. Urmează pașii din browser pentru a obține token-ul.
   - Pentru Mesaje SPV: Asigură-te că certificatul digital este instalat în Windows și selectează-l în aplicație.
3. **Dashboard:** Oferă o privire de ansamblu asupra statusului curent și permite sincronizarea manuală rapidă.
4. **Facturi:** La accesarea secțiunilor `Facturi primite/trimise`, aplicația va încerca o sincronizare automată silențioasă.
5. **Backup:** Folosește secțiunea `Backup` pentru a crea arhive periodice cu toate datele salvate.

## Suport tehnic
Dezvoltată de **HydraROMANIA**
Email: office@hydraromania.ro
Tel: 0724 693.768

## Suport sisteme de operare
- **Windows:** Windows 10, Windows 11 (nativ, .NET 10 WPF cu WebView2).
- **macOS / Linux:** Rulare posibilă prin intermediul unei mașini virtuale Windows sau compatibilitate (ex. Parallels Desktop, VMware Fusion, CrossOver).
