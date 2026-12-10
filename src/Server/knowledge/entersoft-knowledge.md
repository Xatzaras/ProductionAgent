# Entersoft ERP · Βασική Γνώση & Συμβάσεις Σχήματος

Αυτό το αρχείο αφορά **αποκλειστικά** το **Entersoft ERP** (ξεχωριστό από το σύστημα παραγωγής `OdyKasidis24_db`).

## Βασικές συμβάσεις Entersoft
- Τα πρωτεύοντα κλειδιά στους βασικούς πίνακες και κινήσεις είναι συνήθως πεδία `GID` (`uniqueidentifier`) ή `Code`.
- Τα ξένα κλειδιά σε γραμμές παραστατικών και αναλυτικούς πίνακες ακολουθούν συνήθως το μοτίβο `f<Οντότητα>GID` (π.χ. `fItemGID -> ESFIItem.GID`, `fTradeAccountGID -> ESFITradeAccount.GID`, `fDocumentTypeGID -> ESFIDocumentType.GID`).
- Μη χρησιμοποιείτε πίνακες ή πεδία του Οδυσσέα (`COMITEMS`, `PRDBOM`, `BZCOMPID`, `BZFYEARID`, `BZSTOREID`).
- Όλα τα queries και οι κανόνες που προστίθενται στην καρτέλα **Εκπαίδευση LLM → Entersoft ERP** (ή με *«Μαζική εισαγωγή (.md / .sql)»*) αποθηκεύονται απομονωμένα από την Παραγωγή.
