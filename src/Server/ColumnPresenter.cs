using System.Text.RegularExpressions;
using ProductionAgent;

namespace ProductionAgent.Server;

public record ColumnMeta(string Name, string Label, string Description);
public record QuerySummaryResult(string Summary, ColumnMeta[] Columns);

public static partial class ColumnPresenter
{
    private static readonly Dictionary<string, (string Label, string Description)> KnownColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        // Entersoft common columns & aliases
        ["ADRegistrationDate"] = ("Ημ/νία Παραστατικού", "Ημερομηνία καταχώρισης του παραστατικού στο Entersoft (ESFIDocumentTrade.ADRegistrationDate)."),
        ["ADCode"] = ("Κωδικός Παραστατικού", "Κωδικός/αριθμός παραστατικού στο Entersoft (π.χ. ΤΔΑ, ΔΑΠ)."),
        ["ADCode1"] = ("Παρ/κό ΠΔΣΟ (ΕΑΠ)", "Κωδικός ενδιάμεσου παραστατικού αποστολής / εκτέλεσης (ΠΔΣΟ / ΕΑΠ)."),
        ["ADCode2"] = ("Παρ/κό ΠΔΣ", "Κωδικός παραστατικού παράδοσης / πώλησης (ΠΔΣ / ΤΙΜ)."),
        ["ADCode3"] = ("Παρ/κό ΠΑΡ", "Κωδικός της αρχικής παραγγελίας πελάτη (ΠΑΡ)."),
        ["Code"] = ("Κωδ. Είδους", "Κωδικός του είδους στο ERP."),
        ["Description"] = ("Περιγραφή Είδους", "Ονομασία/περιγραφή του είδους στο ERP."),
        ["Code2"] = ("Μ.Μ.", "Κωδικός μονάδας μέτρησης της γραμμής είδους."),
        ["Code3"] = ("Κωδ. Πελάτη", "Κωδικός πελάτη / συναλλασσόμενου στο Entersoft."),
        ["Name"] = ("Επωνυμία Πελάτη", "Επωνυμία πελάτη / συναλλασσόμενου."),
        ["CustomerCode"] = ("Κωδικός Πελάτη", "Κωδικός πελάτη στο ERP."),
        ["CustomerName"] = ("Επωνυμία Πελάτη", "Επωνυμία πελάτη / συναλλασσόμενου."),
        ["Quantity"] = ("Ποσότητα", "Ποσότητα της γραμμής παραστατικού στη μονάδα μέτρησης της γραμμής."),
        ["QtyBaseMU"] = ("Ποσότητα (Βασ. ΜΜ)", "Ποσότητα στη βασική μονάδα μέτρησης (συνήθως κιλά ή τεμάχια βάσης)."),
        ["QtyAlternateMU"] = ("Εναλλ. Ποσότητα", "Ποσότητα στην εναλλακτική μονάδα μέτρησης (π.χ. κιβώτια/τεμάχια)."),
        ["QtyBaseMU1"] = ("Βασ. Ποσότητα ΠΔΣ", "Ποσότητα στη βασική μονάδα μέτρησης στο παραστατικό ΠΔΣ."),
        ["QtyAlternateMU1"] = ("Εναλλ. Ποσότητα ΠΔΣ", "Ποσότητα στην εναλλακτική μονάδα μέτρησης στο παραστατικό ΠΔΣ."),
        ["QtyBaseMU2"] = ("Βασ. ΜΜ ΠΔΣΟ", "Ποσότητα στη βασική μονάδα μέτρησης στο ενδιάμεσο παραστατικό (ΠΔΣΟ / ΕΑΠ)."),
        ["QtyAlternateMU2"] = ("Εναλ. Ποσ. ΠΔΣΟ", "Ποσότητα στην εναλλακτική μονάδα μέτρησης στο ενδιάμεσο παραστατικό (ΠΔΣΟ / ΕΑΠ)."),
        ["QtyBaseMU3"] = ("Βασ. ΜΜ ΠΑΡ", "Ποσότητα στη βασική μονάδα μέτρησης στην αρχική παραγγελία (ΠΑΡ)."),
        ["QtyAlternateMU3"] = ("Εναλ. Ποσ. ΠΑΡ", "Ποσότητα στην εναλλακτική μονάδα μέτρησης στην αρχική παραγγελία (ΠΑΡ)."),
        ["LgnDiffBasicMU"] = ("Διαφ. Βασ. ΜΜ (Πώλ.–ΠΔΣ)", "Διαφορά βασικής μονάδας μέτρησης μεταξύ γραμμής πώλησης και ΠΔΣ."),
        ["LgnDiffAltMU"] = ("Διαφ. Εναλλ. ΜΜ (Πώλ.–ΠΔΣ)", "Διαφορά εναλλακτικής μονάδας μέτρησης μεταξύ γραμμής πώλησης και ΠΔΣ."),
        ["LgnDiffBasicMU1"] = ("Διαφ. Βασ. ΜΜ (Πώλ.–ΠΑΡ)", "Διαφορά βασικής μονάδας μέτρησης μεταξύ τελικού παραστατικού και αρχικής παραγγελίας (ΠΑΡ)."),
        ["LgnDiffAltMU1"] = ("Διαφ. Εναλλ. ΜΜ (Πώλ.–ΠΑΡ)", "Διαφορά εναλλακτικής μονάδας μέτρησης μεταξύ τελικού παραστατικού και αρχικής παραγγελίας (ΠΑΡ)."),
        ["fDocumentGID"] = ("ID Παραστατικού", "Εσωτερικό αναγνωριστικό (GID) παραστατικού στη βάση."),
        ["GID"] = ("Εσωτερικό ID", "Μοναδικό αναγνωριστικό εγγραφής (GID) στη βάση Entersoft."),
        ["GID1"] = ("ID Παρ/κου Πώλησης", "Εσωτερικό αναγνωριστικό (GID) του παραστατικού πώλησης."),
        ["GID3"] = ("ID Γραμμής Πώλησης", "Εσωτερικό αναγνωριστικό (GID) της γραμμής είδους."),
        ["GID6"] = ("ID Πηγαίας Γραμμής", "Εσωτερικό αναγνωριστικό (GID) της συσχετισμένης πηγαίας γραμμής."),

