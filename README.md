# SPV ANAF v1.0.0

Aplicație desktop modernă (WPF, .NET 10) pentru managementul relației cu ANAF SPV, RO e-Factura și RO e-Transport.

## Caracteristici principale
- **Multi-CUI:** Gestionează mai multe companii simultan.
- **Hybrid Sync:** Sincronizare dual-channel prin Certificat Digital (mTLS) și OAuth2 (Token).
- **RO e-Factura:** Descărcare automată facturi primite/trimise, conversie XML -> PDF locală.
- **RO e-Transport:** Preluare notificări UIT și verificare status mesaje.
- **Previzualizare Offline:** Vizualizare facturi (PDF/HTML) direct din baza de date locală, fără internet sau token activ.
- **Backup Complet:** Arhivare automată a bazei de date și a documentelor descărcate.
- **Securitate:** Tokenurile și secretele sunt criptate local folosind Windows DPAPI.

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

---
*Construită pentru Windows 10/11.*
