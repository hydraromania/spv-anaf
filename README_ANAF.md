# Ghid de Configurare și Utilizare SPV_ANAF

## 1. Unde se creează contul pentru Client ID și Client Secret (OAuth2)
Pentru a obține **Client ID** și **Client Secret** necesare integrării OAuth2 cu ANAF (serviciul FCTEL / e-Factura), urmați pașii:
1. Accesați portalul ANAF / Spațiul Privat Virtual (SPV) sau secțiunea dedicată dezvoltatorilor de pe [site-ul oficial ANAF](https://www.anaf.ro).
2. Înrolați aplicația ca terț dezvoltator în SPV (secțiunea dedicată API-urilor terțe / servicii web OAuth).
3. La înregistrare, veți defini **Redirect URI** (obligatoriu HTTPS la ANAF — implicit în aplicație: `https://localhost:5000/callback`). ANAF acceptă doar callback-uri `https://`; după autorizare browserul va afișa o eroare de conexiune — copiați adresa completă din bara de adrese și lipiți-o în fereastra aplicației (codul `code` este extras automat).
4. După aprobare/înregistrare, ANAF vă furnizează `client_id` și `client_secret`. În această aplicație, ele sunt stocate criptat în siguranță (prin Windows DPAPI) la nivel de sistem și se aplică automat pe toate companiile.

---

## 2. Soluționarea problemelor legate de certificatul digital și sincronizarea mesajelor
Dacă întâmpinați erori sau mesaje de tipul „Not Responding” / eșec la descărcare:
- **Verificați magazinul de certificate Windows**: Asigurați-vă că certificatul calificat (token USB sau fișier pfx instalat în `CurrentUser\My`) este conectat și recunoscut de Windows.
- **Promptul PIN / Semnătură**: La primul apel cu certificat digital (`webserviced.anaf.ro/SPVWS2/rest`), furnizorul de semnătură electronică (ex. AlfaSign, TransSped etc.) poate deschide o fereastră externă pentru introducerea PIN-ului. Dacă fereastra este ascunsă în fundal, aplicația poate părea blocată (*Not Responding*). Aduceți fereastra de PIN în prim-plan.
- **Canalul Hibrid (Fallback automată)**: Dacă certificatul eșuează sau lipsește, aplicația comută automat pe canalul OAuth2 (Token Bearer). Asigurați-vă că aveți un token valid generat din ecranul **Setări SPV / OAuth** dacă folosiți acest mod.

---

## 3. Ce reprezintă fișierele descărcate în folderul local?
În folderul de descărcări al fiecărei companii (`%APPDATA%\SPV_ANAF\companies\<CUI>\downloads\`), structura conține:
- **Arhive ZIP (.zip)**: Conțin facturile electronice în format XML (UBL standard) împreună cu semnătura digitală a Ministerului Finanțelor.
- **Fișiere PDF (.pdf)**: Vizualizări sau adrese/înștiințări oficiale generate direct de ANAF.
- **Somatii, Popriri și Notificări**: Mesajele de tip somație sau poprire apar evidențiate în culori de alertă în ecranul **Mesaje SPV** și conțin în payload-ul JSON detaliile legale transmise de ANAF.