        // Odyssey / Production common columns & aliases
        ["BZID"] = ("Εσωτερικό ID", "Μοναδικός αριθμητικός κωδικός εγγραφής (BZID) στη βάση."),
        ["BZCODE"] = ("Κωδικός", "Κωδικός εγγραφής/είδους στη βάση παραγωγής."),
        ["BZDESC"] = ("Περιγραφή", "Περιγραφή εγγραφής/είδους στη βάση παραγωγής."),
        ["BZDATE"] = ("Ημερομηνία", "Ημερομηνία παραστατικού/κίνησης."),
        ["BZINVO"] = ("Αρ. Παραστατικού", "Κωδικός/αριθμός παραστατικού (BZINVO)."),
        ["BZTRADER"] = ("Πελάτης / Συναλλασσόμενος", "Επωνυμία πελάτη ή συναλλασσόμενου (BZTRADER)."),
        ["BZTRADEID"] = ("ID Παραστατικού", "Αναγνωριστικό παραστατικού στη βάση (BZTRADEID)."),
        ["BZLINENUM"] = ("Α/Α Γραμμής", "Αύξων αριθμός γραμμής μέσα στο παραστατικό (BZLINENUM)."),
        ["BZQTY"] = ("Ποσότητα", "Ποσότητα της γραμμής (BZQTY)."),
        ["BZQUANTITY"] = ("Ποσότητα", "Ποσότητα της γραμμής στην αντίστοιχη μονάδα μέτρησης (BZQUANTITY)."),
        ["BZCNTUNITSHORT"] = ("Μονάδα Μέτρησης", "Συντομογραφία μονάδας μέτρησης (π.χ. ΚΙΛ, ΤΕΜ)."),
        ["BZSTOREID"] = ("Κωδ. Αποθήκης", "Αριθμητικός κωδικός αποθηκευτικού χώρου (π.χ. 1=Έδρα, 4=Θεσσαλονίκη, 6=Αθήνα)."),
        ["RecipeCode"] = ("Κωδικός Συνταγής", "Κωδικός της συνταγής / προδιαγραφής παραγωγής (PRDBOM.BZCODE)."),
        ["RecipeDescription"] = ("Περιγραφή Συνταγής", "Ονομασία της συνταγής παραγωγής (PRDBOM.BZDESC)."),
        ["ItemCode"] = ("Κωδικός Είδους", "Κωδικός του είδους (COMITEMS.BZCODE)."),
        ["ItemDescription"] = ("Περιγραφή Είδους", "Περιγραφή του είδους (COMITEMS.BZDESC)."),
        ["PackagingSetCode"] = ("Κωδ. Σετ Συσκευασίας", "Κωδικός αναλώσιμου σετ συσκευασίας της συνταγής."),
        ["PackagingSetDescription"] = ("Περιγραφή Σετ Συσκευασίας", "Ονομασία αναλώσιμου σετ συσκευασίας της συνταγής."),
        ["OrderCode"] = ("Κωδ. Παραγγελίας", "Κωδικός παραστατικού παραγγελίας."),
        ["DeliveryCode"] = ("Κωδ. Παράδοσης / Πώλησης", "Κωδικός παραστατικού διακίνησης ή πώλησης."),
        ["OrderQty"] = ("Ποσότητα Παραγγελίας", "Ποσότητα που ζητήθηκε στην παραγγελία."),
        ["DeliveryQty"] = ("Ποσότητα Παράδοσης", "Ποσότητα που εκτελέστηκε/παραδόθηκε."),
        ["DiffQty"] = ("Διαφορά Ποσότητας", "Απόκλιση ποσότητας μεταξύ παραγγελίας και εκτέλεσης."),
        ["TotalQty"] = ("Συνολική Ποσότητα", "Αθροιστική ποσότητα για την ομάδα εγγραφών."),
        ["QtyKil"] = ("Ποσότητα (ΚΙΛ)", "Αθροιστική ποσότητα σε κιλά (ΚΙΛ)."),
        ["QtyTem"] = ("Ποσότητα (ΤΕΜ)", "Αθροιστική ποσότητα σε τεμάχια (ΤΕΜ).")
    };

    public static ColumnMeta[] BuildDefaults(LibraryEntry query, QueryTable table)
    {
        var typeList = table.Types ?? [];
        var list = new ColumnMeta[table.Columns.Length];
        var queryLabel = string.IsNullOrWhiteSpace(query.Title) ? "το ερώτημα" : $"«{query.Title}»";
        for (var i = 0; i < table.Columns.Length; i++)
        {
            var raw = string.IsNullOrWhiteSpace(table.Columns[i]) ? $"Col{i + 1}" : table.Columns[i];
            var sqlType = i < typeList.Length && !string.IsNullOrWhiteSpace(typeList[i]) ? typeList[i] : "";
            var (label, desc) = DescribeSingle(raw, sqlType, queryLabel);
            list[i] = new(raw, label, desc);
        }
        return list;
    }

    public static ColumnMeta[] Merge(ColumnMeta[] defaults, IEnumerable<ColumnMeta>? aiColumns, QueryTable table)
    {
        if (aiColumns is null) return defaults;
        var map = new Dictionary<string, ColumnMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in aiColumns)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) continue;
            map.TryAdd(c.Name.Trim(), c);
        }

        var merged = new ColumnMeta[defaults.Length];
        for (var i = 0; i < defaults.Length; i++)
        {
            var d = defaults[i];
            if (map.TryGetValue(d.Name, out var ai))
            {
                var label = string.IsNullOrWhiteSpace(ai.Label) ? d.Label : ai.Label.Trim();
                var desc = string.IsNullOrWhiteSpace(ai.Description) ? d.Description : ai.Description.Trim();
                merged[i] = new(d.Name, label, desc);
            }
            else
            {
                merged[i] = d;
            }
        }
        return merged;
    }

    private static (string Label, string Description) DescribeSingle(string raw, string sqlType, string queryLabel)
    {
        if (KnownColumns.TryGetValue(raw, out var known))
            return known;

        if (raw.StartsWith("Qty", StringComparison.OrdinalIgnoreCase) && raw.Length > 3)
        {
            var unit = raw[3..].Trim('_');
            return ($"Ποσότητα ({unit})", $"Ποσότητα εκφρασμένη σε {unit} από {queryLabel}.");
        }

        // Convert CamelCase / snake_case / BZ prefixes into readable spacing if not Greek already
        var cleaned = raw.StartsWith("BZ", StringComparison.OrdinalIgnoreCase) && raw.Length > 3 ? raw[2..] : raw;
        cleaned = CamelSplit().Replace(cleaned.Replace('_', ' '), " ").Trim();
        if (cleaned.Length == 0) cleaned = raw;

        var typeNote = string.IsNullOrWhiteSpace(sqlType) ? "" : $" (τύπος SQL: {sqlType})";
        var desc = $"Τιμή πεδίου «{raw}»{typeNote} από {queryLabel}.";
        return (cleaned, desc);
    }

    [GeneratedRegex("(?<=[a-zα-ω])(?=[A-ZΑ-Ω])|(?<=[A-ZΑ-Ω])(?=[A-ZΑ-Ω][a-zα-ω])")]
    private static partial Regex CamelSplit();
}
